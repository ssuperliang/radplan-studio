namespace RadPlan.Persistence.Clinical;

using System.Text.Json;

/// <summary>
/// One outbound transfer journal entry (T2.3.4, TPS-FR-146): what was pushed to which
/// destination, with checksums, receipts, retries and reconciliation state. The journal is
/// append-in-spirit evidence — state transitions carry the prior attempt history; nothing is
/// deleted. The acceptance red line: a FAILED transfer is never marked delivered; Delivered is
/// only ever set from a matching receipt (TPS-FR-142: no inferred success from missing response).
/// </summary>
public sealed class OutboundTransferRecord
{
    public Guid TransferId { get; set; }

    /// <summary>Destination kind (dimse / dicomweb / custom-api site endpoint label).</summary>
    public string DestinationKind { get; set; } = string.Empty;

    /// <summary>Destination label (deployment-assigned, opaque).</summary>
    public string DestinationLabel { get; set; } = string.Empty;

    /// <summary>
    /// Caller-supplied idempotency key, unique per destination: re-submitting the same transfer
    /// returns the existing entry instead of re-pushing.
    /// </summary>
    public string IdempotencyKey { get; set; } = string.Empty;

    /// <summary>
    /// Payload references: opaque source ids with server-recorded SHA-256 checksums and byte
    /// lengths. PHI-free by contract — source ids and hashes only.
    /// </summary>
    public List<OutboundPayloadRef> PayloadRefs { get; set; } = [];

    /// <summary>
    /// Optional staged import batch this transfer exports from (provenance link into the F2.2
    /// pipeline); opaque reference only.
    /// </summary>
    public Guid? StagedBatchId { get; set; }

    /// <summary>Journal state machine (see <see cref="OutboundTransferState"/>).</summary>
    public OutboundTransferState State { get; set; } = OutboundTransferState.Pending;

    public int AttemptCount { get; set; }

    public int MaxAttempts { get; set; } = 3;

    /// <summary>Last receipt accepted from the destination (null until a push is acknowledged).</summary>
    public OutboundReceipt? Receipt { get; set; }

    /// <summary>Stable code of the last failure (PHI-free).</summary>
    public string? LastErrorCode { get; set; }

    public string? LastErrorMessage { get; set; }

    public DateTimeOffset? LastAttemptAt { get; set; }

    public DateTimeOffset? DeliveredAt { get; set; }

    public string CreatedByIdentity { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// One payload reference recorded on the journal (PHI-free). The optional study/series/SOP
/// instance identities are observed server-side from the verified bytes at attempt time (never a
/// caller claim) so reconciliation can ask the destination whether the object is actually there.
/// </summary>
public sealed record OutboundPayloadRef(string SourceId, string ChecksumSha256, long ByteLength)
{
    public string? StudyInstanceUid { get; init; }

    public string? SeriesInstanceUid { get; init; }

    public string? SopInstanceUid { get; init; }

    /// <summary>True when the object carries the complete identity needed for destination verification.</summary>
    public bool HasObjectIdentity =>
        !string.IsNullOrWhiteSpace(StudyInstanceUid)
        && !string.IsNullOrWhiteSpace(SeriesInstanceUid)
        && !string.IsNullOrWhiteSpace(SopInstanceUid);
}

/// <summary>
/// Server-observed DICOM identity of one pushed object (parsed from the checksum-verified bytes
/// before the push starts). Stored on the journal payload ref for later destination verification.
/// </summary>
public sealed record OutboundObjectIdentity(
    string StudyInstanceUid,
    string SeriesInstanceUid,
    string SopInstanceUid);

/// <summary>
/// A destination receipt: what the remote acknowledged. Delivered is derived from a receipt whose
/// accepted ids cover every payload ref — a missing acknowledgement is never treated as success.
/// </summary>
public sealed record OutboundReceipt(
    string OperationId,
    DateTimeOffset ReceivedAt,
    IReadOnlyList<string> AcceptedSourceIds,
    IReadOnlyList<string> RejectedSourceIds);

/// <summary>Outbound transfer lifecycle (guarded by <see cref="OutboundTransferRules"/> + DB CHECK).</summary>
public enum OutboundTransferState
{
    /// <summary>Recorded; not yet attempted (or re-queued after an operator retry).</summary>
    Pending,

    /// <summary>An attempt is in flight; bytes are (or were) being pushed.</summary>
    InFlight,

    /// <summary>The destination receipt matched every payload ref. Terminal until contradicted.</summary>
    Delivered,

    /// <summary>The last attempt failed with recorded diagnostics. Operator retry only.</summary>
    Failed,

    /// <summary>A receipt contradicted the journal state; reconciliation is required.</summary>
    NeedsReconciliation,
}

/// <summary>JSON helpers for the journal's structured columns.</summary>
public static class OutboundTransferJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
