namespace RadPlan.Persistence.Tests;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Contracts.Errors;
using RadPlan.Persistence.Clinical;
using Xunit;

/// <summary>
/// PostgreSQL integration tests for the outbound transfer journal service (T2.3.4): idempotent
/// creation, attempt lifecycle, receipt-only delivery (TPS-FR-142), bounded operator retries and
/// reconciliation flagging. Skips when <c>RADPLAN_TEST_POSTGRES</c> is not configured.
/// </summary>
public sealed class OutboundTransferJournalServiceTests
{
    private static readonly ClinicalActor Actor = new("outbound@example.org", justification: "journal test");

    private static readonly OutboundPayloadRef Ref1 = new("obj-1", "ab" + new string('0', 62), 11);
    private static readonly OutboundPayloadRef Ref2 = new("obj-2", "cd" + new string('1', 62), 22);

    private static OutboundTransferJournalService.TransferCreateRequest Request(string label, string idempotencyKey = "run-1") => new(
        "dicomweb", label, idempotencyKey, [Ref1, Ref2], StagedBatchId: null, MaxAttempts: 3);

    private static OutboundReceipt Receipt(params string[] acceptedIds) =>
        new("op-42", DateTimeOffset.UtcNow, acceptedIds, []);

    [Fact]
    public async Task Create_is_idempotent_per_destination_and_idempotency_key()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var journal = provider.GetRequiredService<OutboundTransferJournalService>();

        var (first, created) = await journal.CreateAsync(Actor, Request("site-pacs"));
        Assert.True(created);
        Assert.Equal(OutboundTransferState.Pending, first.State);
        Assert.Equal(2, first.PayloadRefs.Count);
        Assert.Null(first.StagedBatchId);

        // Same (destination, key) replays the existing row — Delivered rows are never re-queued.
        var (replay, replayCreated) = await journal.CreateAsync(Actor, Request("site-pacs"));
        Assert.False(replayCreated);
        Assert.Equal(first.TransferId, replay.TransferId);
        Assert.Equal(OutboundTransferState.Pending, replay.State);

        // A different idempotency key is a new transfer on the same destination.
        var (_, secondCreated) = await journal.CreateAsync(Actor, Request("site-pacs", "run-2"));
        Assert.True(secondCreated);
    }

    [Fact]
    public async Task Attempt_then_matching_receipt_delivers_the_transfer()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var journal = provider.GetRequiredService<OutboundTransferJournalService>();

        var (created, _) = await journal.CreateAsync(Actor, Request("pacs-a"));
        var inFlight = await journal.StartAttemptAsync(Actor, created.TransferId);
        Assert.Equal(OutboundTransferState.InFlight, inFlight.State);
        Assert.Equal(1, inFlight.AttemptCount);

        var delivered = await journal.MarkFromReceiptAsync(
            Actor, created.TransferId, Receipt("obj-1", "obj-2"));
        Assert.Equal(OutboundTransferState.Delivered, delivered.State);
        Assert.NotNull(delivered.DeliveredAt);
        Assert.NotNull(delivered.Receipt);
        Assert.Null(delivered.LastErrorCode);

        // Reload from the store: the state persisted.
        var reloaded = await journal.GetAsync(created.TransferId);
        Assert.Equal(OutboundTransferState.Delivered, reloaded.State);
        Assert.Equal(1, reloaded.AttemptCount);
    }

    [Fact]
    public async Task A_partial_receipt_fails_the_transfer_and_is_never_marked_delivered()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var journal = provider.GetRequiredService<OutboundTransferJournalService>();

        var (created, _) = await journal.CreateAsync(Actor, Request("pacs-b"));
        await journal.StartAttemptAsync(Actor, created.TransferId);

        // TPS-FR-142: a receipt covering only one of two payloads is recorded as a FAILURE.
        var failed = await journal.MarkFromReceiptAsync(Actor, created.TransferId, Receipt("obj-1"));
        Assert.Equal(OutboundTransferState.Failed, failed.State);
        Assert.Equal(OutboundTransferRules.ReceiptMismatch, failed.LastErrorCode);
        Assert.Null(failed.DeliveredAt);
        Assert.NotNull(failed.Receipt);
    }

    [Fact]
    public async Task Push_errors_and_operator_retries_follow_the_bounded_lifecycle()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var journal = provider.GetRequiredService<OutboundTransferJournalService>();

        var (created, _) = await journal.CreateAsync(Actor, Request("pacs-c", "run-1") with { MaxAttempts = 2 });

        await journal.StartAttemptAsync(Actor, created.TransferId);
        var failed = await journal.MarkFailedAsync(Actor, created.TransferId, "outbound.push_error", "connection reset");
        Assert.Equal(OutboundTransferState.Failed, failed.State);
        Assert.Equal("outbound.push_error", failed.LastErrorCode);

        // Retrying re-queues the row without resetting attempt history.
        var retried = await journal.RetryAsync(Actor, created.TransferId);
        Assert.Equal(OutboundTransferState.Pending, retried.State);
        Assert.Equal(1, retried.AttemptCount);
        Assert.Null(retried.LastErrorCode);

        await journal.StartAttemptAsync(Actor, created.TransferId);
        await journal.MarkFailedAsync(Actor, created.TransferId, "outbound.push_error", "connection reset again");

        // Attempts exhausted: further start and retry both refuse with the stable code.
        var startRefused = await Assert.ThrowsAsync<ClinicalConflictException>(
            () => journal.StartAttemptAsync(Actor, created.TransferId));
        Assert.Equal(RadPlanErrorCodes.OutboundAttemptsExhausted, startRefused.ProblemCode);

        var retryRefused = await Assert.ThrowsAsync<ClinicalConflictException>(
            () => journal.RetryAsync(Actor, created.TransferId));
        Assert.Equal(RadPlanErrorCodes.OutboundAttemptsExhausted, retryRefused.ProblemCode);
    }

    [Fact]
    public async Task Illegal_transitions_refuse_with_typed_conflicts()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var journal = provider.GetRequiredService<OutboundTransferJournalService>();

        // Receipts cannot settle a row that never started an attempt.
        var (created, _) = await journal.CreateAsync(Actor, Request("pacs-d"));
        var settleRefused = await Assert.ThrowsAsync<ClinicalConflictException>(
            () => journal.MarkFromReceiptAsync(Actor, created.TransferId, Receipt("obj-1", "obj-2")));
        Assert.Equal(RadPlanErrorCodes.OutboundInvalidTransition, settleRefused.ProblemCode);

        // Pending rows cannot be flagged for reconciliation (nothing was delivered).
        var flagRefused = await Assert.ThrowsAsync<ClinicalConflictException>(
            () => journal.FlagNeedsReconciliationAsync(Actor, created.TransferId, "drill"));
        Assert.Equal(RadPlanErrorCodes.OutboundInvalidTransition, flagRefused.ProblemCode);

        // Pending rows cannot fail (nothing was in flight).
        var failRefused = await Assert.ThrowsAsync<ClinicalConflictException>(
            () => journal.MarkFailedAsync(Actor, created.TransferId, "outbound.push_error", "nothing flying"));
        Assert.Equal(RadPlanErrorCodes.OutboundInvalidTransition, failRefused.ProblemCode);
    }

    [Fact]
    public async Task Delivered_rows_can_be_flagged_for_reconciliation_and_settled_from_receipts()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var journal = provider.GetRequiredService<OutboundTransferJournalService>();

        var (created, _) = await journal.CreateAsync(Actor, Request("pacs-e"));
        await journal.StartAttemptAsync(Actor, created.TransferId);
        await journal.MarkFromReceiptAsync(Actor, created.TransferId, Receipt("obj-1", "obj-2"));

        // Destination state contradicts the journal: flag (never delete, never silently reset).
        var flagged = await journal.FlagNeedsReconciliationAsync(Actor, created.TransferId, "destination reported the study missing");
        Assert.Equal(OutboundTransferState.NeedsReconciliation, flagged.State);
        Assert.NotNull(flagged.LastErrorCode);

        // A fresh destination receipt re-settles the row to Delivered with the evidence attached.
        var settled = await journal.MarkFromReceiptAsync(
            Actor, created.TransferId, Receipt("obj-1", "obj-2") with { OperationId = "op-reconcile" });
        Assert.Equal(OutboundTransferState.Delivered, settled.State);
        Assert.Equal("op-reconcile", settled.Receipt?.OperationId);
    }

    [Fact]
    public async Task Failed_transfers_are_never_settled_directly_and_need_reconciliation()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var journal = provider.GetRequiredService<OutboundTransferJournalService>();

        var (created, _) = await journal.CreateAsync(Actor, Request("pacs-reconcile"));
        await journal.StartAttemptAsync(Actor, created.TransferId);
        await journal.MarkFailedAsync(Actor, created.TransferId, "outbound.push_error", "connection reset");

        // Red line: a Failed transfer is never marked delivered directly from a receipt — even a
        // receipt covering every payload. The operator must explicitly flag reconciliation.
        var refused = await Assert.ThrowsAsync<ClinicalConflictException>(
            () => journal.MarkFromReceiptAsync(Actor, created.TransferId, Receipt("obj-1", "obj-2")));
        Assert.Equal(RadPlanErrorCodes.OutboundInvalidTransition, refused.ProblemCode);
        Assert.Equal(OutboundTransferState.Failed, (await journal.GetAsync(created.TransferId)).State);

        // Flagging a failed row for reconciliation is possible, and only then can a fresh receipt
        // settle it to Delivered.
        var flagged = await journal.FlagNeedsReconciliationAsync(Actor, created.TransferId, "destination reported the study present");
        Assert.Equal(OutboundTransferState.NeedsReconciliation, flagged.State);

        var settled = await journal.MarkFromReceiptAsync(
            Actor, created.TransferId, Receipt("obj-1", "obj-2") with { OperationId = "op-reconciled" });
        Assert.Equal(OutboundTransferState.Delivered, settled.State);
        Assert.NotNull(settled.DeliveredAt);
        Assert.Null(settled.LastErrorCode);
    }

    [Fact]
    public async Task Reconciled_receipt_that_still_misses_payloads_clears_the_delivery_stamp()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var journal = provider.GetRequiredService<OutboundTransferJournalService>();

        var (created, _) = await journal.CreateAsync(Actor, Request("pacs-reconcile-fail"));
        await journal.StartAttemptAsync(Actor, created.TransferId);
        await journal.MarkFromReceiptAsync(Actor, created.TransferId, Receipt("obj-1", "obj-2"));
        await journal.FlagNeedsReconciliationAsync(Actor, created.TransferId, "destination lost the second object");

        // Fresh receipt rejects obj-2: the row must fail and must NOT keep a stale delivered stamp.
        var failed = await journal.MarkFromReceiptAsync(
            Actor, created.TransferId, new OutboundReceipt("op-2", DateTimeOffset.UtcNow, ["obj-1"], ["obj-2"]));
        Assert.Equal(OutboundTransferState.Failed, failed.State);
        Assert.Equal(OutboundTransferRules.ReceiptMismatch, failed.LastErrorCode);
        Assert.Null(failed.DeliveredAt);
    }

    [Fact]
    public async Task Idempotency_keys_are_bound_to_the_payload_set()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var journal = provider.GetRequiredService<OutboundTransferJournalService>();

        var (first, created) = await journal.CreateAsync(Actor, Request("pacs-idempotent"));
        Assert.True(created);

        // Same key, different payload definition: silent replay would lie about what was sent.
        var conflict = await Assert.ThrowsAsync<ClinicalConflictException>(
            () => journal.CreateAsync(Actor, Request("pacs-idempotent") with
            {
                PayloadRefs = [Ref1, new OutboundPayloadRef("obj-2", "ef" + new string('9', 62), 33)],
            }));
        Assert.Equal(RadPlanErrorCodes.OutboundIdempotencyConflict, conflict.ProblemCode);

        // Same key, identical payload set in any order still replays the recorded row.
        var (replay, replayCreated) = await journal.CreateAsync(Actor, Request("pacs-idempotent") with
        {
            PayloadRefs = [Ref2, Ref1],
        });
        Assert.False(replayCreated);
        Assert.Equal(first.TransferId, replay.TransferId);
    }

    [Fact]
    public async Task Concurrent_attempt_starts_have_exactly_one_winner()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var journal = provider.GetRequiredService<OutboundTransferJournalService>();

        var (created, _) = await journal.CreateAsync(Actor, Request("pacs-race"));
        var attempts = await Task.WhenAll(
            StartAsync(journal, created.TransferId),
            StartAsync(journal, created.TransferId),
            StartAsync(journal, created.TransferId));

        // Serialised transition: one drive call wins, the others see InFlight and conflict.
        Assert.Equal(1, attempts.Count(exception => exception is null));
        Assert.Equal(2, attempts.Count(exception => exception is ClinicalConflictException));

        var view = await journal.GetAsync(created.TransferId);
        Assert.Equal(OutboundTransferState.InFlight, view.State);
        Assert.Equal(1, view.AttemptCount);
    }

    [Fact]
    public async Task Overlong_failure_messages_are_truncated_instead_of_failing_the_transition()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var journal = provider.GetRequiredService<OutboundTransferJournalService>();

        var (created, _) = await journal.CreateAsync(Actor, Request("pacs-long-error"));
        await journal.StartAttemptAsync(Actor, created.TransferId);

        // A remote exception message longer than the column must not abort the failure
        // transition (which would leave the row stuck InFlight).
        var failed = await journal.MarkFailedAsync(Actor, created.TransferId, "outbound.push_error", new string('x', 5000));
        Assert.Equal(OutboundTransferState.Failed, failed.State);
        Assert.True(failed.LastErrorMessage!.Length <= 1024);
        var reloaded = await journal.GetAsync(created.TransferId);
        Assert.Equal(OutboundTransferState.Failed, reloaded.State);
    }

    private static async Task<Exception?> StartAsync(OutboundTransferJournalService journal, Guid transferId)
    {
        try
        {
            await journal.StartAttemptAsync(Actor, transferId);
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    [Fact]
    public async Task Listing_is_recent_first_and_filters_by_destination_label()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var journal = provider.GetRequiredService<OutboundTransferJournalService>();

        await journal.CreateAsync(Actor, Request("pacs-f", "run-1"));
        await journal.CreateAsync(Actor, Request("pacs-f", "run-2"));
        await journal.CreateAsync(Actor, Request("pacs-g", "run-1"));

        var all = await journal.ListAsync(50);
        Assert.Equal(3, all.Count);

        var filtered = await journal.ListAsync(50, "pacs-f");
        Assert.Equal(2, filtered.Count);
        Assert.All(filtered, view => Assert.Equal("pacs-f", view.DestinationLabel));
    }

    [Fact]
    public async Task Attempt_start_records_server_observed_object_identities()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var journal = provider.GetRequiredService<OutboundTransferJournalService>();

        var (created, _) = await journal.CreateAsync(Actor, Request("pacs-identities"));
        Assert.All(created.PayloadRefs, reference => Assert.False(reference.HasObjectIdentity));

        var started = await journal.StartAttemptAsync(Actor, created.TransferId, new Dictionary<string, OutboundObjectIdentity>
        {
            ["obj-1"] = new("1.2.3.4", "1.2.3.4.5", "1.2.3.4.5.6"),
        });
        Assert.Equal(OutboundTransferState.InFlight, started.State);

        var reloaded = await journal.GetAsync(created.TransferId);
        var first = Assert.Single(reloaded.PayloadRefs, reference => reference.SourceId == "obj-1");
        Assert.True(first.HasObjectIdentity);
        Assert.Equal("1.2.3.4", first.StudyInstanceUid);
        Assert.Equal("1.2.3.4.5", first.SeriesInstanceUid);
        Assert.Equal("1.2.3.4.5.6", first.SopInstanceUid);
        var second = Assert.Single(reloaded.PayloadRefs, reference => reference.SourceId == "obj-2");
        Assert.False(second.HasObjectIdentity);

        // Identity recording is server-side enrichment, not part of the client idempotency
        // contract: replaying the original create payload still returns the recorded row.
        var (replay, replayCreated) = await journal.CreateAsync(Actor, Request("pacs-identities"));
        Assert.False(replayCreated);
        Assert.Equal(created.TransferId, replay.TransferId);
    }

    [Fact]
    public async Task Verification_settlement_requires_an_attempted_row_and_obeys_receipt_matching()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var journal = provider.GetRequiredService<OutboundTransferJournalService>();

        var (created, _) = await journal.CreateAsync(Actor, Request("pacs-verify"));
        var verifiedReceipt = new OutboundReceipt("verify-1", DateTimeOffset.UtcNow, ["obj-1", "obj-2"], []);

        // Nothing was ever pushed: destination verification cannot settle a Pending row.
        var pendingRefused = await Assert.ThrowsAsync<ClinicalConflictException>(
            () => journal.ReconcileFromVerificationAsync(Actor, created.TransferId, verifiedReceipt));
        Assert.Equal(RadPlanErrorCodes.OutboundInvalidTransition, pendingRefused.ProblemCode);

        // A failed row can be settled by destination verification — but only when the verified
        // receipt covers every payload ref; otherwise it stays failed with a fresh mismatch.
        await journal.StartAttemptAsync(Actor, created.TransferId);
        await journal.MarkFailedAsync(Actor, created.TransferId, "outbound.push_error", "connection reset");

        var partial = await journal.ReconcileFromVerificationAsync(
            Actor, created.TransferId,
            new OutboundReceipt("verify-2", DateTimeOffset.UtcNow, ["obj-1"], ["obj-2"]));
        Assert.Equal(OutboundTransferState.Failed, partial.State);
        Assert.Equal(OutboundTransferRules.ReceiptMismatch, partial.LastErrorCode);
        Assert.Null(partial.DeliveredAt);
        Assert.Equal("verify-2", partial.Receipt?.OperationId);

        var delivered = await journal.ReconcileFromVerificationAsync(Actor, created.TransferId, verifiedReceipt);
        Assert.Equal(OutboundTransferState.Delivered, delivered.State);
        Assert.NotNull(delivered.DeliveredAt);
        Assert.Null(delivered.LastErrorCode);
        Assert.Equal("verify-1", delivered.Receipt?.OperationId);

        // Delivered rows are never re-settled (verification either confirms or flags them).
        var deliveredRefused = await Assert.ThrowsAsync<ClinicalConflictException>(
            () => journal.ReconcileFromVerificationAsync(Actor, created.TransferId, verifiedReceipt));
        Assert.Equal(RadPlanErrorCodes.OutboundInvalidTransition, deliveredRefused.ProblemCode);
    }

    private static ServiceProvider BuildProvider(string connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Persistence:ConnectionString"] = connectionString,
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPersistence(configuration);
        return services.BuildServiceProvider();
    }

    private static Task ApplyMigrationsAsync(ServiceProvider provider) =>
        provider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
}
