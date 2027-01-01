namespace RadPlan.Persistence.Clinical;

using RadPlan.Contracts.Errors;

/// <summary>
/// Pure state-machine rules for the outbound transfer journal (T2.3.4). The red lines:
/// <list type="bullet">
/// <item>Delivered is only reachable from InFlight WITH a matching receipt — a failed transfer is
/// never marked delivered and a missing receipt is never inferred success (TPS-FR-142).</item>
/// <item>Retries are operator/service-triggered and bounded by MaxAttempts.</item>
/// <item>Reconciliation compares receipts against the journal; it may only mark Delivered/Failed,
/// never delete or silently reset a row.</item>
/// </list>
/// </summary>
public static class OutboundTransferRules
{
    /// <summary>Stable machine-readable refusal codes (PHI-free); sourced from the contract registry.</summary>
    public const string InvalidTransition = RadPlanErrorCodes.OutboundInvalidTransition;
    public const string AttemptsExhausted = RadPlanErrorCodes.OutboundAttemptsExhausted;
    public const string ReceiptMismatch = RadPlanErrorCodes.OutboundReceiptMismatch;
    public const string IdempotencyConflict = RadPlanErrorCodes.OutboundIdempotencyConflict;

    /// <summary>True when an attempt may be started from this state.</summary>
    public static bool CanStartAttempt(OutboundTransferRecord transfer) =>
        transfer.State is OutboundTransferState.Pending
        && transfer.AttemptCount < transfer.MaxAttempts;

    /// <summary>True when the operator may re-queue this transfer for another attempt.</summary>
    public static bool CanRetry(OutboundTransferRecord transfer) =>
        (transfer.State is OutboundTransferState.Failed or OutboundTransferState.NeedsReconciliation)
        && transfer.AttemptCount < transfer.MaxAttempts;

    /// <summary>
    /// Derives the post-attempt state from a receipt: Delivered only when the receipt's accepted
    /// ids cover every payload ref AND no payload ref is listed as rejected (a receipt is the ONLY
    /// path to Delivered; a contradictory receipt fails closed).
    /// </summary>
    public static (OutboundTransferState State, string? ErrorCode) ResolveReceiptOutcome(
        OutboundTransferRecord transfer,
        OutboundReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        ArgumentNullException.ThrowIfNull(receipt);

        var accepted = new HashSet<string>(receipt.AcceptedSourceIds, StringComparer.Ordinal);
        var rejected = new HashSet<string>(receipt.RejectedSourceIds, StringComparer.Ordinal);
        var unsatisfied = transfer.PayloadRefs
            .Where(reference => !accepted.Contains(reference.SourceId) || rejected.Contains(reference.SourceId))
            .Select(reference => reference.SourceId)
            .ToList();

        if (unsatisfied.Count > 0)
        {
            return (OutboundTransferState.Failed, ReceiptMismatch);
        }

        return (OutboundTransferState.Delivered, null);
    }
}
