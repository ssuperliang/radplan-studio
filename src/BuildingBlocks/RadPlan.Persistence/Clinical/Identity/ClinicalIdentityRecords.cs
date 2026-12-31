namespace RadPlan.Persistence.Clinical;

/// <summary>
/// Canonical clinical root identity (T2.1.1). A patient is identified internally by a stable UUID;
/// external identifiers (issuer-qualified DICOM PatientID values) are separate
/// <see cref="PatientIdentifierRecord"/> rows. Merging is always an explicit reconciliation
/// decision recorded on <see cref="PatientIdentityConflictRecord"/> — ambiguous identity is never
/// merged silently.
/// </summary>
public sealed class PatientRecord
{
    public Guid PatientId { get; set; }

    /// <summary>Lifecycle status; a merged patient is retained for history but is not active.</summary>
    public PatientStatus Status { get; set; } = PatientStatus.Active;

    /// <summary>Surviving patient when <see cref="Status"/> is <see cref="PatientStatus.Merged"/>.</summary>
    public Guid? MergedIntoPatientId { get; set; }

    /// <summary>Human-facing label used to distinguish similarly named patients; display data, not clinical identity.</summary>
    public string? DisplayLabel { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public enum PatientStatus
{
    Active,
    Merged,
}

/// <summary>
/// An external patient identifier: issuer (issuing authority; empty string for unqualified
/// DICOM PatientID values) plus the identifier itself. Exactly one active binding
/// <c>(issuer, identifier) → patient</c> may exist (enforced by a unique index); conflicting
/// claims are recorded as <see cref="PatientIdentityConflictRecord"/> rows and never silently
/// re-bound or merged.
/// </summary>
public sealed class PatientIdentifierRecord
{
    public Guid IdentifierId { get; set; }

    public Guid PatientId { get; set; }

    /// <summary>Issuing authority; empty string for unqualified identifiers.</summary>
    public string Issuer { get; set; } = string.Empty;

    public string Identifier { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// An explicit, unresolved or resolved identity reconciliation. Created whenever an identifier
/// binding would collide with a different patient. Resolution is a positive decision by an actor
/// (<see cref="IdentityConflictResolution"/>); while a conflict is open, identity lookups for the
/// affected <c>(issuer, identifier)</c> report ambiguous and mutations are refused.
/// </summary>
public sealed class PatientIdentityConflictRecord
{
    public Guid ConflictId { get; set; }

    public string Issuer { get; set; } = string.Empty;

    public string Identifier { get; set; } = string.Empty;

    /// <summary>Patient currently holding the identifier binding.</summary>
    public Guid ExistingPatientId { get; set; }

    /// <summary>Patient the conflicting identifier claim came from, when known.</summary>
    public Guid? IncomingPatientId { get; set; }

    /// <summary>Free-form description of the incoming claim (source system, demographics hint); display data.</summary>
    public string? IncomingDetail { get; set; }

    public IdentityConflictStatus Status { get; set; } = IdentityConflictStatus.Open;

    /// <summary>Patient kept by the resolution decision, when the resolution selects one.</summary>
    public Guid? ResolvedPatientId { get; set; }

    public string? ResolvedBy { get; set; }

    public DateTimeOffset? ResolvedAt { get; set; }

    public string? ResolutionNote { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public enum IdentityConflictStatus
{
    Open,
    Merged,
    KeptSeparate,
    ResolvedOther,
}

public enum IdentityConflictResolution
{
    /// <summary>Merge the two conflicting patients into the explicitly selected survivor.</summary>
    Merge,

    /// <summary>Keep both patients; the identifier stays bound to the existing patient.</summary>
    KeepSeparate,

    /// <summary>Any other explicitly recorded outcome (for example "third party confirmed different person").</summary>
    ResolvedOther,
}

/// <summary>A treatment course belonging to exactly one patient.</summary>
public sealed class CourseRecord
{
    public Guid CourseId { get; set; }

    public Guid PatientId { get; set; }

    /// <summary>Course label unique within the patient (DICOM RT course identification analogue).</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>Curative/palliative/… intent when known; free-form, display data.</summary>
    public string? Intent { get; set; }

    public CourseStatus Status { get; set; } = CourseStatus.Active;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public enum CourseStatus
{
    Active,
    Completed,
    Cancelled,
}

/// <summary>
/// DICOM study anchor in the <c>imaging</c> schema. Cross-schema reference to the patient is a
/// typed internal UUID validated by the service layer — no cross-schema foreign key (module
/// boundaries; entry review D1).
/// </summary>
public sealed class StudyRecord
{
    public Guid StudyId { get; set; }

    /// <summary>Internal patient UUID; service-enforced reference into the <c>patient</c> schema.</summary>
    public Guid PatientId { get; set; }

    public string StudyInstanceUid { get; set; } = string.Empty;

    public DateTimeOffset? StudyDate { get; set; }

    public string? Description { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// DICOM series anchor in the <c>imaging</c> schema. The frame of reference is stored explicitly;
/// it is never inferred (architecture §5.3).
/// </summary>
public sealed class SeriesRecord
{
    public Guid SeriesId { get; set; }

    public Guid StudyId { get; set; }

    public string SeriesInstanceUid { get; set; } = string.Empty;

    public string Modality { get; set; } = string.Empty;

    public string? FrameOfReferenceUid { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
