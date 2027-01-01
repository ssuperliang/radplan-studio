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
