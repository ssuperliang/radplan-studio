namespace RadPlan.Persistence.Clinical;

/// <summary>
/// One staged import run (T2.2.4): a batch of DICOM instances quarantined into the staging area
/// before any canonical clinical mutation. The batch carries only PHI-free control data;
/// per-instance identity fields live on <see cref="StagedInstanceRecord"/> and are never logged.
/// </summary>
public sealed class ImportBatchRecord
{
    public Guid BatchId { get; set; }

    /// <summary>Connector source kind the instances were read from (folder/dimse/dicomweb/…).</summary>
    public string SourceKind { get; set; } = string.Empty;

    /// <summary>Human-facing source label (folder root, AE title, endpoint); display data.</summary>
    public string? SourceLabel { get; set; }

    /// <summary>Rollup state over the staged instances; recomputed on resolution and publish.</summary>
    public ImportBatchStatus Status { get; set; } = ImportBatchStatus.Staging;

    /// <summary>Optional idempotency key of the publish call; a replay returns the same result.</summary>
    public string? PublishIdempotencyKey { get; set; }

    public DateTimeOffset? PublishedAt { get; set; }

    public string CreatedByIdentity { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Staged instances of this batch (loaded explicitly by the staging service).</summary>
    public List<StagedInstanceRecord> Instances { get; set; } = [];
}

/// <summary>
/// One DICOM instance quarantined in the staging area (T2.2.4). Identity and reference fields are
/// extracted server-side from the actual Part 10 bytes; the object state machine
/// (<see cref="StagedObjectState"/>) is computed by the staging rules, never by callers. PHI
/// columns (patient name/birth date/sex and the issuer-qualified identifier) exist for identity
/// matching and reconciliation display only — they must never reach logs or audit payloads.
/// </summary>
public sealed class StagedInstanceRecord
{
    public Guid StagedInstanceId { get; set; }

    public Guid BatchId { get; set; }

    public string SourceKind { get; set; } = string.Empty;

    /// <summary>Source location hint (relative path, AE title, endpoint); display data, PHI-free.</summary>
    public string? SourceLocation { get; set; }

    // DICOM identifiers (opaque, externally linkable — never logged).
    public string? StudyInstanceUid { get; set; }

    public string? SeriesInstanceUid { get; set; }

    public string? SopInstanceUid { get; set; }

    public string? SopClassUid { get; set; }

    public string? Modality { get; set; }

    public string? TransferSyntaxUid { get; set; }

    public string? FrameOfReferenceUid { get; set; }

    // Patient identity (PHI — never log). The identifier plus issuer drive the identity match;
    // demographics are display data for an operator-driven reconciliation only.
    public string PatientIdentifier { get; set; } = string.Empty;

    public string PatientIdentifierIssuer { get; set; } = string.Empty;

    public string? PatientName { get; set; }

    public string? PatientBirthDate { get; set; }

    public string? PatientSex { get; set; }

    public string? InstanceNumber { get; set; }

    /// <summary>SOP Instance UIDs referenced by this instance (RTSS contours, plan structure set, dose plan, …).</summary>
    public List<string> ReferencedSopInstanceUids { get; set; } = [];

    public long ByteLength { get; set; }

    /// <summary>SHA-256 over the raw Part 10 bytes; the content-address of the instance.</summary>
    public string ChecksumSha256 { get; set; } = string.Empty;

    /// <summary>Object state of the staged instance (architecture v0.3 §4 state machine).</summary>
    public StagedObjectState ObjectState { get; set; } = StagedObjectState.Quarantined;

    /// <summary>Canonical patient the identity matched to, when the lookup succeeded.</summary>
    public Guid? MatchedPatientId { get; set; }

    /// <summary>Structured, actionable diagnostics; PHI-free by contract.</summary>
    public List<StagedDiagnostic> Diagnostics { get; set; } = [];

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>One structured, actionable staging diagnostic. PHI-free by contract.</summary>
public sealed record StagedDiagnostic(string Code, string Message)
{
    public override string ToString() => $"{Code}: {Message}";
}

/// <summary>
/// State of one staged DICOM instance (architecture v0.3 §4): complete/partial/unresolved/
/// conflicting/quarantined, plus the post-publish terminal state. Only
/// <see cref="StagedObjectState.Complete"/> instances are publishable — the red line is enforced
/// server-side, never by client convention.
/// </summary>
public enum StagedObjectState
{
    /// <summary>Not parseable or identity ambiguous; needs operator action before anything else.</summary>
    Quarantined,

    /// <summary>Same SOP Instance UID observed with differing bytes; flagged, never overwritten.</summary>
    Conflicting,

    /// <summary>Identity resolved but required references (series/structure set/plan/frame of reference) are missing.</summary>
    Unresolved,

    /// <summary>
    /// Identity resolved and some required references resolved but not all; flagged and
    /// non-releasable like <see cref="Unresolved"/> — stage the missing instances and re-resolve.
    /// </summary>
    Partial,

    /// <summary>Identity resolved and every required reference resolved; publishable.</summary>
    Complete,

    /// <summary>Published into the canonical graph (terminal; rows are kept for provenance and re-import detection).</summary>
    Published,
}

/// <summary>Rollup status of a staged import batch, computed from its instance states.</summary>
public enum ImportBatchStatus
{
    /// <summary>Instances staged; resolution has not run (or re-ran) to a final verdict yet.</summary>
    Staging,

    /// <summary>Every instance is publishable.</summary>
    Ready,

    /// <summary>Some instances are publishable and some are quarantined/conflicting/unresolved.</summary>
    Partial,

    /// <summary>No instance is publishable.</summary>
    Blocked,

    /// <summary>The batch was published into the canonical graph.</summary>
    Published,
}
