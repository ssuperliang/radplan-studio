namespace RadPlan.Persistence.Tests;

using RadPlan.Persistence.Clinical;
using Xunit;

/// <summary>
/// Pure state-machine tests for the outbound transfer rules (T2.3.4). The red lines under test:
/// Delivered is only reachable from a matching receipt, failed transfers are never delivered
/// (TPS-FR-142), retries are bounded, and reconciliation never silently resets a row.
/// </summary>
public sealed class OutboundTransferRulesTests
{
    private static readonly OutboundPayloadRef Ref1 = new("obj-1", "aa" + new string('b', 62), 10);
    private static readonly OutboundPayloadRef Ref2 = new("obj-2", "cc" + new string('d', 62), 20);

    private static OutboundTransferRecord Record(
        OutboundTransferState state,
        int attemptCount = 0,
        int maxAttempts = 3) =>
        new()
        {
            TransferId = Guid.NewGuid(),
            PayloadRefs = [Ref1, Ref2],
            State = state,
            AttemptCount = attemptCount,
            MaxAttempts = maxAttempts,
        };

    private static OutboundReceipt Receipt(params string[] acceptedIds) =>
        new("op-1", DateTimeOffset.UtcNow, acceptedIds, []);

    [Fact]
    public void Attempts_start_only_from_pending_with_remaining_quota()
    {
        Assert.True(OutboundTransferRules.CanStartAttempt(Record(OutboundTransferState.Pending)));
        Assert.False(OutboundTransferRules.CanStartAttempt(Record(OutboundTransferState.Pending, attemptCount: 3)));
        Assert.False(OutboundTransferRules.CanStartAttempt(Record(OutboundTransferState.InFlight, attemptCount: 1)));
        Assert.False(OutboundTransferRules.CanStartAttempt(Record(OutboundTransferState.Delivered)));
        Assert.False(OutboundTransferRules.CanStartAttempt(Record(OutboundTransferState.Failed)));
    }

    [Fact]
    public void Retries_are_operator_gated_bounded_and_never_touch_delivered()
    {
        Assert.True(OutboundTransferRules.CanRetry(Record(OutboundTransferState.Failed, attemptCount: 1)));
        Assert.True(OutboundTransferRules.CanRetry(Record(OutboundTransferState.NeedsReconciliation, attemptCount: 1)));
        Assert.False(OutboundTransferRules.CanRetry(Record(OutboundTransferState.Failed, attemptCount: 3)));
        Assert.False(OutboundTransferRules.CanRetry(Record(OutboundTransferState.Pending)));
        Assert.False(OutboundTransferRules.CanRetry(Record(OutboundTransferState.Delivered)));
    }

    [Fact]
    public void A_receipt_covering_every_payload_ref_resolves_delivered()
    {
        var (state, errorCode) = OutboundTransferRules.ResolveReceiptOutcome(
            Record(OutboundTransferState.InFlight), Receipt("obj-1", "obj-2"));
        Assert.Equal(OutboundTransferState.Delivered, state);
        Assert.Null(errorCode);
    }

    [Fact]
    public void A_partial_receipt_never_resolves_delivered()
    {
        // TPS-FR-142: a receipt acknowledging only part of the payload is a failure, not success.
        var (state, errorCode) = OutboundTransferRules.ResolveReceiptOutcome(
            Record(OutboundTransferState.InFlight), Receipt("obj-1"));
        Assert.Equal(OutboundTransferState.Failed, state);
        Assert.Equal(OutboundTransferRules.ReceiptMismatch, errorCode);
    }

    [Fact]
    public void An_empty_receipt_never_resolves_delivered()
    {
        var (state, errorCode) = OutboundTransferRules.ResolveReceiptOutcome(
            Record(OutboundTransferState.InFlight), Receipt());
        Assert.Equal(OutboundTransferState.Failed, state);
        Assert.Equal(OutboundTransferRules.ReceiptMismatch, errorCode);
    }

    [Fact]
    public void Order_of_accepted_ids_does_not_matter()
    {
        var (state, errorCode) = OutboundTransferRules.ResolveReceiptOutcome(
            Record(OutboundTransferState.InFlight), Receipt("obj-2", "obj-1"));
        Assert.Equal(OutboundTransferState.Delivered, state);
        Assert.Null(errorCode);
    }

    [Fact]
    public void A_contradictory_receipt_that_rejects_a_payload_never_resolves_delivered()
    {
        // Fail closed: a payload listed as both accepted and rejected is NOT delivered.
        var contradictory = new OutboundReceipt(
            "op-1", DateTimeOffset.UtcNow, ["obj-1", "obj-2"], ["obj-2"]);
        var (state, errorCode) = OutboundTransferRules.ResolveReceiptOutcome(
            Record(OutboundTransferState.InFlight), contradictory);
        Assert.Equal(OutboundTransferState.Failed, state);
        Assert.Equal(OutboundTransferRules.ReceiptMismatch, errorCode);
    }

    [Fact]
    public void A_rejected_payload_without_acceptance_never_resolves_delivered()
    {
        var rejected = new OutboundReceipt("op-1", DateTimeOffset.UtcNow, ["obj-1"], ["obj-2"]);
        var (state, errorCode) = OutboundTransferRules.ResolveReceiptOutcome(
            Record(OutboundTransferState.NeedsReconciliation), rejected);
        Assert.Equal(OutboundTransferState.Failed, state);
        Assert.Equal(OutboundTransferRules.ReceiptMismatch, errorCode);
    }
}
