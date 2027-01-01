namespace RadPlan.Persistence.Clinical;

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
    /// <summary>Stable machine-readable refusal codes (PHI-free).</summary>
    public const string InvalidTransition = "outbound.invalid_transition";
    public const string AttemptsExhausted = "outbound.attempts_exhausted";
    public const string ReceiptMismatch = "outbound.receipt_mismatch";
    public const string IdempotentDuplicate = "outbound.idempotent_duplicate";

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
    /// ids cover every payload ref (a receipt is the ONLY path to Delivered).
    /// </summary>
    public static (OutboundTransferState State, string? ErrorCode) ResolveReceiptOutcome(
        OutboundTransferRecord transfer,
        OutboundReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        ArgumentNullException.ThrowIfNull(receipt);

        var accepted = new HashSet<string>(receipt.AcceptedSourceIds, StringComparer.Ordinal);
        var missing = transfer.PayloadRefs
            .Where(reference => !accepted.Contains(reference.SourceId))
            .Select(reference => reference.SourceId)
            .ToList();

        if (missing.Count > 0)
        {
            return (OutboundTransferState.Failed, ReceiptMismatch);
        }

        return (OutboundTransferState.Delivered, null);
    }
}
