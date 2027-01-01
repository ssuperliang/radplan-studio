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
/// matching receipt).
/// </summary>
public sealed class OutboundTransferJournalService
{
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
    /// idempotency key). Re-submitting a Delivered transfer NEVER re-queues it.
    /// </summary>
    public async Task<(TransferView View, bool Created)> CreateAsync(ClinicalActor actor, TransferCreateRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DestinationKind);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DestinationLabel);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.IdempotencyKey);
        if (request.PayloadRefs.Count == 0)
        {
            throw new InvalidOperationException("An outbound transfer must reference at least one payload.");
        }

        var now = _timeProvider.GetUtcNow();
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var destinationKind = request.DestinationKind.Trim();
        var destinationLabel = request.DestinationLabel.Trim();
        var idempotencyKey = request.IdempotencyKey.Trim();

        var lockKey = System.HashCode.Combine(destinationKind, destinationLabel, idempotencyKey) & 0x7FFFFFFF;
        await context.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock({0})", new object[] { lockKey }, cancellationToken).ConfigureAwait(false);

        var existing = await context.OutboundTransfers
            .SingleOrDefaultAsync(row =>
                row.DestinationKind == destinationKind
                && row.DestinationLabel == destinationLabel
                && row.IdempotencyKey == idempotencyKey, cancellationToken)
            .ConfigureAwait(false);

        if (existing is not null)
        {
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

        _logger.LogInformation(
            "Recorded outbound transfer {TransferId} to {DestinationLabel} ({DestinationKind}) with {Count} payloads by {Actor}",
            row.TransferId, destinationLabel, destinationKind, row.PayloadRefs.Count, actor.Identity);
        return (ToView(row), Created: true);
    }

    /// <summary>Marks an attempt in flight. Refuses exhausted attempts and illegal states.</summary>
    public async Task<TransferView> StartAttemptAsync(ClinicalActor actor, Guid transferId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var row = await LoadAsync(actor, transferId, cancellationToken).ConfigureAwait(false);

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

        row.State = OutboundTransferState.InFlight;
        row.AttemptCount++;
        row.LastAttemptAt = _timeProvider.GetUtcNow();
        row.LastErrorCode = null;
        row.LastErrorMessage = null;
        row.UpdatedAt = _timeProvider.GetUtcNow();
        await contextSaveAsync(actor, row, "attempt_started", cancellationToken).ConfigureAwait(false);
        return ToView(row);
    }

    /// <summary>
    /// Marks a transfer Delivered FROM A MATCHING RECEIPT — the only path to Delivered. A receipt
    /// that does not acknowledge every payload ref is recorded and the transfer fails instead
    /// (TPS-FR-142: no inferred success from a missing/partial response).
    /// </summary>
    public async Task<TransferView> MarkFromReceiptAsync(ClinicalActor actor, Guid transferId, OutboundReceipt receipt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(receipt);
        var row = await LoadAsync(actor, transferId, cancellationToken).ConfigureAwait(false);

        if (row.State is not (OutboundTransferState.InFlight or OutboundTransferState.NeedsReconciliation or OutboundTransferState.Failed))
        {
            throw new ClinicalConflictException(
                RadPlanErrorCodes.OutboundInvalidTransition,
                $"Outbound transfer {transferId} is {row.State}; a receipt can only settle in-flight or reconciliation states.");
        }

        var (state, errorCode) = OutboundTransferRules.ResolveReceiptOutcome(row, receipt);
        row.Receipt = receipt;
        row.LastErrorCode = errorCode;
        row.LastErrorMessage = errorCode is null
            ? null
            : $"Destination acknowledged {receipt.AcceptedSourceIds.Count} of {row.PayloadRefs.Count} payloads; missing: {string.Join(", ", row.PayloadRefs.Select(r => r.SourceId).Except(receipt.AcceptedSourceIds))}";

        if (row.State is OutboundTransferState.InFlight && state is OutboundTransferState.Delivered)
        {
            row.State = OutboundTransferState.Delivered;
            row.DeliveredAt = _timeProvider.GetUtcNow();
        }
        else if (row.State is OutboundTransferState.NeedsReconciliation or OutboundTransferState.Failed)
        {
            // Reconciliation may settle to Delivered/Failed; contradictory Delivered rows are
            // flagged for reconciliation, never silently reset (T2.3.4 entry decision D4).
            row.State = state;
            row.DeliveredAt = state is OutboundTransferState.Delivered ? _timeProvider.GetUtcNow() : row.DeliveredAt;
        }
        else
        {
            row.State = OutboundTransferState.Failed;
        }

        row.UpdatedAt = _timeProvider.GetUtcNow();
        await contextSaveAsync(actor, row, state is OutboundTransferState.Delivered ? "delivered" : "receipt_mismatch", cancellationToken).ConfigureAwait(false);
        return ToView(row);
    }

    /// <summary>Records an attempt failure with typed diagnostics.</summary>
    public async Task<TransferView> MarkFailedAsync(ClinicalActor actor, Guid transferId, string errorCode, string errorMessage, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var row = await LoadAsync(actor, transferId, cancellationToken).ConfigureAwait(false);

        if (row.State is not OutboundTransferState.InFlight)
        {
            throw new ClinicalConflictException(
                RadPlanErrorCodes.OutboundInvalidTransition,
                $"Outbound transfer {transferId} is {row.State}; only in-flight transfers can fail.");
        }

        row.State = OutboundTransferState.Failed;
        row.LastErrorCode = errorCode;
        row.LastErrorMessage = errorMessage;
        row.UpdatedAt = _timeProvider.GetUtcNow();
        await contextSaveAsync(actor, row, "attempt_failed", cancellationToken).ConfigureAwait(false);
        return ToView(row);
    }

    /// <summary>Operator retry: re-queues a failed/reconciliation transfer (bounded attempts).</summary>
    public async Task<TransferView> RetryAsync(ClinicalActor actor, Guid transferId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var row = await LoadAsync(actor, transferId, cancellationToken).ConfigureAwait(false);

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

        // A Delivered row is terminal evidence; retry is only meaningful for failure states.
        if (row.State is OutboundTransferState.Delivered)
        {
            throw new ClinicalConflictException(
                RadPlanErrorCodes.OutboundInvalidTransition,
                $"Outbound transfer {transferId} is Delivered; use reconciliation to contradict it.");
        }

        row.State = OutboundTransferState.Pending;
        row.LastErrorCode = null;
        row.LastErrorMessage = null;
        row.UpdatedAt = _timeProvider.GetUtcNow();
        await contextSaveAsync(actor, row, "retried", cancellationToken).ConfigureAwait(false);
        return ToView(row);
    }

    /// <summary>Flags a delivered transfer whose fresh destination state contradicts the journal.</summary>
    public async Task<TransferView> FlagNeedsReconciliationAsync(ClinicalActor actor, Guid transferId, string reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var row = await LoadAsync(actor, transferId, cancellationToken).ConfigureAwait(false);

        if (row.State is not (OutboundTransferState.Delivered or OutboundTransferState.InFlight))
        {
            throw new ClinicalConflictException(
                RadPlanErrorCodes.OutboundInvalidTransition,
                $"Outbound transfer {transferId} is {row.State}; only delivered or in-flight transfers can be flagged for reconciliation.");
        }

        row.State = OutboundTransferState.NeedsReconciliation;
        row.LastErrorCode = OutboundTransferRules.ReceiptMismatch;
        row.LastErrorMessage = reason;
        row.UpdatedAt = _timeProvider.GetUtcNow();
        await contextSaveAsync(actor, row, "needs_reconciliation", cancellationToken).ConfigureAwait(false);
        return ToView(row);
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

    private async Task<OutboundTransferRecord> LoadAsync(ClinicalActor actor, Guid transferId, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await context.OutboundTransfers
            .SingleOrDefaultAsync(record => record.TransferId == transferId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ClinicalNotFoundException($"Outbound transfer {transferId} does not exist.");
        return row;
    }

    // Transitional helper: a fresh context per mutation keeps the caller-context transaction
    // pattern of the F2.1/F2.2 services while the drive endpoint owns the transport window.
    private async Task contextSaveAsync(ClinicalActor actor, OutboundTransferRecord row, string outcome, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        context.OutboundTransfers.Update(row);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogInformation(
            "Outbound transfer {TransferId} is now {State} ({Outcome}) after {Attempts} attempt(s) by {Actor}",
            row.TransferId, row.State, outcome, row.AttemptCount, actor.Identity);
    }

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
