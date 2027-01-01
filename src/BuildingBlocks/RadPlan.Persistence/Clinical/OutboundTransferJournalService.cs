namespace RadPlan.Persistence.Clinical;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RadPlan.Contracts;
using RadPlan.Contracts.Errors;

/// <summary>
/// Durable outbound transfer journal (T2.3.4, TPS-FR-146): destination tracking, checksums,
/// receipts, retries, idempotency and reconciliation for clinical data exchanges. The journal
/// never touches transport itself — connectors push bytes; this service records what happened and
/// enforces the state machine (a failed transfer is never marked delivered; delivered requires a
/// matching receipt). Every mutation is a single transaction serialised on a per-transfer advisory
/// lock, so concurrent drive/retry/reconcile calls can never clobber each other's transition.
/// </summary>
public sealed class OutboundTransferJournalService
{
    private const int MaxErrorCodeLength = 64;
    private const int MaxErrorMessageLength = 1024;
    private const int MaxDestinationKindLength = 32;
    private const int MaxDestinationLabelLength = 256;
    private const int MaxIdempotencyKeyLength = 128;

    private readonly IDbContextFactory<RadPlanDbContext> _contextFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<OutboundTransferJournalService> _logger;

    public OutboundTransferJournalService(
        IDbContextFactory<RadPlanDbContext> contextFactory,
        TimeProvider timeProvider,
        ILogger<OutboundTransferJournalService> logger)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Creation request (payload refs carry server-computed checksums, never client claims).</summary>
    public sealed record TransferCreateRequest(
        string DestinationKind,
        string DestinationLabel,
        string IdempotencyKey,
        IReadOnlyList<OutboundPayloadRef> PayloadRefs,
        Guid? StagedBatchId = null,
        int MaxAttempts = 3);

    /// <summary>PHI-free journal view (logs/API payloads).</summary>
    public sealed record TransferView(
        Guid TransferId,
        string DestinationKind,
        string DestinationLabel,
        string IdempotencyKey,
        IReadOnlyList<OutboundPayloadRef> PayloadRefs,
        Guid? StagedBatchId,
        OutboundTransferState State,
        int AttemptCount,
        int MaxAttempts,
        OutboundReceipt? Receipt,
        string? LastErrorCode,
        string? LastErrorMessage,
        DateTimeOffset? LastAttemptAt,
        DateTimeOffset? DeliveredAt,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt);

    /// <summary>
    /// Records a new transfer or returns the existing entry for the same (destination,
    /// idempotency key). Re-submitting a Delivered transfer NEVER re-queues it; re-using a key
    /// with a different payload set is refused as an idempotency conflict.
    /// </summary>
    public async Task<(TransferView View, bool Created)> CreateAsync(ClinicalActor actor, TransferCreateRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DestinationKind);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DestinationLabel);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.IdempotencyKey);
        ValidatePayloadRefs(request.PayloadRefs);

        var destinationKind = request.DestinationKind.Trim();
        var destinationLabel = request.DestinationLabel.Trim();
        var idempotencyKey = request.IdempotencyKey.Trim();
        if (destinationKind.Length > MaxDestinationKindLength
            || destinationLabel.Length > MaxDestinationLabelLength
            || idempotencyKey.Length > MaxIdempotencyKeyLength)
        {
            throw new InvalidOperationException(
                $"destinationKind (max {MaxDestinationKindLength}), destinationLabel (max {MaxDestinationLabelLength}) and idempotencyKey (max {MaxIdempotencyKeyLength}) exceed the allowed length.");
        }

        var now = _timeProvider.GetUtcNow();
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        // Explicit transaction: advisory xact locks are released at transaction end, so without
        // one the lock would be gone before the lookup/insert even runs. hashtext() is stable
        // across server processes so every instance serialises on the same key.
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await context.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock(hashtext({0}))",
            new object[] { $"outbound-create\u001f{destinationKind}\u001f{destinationLabel}\u001f{idempotencyKey}" },
            cancellationToken).ConfigureAwait(false);

        var existing = await context.OutboundTransfers
            .SingleOrDefaultAsync(row =>
                row.DestinationKind == destinationKind
                && row.DestinationLabel == destinationLabel
                && row.IdempotencyKey == idempotencyKey, cancellationToken)
            .ConfigureAwait(false);

        if (existing is not null)
        {
            if (!SamePayloadSet(existing.PayloadRefs, request.PayloadRefs))
            {
                throw new ClinicalConflictException(
                    RadPlanErrorCodes.OutboundIdempotencyConflict,
                    $"Idempotency key '{idempotencyKey}' for destination {destinationLabel} ({destinationKind}) is already bound to a different payload set; use a new idempotency key for a new transfer.");
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return (ToView(existing), Created: false);
        }

        var row = new OutboundTransferRecord
        {
            TransferId = Guid.NewGuid(),
            DestinationKind = destinationKind,
            DestinationLabel = destinationLabel,
            IdempotencyKey = idempotencyKey,
            PayloadRefs = request.PayloadRefs.ToList(),
            StagedBatchId = request.StagedBatchId,
            State = OutboundTransferState.Pending,
            AttemptCount = 0,
            MaxAttempts = Math.Clamp(request.MaxAttempts, 1, 20),
            CreatedByIdentity = actor.Identity,
            CreatedAt = now,
            UpdatedAt = now,
        };
        context.OutboundTransfers.Add(row);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Recorded outbound transfer {TransferId} to {DestinationLabel} ({DestinationKind}) with {Count} payloads by {Actor}",
            row.TransferId, destinationLabel, destinationKind, row.PayloadRefs.Count, actor.Identity);
        return (ToView(row), Created: true);
    }

    /// <summary>
    /// Marks an attempt in flight. Refuses exhausted attempts and illegal states. When
    /// <paramref name="observedObjects"/> is supplied (identities parsed server-side from the
    /// checksum-verified bytes), they are recorded on the matching payload refs so a later
    /// reconciliation can verify the objects against the destination.
    /// </summary>
    public Task<TransferView> StartAttemptAsync(
        ClinicalActor actor,
        Guid transferId,
        IReadOnlyDictionary<string, OutboundObjectIdentity>? observedObjects = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return MutateAsync(actor, transferId, (row, now) =>
        {
            if (!OutboundTransferRules.CanStartAttempt(row))
            {
                throw row.AttemptCount >= row.MaxAttempts
                    ? new ClinicalConflictException(
                        RadPlanErrorCodes.OutboundAttemptsExhausted,
                        $"Outbound transfer {transferId} exhausted its {row.MaxAttempts} attempts; raise the limit on a new transfer.")
                    : new ClinicalConflictException(
                        RadPlanErrorCodes.OutboundInvalidTransition,
                        $"Outbound transfer {transferId} is {row.State}; only pending transfers can start an attempt.");
            }

            if (observedObjects is { Count: > 0 })
            {
                row.PayloadRefs = row.PayloadRefs
                    .Select(reference => observedObjects.TryGetValue(reference.SourceId, out var identity)
                        && !string.IsNullOrWhiteSpace(identity.StudyInstanceUid)
                        && !string.IsNullOrWhiteSpace(identity.SeriesInstanceUid)
                        && !string.IsNullOrWhiteSpace(identity.SopInstanceUid)
                        ? reference with
                        {
                            StudyInstanceUid = identity.StudyInstanceUid,
                            SeriesInstanceUid = identity.SeriesInstanceUid,
                            SopInstanceUid = identity.SopInstanceUid,
                        }
                        : reference)
                    .ToList();
            }

            row.State = OutboundTransferState.InFlight;
            row.AttemptCount++;
            row.LastAttemptAt = now;
            row.LastErrorCode = null;
            row.LastErrorMessage = null;
            return "attempt_started";
        }, cancellationToken);
    }

    /// <summary>
    /// Marks a transfer Delivered FROM A MATCHING RECEIPT — the only path to Delivered. A receipt
    /// that does not acknowledge every payload ref (or rejects one) is recorded and the transfer
    /// fails instead (TPS-FR-142: no inferred success from a missing/partial response). A Failed
    /// transfer is never settled here: it must first be flagged for reconciliation by an operator.
    /// </summary>
    public Task<TransferView> MarkFromReceiptAsync(ClinicalActor actor, Guid transferId, OutboundReceipt receipt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(receipt);
        return MutateAsync(actor, transferId, (row, now) =>
        {
            if (row.State is OutboundTransferState.Failed)
            {
                throw new ClinicalConflictException(
                    RadPlanErrorCodes.OutboundInvalidTransition,
                    $"Outbound transfer {transferId} is Failed; a failed transfer is never marked delivered directly — flag it for reconciliation first.");
            }

            if (row.State is not (OutboundTransferState.InFlight or OutboundTransferState.NeedsReconciliation))
            {
                throw new ClinicalConflictException(
                    RadPlanErrorCodes.OutboundInvalidTransition,
                    $"Outbound transfer {transferId} is {row.State}; a receipt can only settle in-flight or reconciliation states.");
            }

            var (state, errorCode) = OutboundTransferRules.ResolveReceiptOutcome(row, receipt);
            row.Receipt = receipt;
            row.LastErrorCode = errorCode;
            row.LastErrorMessage = errorCode is null ? null : BuildReceiptMismatchMessage(row, receipt);

            row.State = state;
            row.DeliveredAt = state is OutboundTransferState.Delivered ? now : null;
            return state is OutboundTransferState.Delivered ? "delivered" : "receipt_mismatch";
        }, cancellationToken);
    }

    /// <summary>
    /// Settles a transfer from a DESTINATION-VERIFIED receipt (TPS-FR-142 fresh receipt): the
    /// caller has asked the destination which pushed objects it actually holds and derived the
    /// receipt from that live answer. This is the only path that may settle a Failed row to
    /// Delivered — an operator-typed or push-time claim can never do so — and it still obeys the
    /// matching rule: a receipt that misses or rejects any payload ref fails the transfer instead.
    /// Pending (never attempted) and Delivered rows are refused.
    /// </summary>
    public Task<TransferView> ReconcileFromVerificationAsync(
        ClinicalActor actor,
        Guid transferId,
        OutboundReceipt verifiedReceipt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(verifiedReceipt);
        return MutateAsync(actor, transferId, (row, now) =>
        {
            if (row.State is OutboundTransferState.Pending or OutboundTransferState.Delivered)
            {
                throw new ClinicalConflictException(
                    RadPlanErrorCodes.OutboundInvalidTransition,
                    $"Outbound transfer {transferId} is {row.State}; only in-flight, failed or flagged transfers can be settled from destination verification.");
            }

            var (state, errorCode) = OutboundTransferRules.ResolveReceiptOutcome(row, verifiedReceipt);
            row.Receipt = verifiedReceipt;
            row.LastErrorCode = errorCode;
            row.LastErrorMessage = errorCode is null ? null : BuildReceiptMismatchMessage(row, verifiedReceipt);
            row.State = state;
            row.DeliveredAt = state is OutboundTransferState.Delivered ? now : null;
            return state is OutboundTransferState.Delivered ? "verified_delivered" : "verified_receipt_mismatch";
        }, cancellationToken);
    }

    /// <summary>Records an attempt failure with typed diagnostics.</summary>
    public Task<TransferView> MarkFailedAsync(ClinicalActor actor, Guid transferId, string errorCode, string errorMessage, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return MutateAsync(actor, transferId, (row, _) =>
        {
            if (row.State is not OutboundTransferState.InFlight)
            {
                throw new ClinicalConflictException(
                    RadPlanErrorCodes.OutboundInvalidTransition,
                    $"Outbound transfer {transferId} is {row.State}; only in-flight transfers can fail.");
            }

            row.State = OutboundTransferState.Failed;
            row.LastErrorCode = Truncate(errorCode, MaxErrorCodeLength);
            row.LastErrorMessage = Truncate(errorMessage, MaxErrorMessageLength);
            return "attempt_failed";
        }, cancellationToken);
    }

    /// <summary>Operator retry: re-queues a failed/reconciliation transfer (bounded attempts).</summary>
    public Task<TransferView> RetryAsync(ClinicalActor actor, Guid transferId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return MutateAsync(actor, transferId, (row, _) =>
        {
            if (!OutboundTransferRules.CanRetry(row))
            {
                throw row.AttemptCount >= row.MaxAttempts
                    ? new ClinicalConflictException(
                        RadPlanErrorCodes.OutboundAttemptsExhausted,
                        $"Outbound transfer {transferId} exhausted its {row.MaxAttempts} attempts.")
                    : new ClinicalConflictException(
                        RadPlanErrorCodes.OutboundInvalidTransition,
                        $"Outbound transfer {transferId} is {row.State}; only failed or reconciliation transfers can be retried.");
            }

            row.State = OutboundTransferState.Pending;
            row.LastErrorCode = null;
            row.LastErrorMessage = null;
            return "retried";
        }, cancellationToken);
    }

    /// <summary>
    /// Flags a transfer whose fresh destination state contradicts the journal (delivered or
    /// in-flight rows), or a failed transfer that the destination actually received. Flagging
    /// never deletes or resets: reconciliation settles later from a fresh receipt.
    /// </summary>
    public Task<TransferView> FlagNeedsReconciliationAsync(ClinicalActor actor, Guid transferId, string reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return MutateAsync(actor, transferId, (row, _) =>
        {
            if (row.State is not (OutboundTransferState.Delivered or OutboundTransferState.InFlight or OutboundTransferState.Failed))
            {
                throw new ClinicalConflictException(
                    RadPlanErrorCodes.OutboundInvalidTransition,
                    $"Outbound transfer {transferId} is {row.State}; only delivered, in-flight or failed transfers can be flagged for reconciliation.");
            }

            row.State = OutboundTransferState.NeedsReconciliation;
            row.LastErrorCode = OutboundTransferRules.ReceiptMismatch;
            row.LastErrorMessage = Truncate(reason, MaxErrorMessageLength);
            return "needs_reconciliation";
        }, cancellationToken);
    }

    /// <summary>Loads a single transfer by id (PHI-free view).</summary>
    public async Task<TransferView> GetAsync(Guid transferId, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await context.OutboundTransfers
            .AsNoTracking()
            .SingleOrDefaultAsync(record => record.TransferId == transferId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ClinicalNotFoundException($"Outbound transfer {transferId} does not exist.");
        return ToView(row);
    }

    /// <summary>Lists the most recent transfers, optionally filtered by destination label.</summary>
    public async Task<IReadOnlyList<TransferView>> ListAsync(int limit, string? destinationLabel = null, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = context.OutboundTransfers.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(destinationLabel))
        {
            query = query.Where(row => row.DestinationLabel == destinationLabel.Trim());
        }

        var rows = await query
            .OrderByDescending(row => row.UpdatedAt)
            .Take(Math.Clamp(limit, 1, 200))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(ToView).ToList();
    }

    /// <summary>
    /// Single-transaction read-modify-write under a per-transfer advisory lock. The mutation
    /// returns the audit outcome slug. Throwing inside the mutation rolls the transition back.
    /// </summary>
    private async Task<TransferView> MutateAsync(
        ClinicalActor actor,
        Guid transferId,
        Func<OutboundTransferRecord, DateTimeOffset, string> mutate,
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await context.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock(hashtext({0}))",
            new object[] { $"outbound-transfer\u001f{transferId:N}" },
            cancellationToken).ConfigureAwait(false);

        var row = await context.OutboundTransfers
            .SingleOrDefaultAsync(record => record.TransferId == transferId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ClinicalNotFoundException($"Outbound transfer {transferId} does not exist.");

        var now = _timeProvider.GetUtcNow();
        var outcome = mutate(row, now);
        row.UpdatedAt = now;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Outbound transfer {TransferId} is now {State} ({Outcome}) after {Attempts} attempt(s) by {Actor}",
            row.TransferId, row.State, outcome, row.AttemptCount, actor.Identity);
        return ToView(row);
    }

    private static void ValidatePayloadRefs(IReadOnlyList<OutboundPayloadRef>? references)
    {
        if (references is null || references.Count == 0)
        {
            throw new InvalidOperationException("An outbound transfer must reference at least one payload.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reference in references)
        {
            if (reference is null
                || string.IsNullOrWhiteSpace(reference.SourceId)
                || string.IsNullOrWhiteSpace(reference.ChecksumSha256)
                || reference.ByteLength < 0)
            {
                throw new InvalidOperationException(
                    "Every payload reference requires a sourceId, a SHA-256 checksum and a non-negative byteLength.");
            }

            if (reference.ChecksumSha256.Length != 64 || !reference.ChecksumSha256.All(char.IsAsciiHexDigitLower))
            {
                throw new InvalidOperationException(
                    $"Payload reference {reference.SourceId} has a malformed checksumSha256; expected 64 lowercase hex characters.");
            }

            if (!seen.Add(reference.SourceId))
            {
                throw new InvalidOperationException(
                    $"Payload reference sourceId '{reference.SourceId}' appears more than once; payloads must be distinct.");
            }
        }
    }

    private static bool SamePayloadSet(IReadOnlyList<OutboundPayloadRef> recorded, IReadOnlyList<OutboundPayloadRef> requested)
    {
        if (recorded.Count != requested.Count)
        {
            return false;
        }

        var bySourceId = recorded.ToDictionary(reference => reference.SourceId, StringComparer.Ordinal);
        foreach (var reference in requested)
        {
            if (!bySourceId.TryGetValue(reference.SourceId, out var existing)
                || !string.Equals(existing.ChecksumSha256, reference.ChecksumSha256, StringComparison.Ordinal)
                || existing.ByteLength != reference.ByteLength)
            {
                return false;
            }
        }

        return true;
    }

    private static string BuildReceiptMismatchMessage(OutboundTransferRecord row, OutboundReceipt receipt)
    {
        var accepted = new HashSet<string>(receipt.AcceptedSourceIds, StringComparer.Ordinal);
        var rejected = new HashSet<string>(receipt.RejectedSourceIds, StringComparer.Ordinal);
        var notDelivered = row.PayloadRefs
            .Where(reference => !accepted.Contains(reference.SourceId) || rejected.Contains(reference.SourceId))
            .Select(reference => reference.SourceId)
            .ToList();
        return Truncate(
            $"Destination receipt {receipt.OperationId} did not acknowledge every payload "
            + $"(accepted {receipt.AcceptedSourceIds.Count} of {row.PayloadRefs.Count}, rejected {receipt.RejectedSourceIds.Count}); "
            + $"not delivered: {string.Join(", ", notDelivered)}",
            MaxErrorMessageLength)!;
    }

    private static string? Truncate(string? value, int maxLength) =>
        value is null || value.Length <= maxLength ? value : value[..maxLength];

    private static TransferView ToView(OutboundTransferRecord row) => new(
        row.TransferId,
        row.DestinationKind,
        row.DestinationLabel,
        row.IdempotencyKey,
        row.PayloadRefs,
        row.StagedBatchId,
        row.State,
        row.AttemptCount,
        row.MaxAttempts,
        row.Receipt,
        row.LastErrorCode,
        row.LastErrorMessage,
        row.LastAttemptAt,
        row.DeliveredAt,
        row.CreatedAt,
        row.UpdatedAt);
}
