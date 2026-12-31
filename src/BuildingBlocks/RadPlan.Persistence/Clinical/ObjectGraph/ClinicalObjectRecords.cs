namespace RadPlan.Persistence.Clinical;

/// <summary>
/// Canonical clinical object registry row (T2.1.2). An object is a logical clinical entity (an
/// image series, a structure set, a plan, …) identified by a stable internal UUID; its content
/// versions are revisions (T2.1.3). External DICOM UIDs are typed attributes
/// (<see cref="DicomUid"/>), never primary keys, and are unique per object kind when present.
/// </summary>
public sealed class ClinicalObjectRecord
{
    public Guid ObjectId { get; set; }

    /// <summary>Patient the object belongs to (intra-schema foreign key into the patient schema).</summary>
    public Guid PatientId { get; set; }

    /// <summary>Optional course the object is filed under.</summary>
    public Guid? CourseId { get; set; }

    public ClinicalObjectKind Kind { get; set; }

    /// <summary>Human-facing logical name (series description, plan name, …); display data.</summary>
    public string? LogicalName { get; set; }

    /// <summary>External DICOM UID when the object corresponds to a DICOM instance hierarchy.</summary>
    public string? DicomUid { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// Strongly typed kind of a canonical clinical object. Stored as text (never a bare string
/// written by callers — callers pass the enum); the closed relation compatibility matrix in
/// <see cref="ClinicalReferenceRules"/> governs which kinds may be connected.
/// </summary>
public enum ClinicalObjectKind
{
    ImageSeries,
    ImageVolume,
    Registration,
    StructureSet,
    Plan,
    Dose,
    Prescription,
    MachineModel,
    BeamSet,
}

/// <summary>
/// A typed many-to-many reference between canonical clinical objects (T2.1.2, ADR-013). The
/// classic RT workflow tree is a navigation projection of these edges, never the schema.
/// </summary>
public sealed class ClinicalObjectReferenceRecord
{
    public Guid ReferenceId { get; set; }

    public Guid SourceObjectId { get; set; }

    public Guid TargetObjectId { get; set; }

    public ClinicalReferenceType RelationType { get; set; }

    public ClinicalReferenceRole Role { get; set; } = ClinicalReferenceRole.Unspecified;

    /// <summary>Whether the target is registered, checked and compatible; never inferred.</summary>
    public ClinicalReferenceValidationState ValidationState { get; set; } = ClinicalReferenceValidationState.Unresolved;

    /// <summary>Actor that created the reference (provenance).</summary>
    public string CreatedByIdentity { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Strongly typed clinical relation. The allowed (source kind, relation, target kind) triples are closed.</summary>
public enum ClinicalReferenceType
{
    /// <summary>RT structure set contour image references (structure set → image series).</summary>
    ContourReferencesImageSeries,

    /// <summary>Plan is defined on the structure set (plan → structure set).</summary>
    PlanUsesStructureSet,

    /// <summary>Dose distribution computed/imported for the plan (dose → plan).</summary>
    DoseForPlan,

    /// <summary>Registration links an image series (registration → image series; one edge per side with roles).</summary>
    RegistrationLinksSeries,

    /// <summary>Derived image volume backs its source series (volume → series).</summary>
    ImageVolumeDerivedFromSeries,

    /// <summary>Prescription belongs to the plan (prescription → plan).</summary>
    PrescriptionBelongsToPlan,

    /// <summary>Plan is planned for the machine model (plan → machine model).</summary>
    MachineModelUsedByPlan,

    /// <summary>Beam set belongs to the plan (beam set → plan).</summary>
    BeamSetBelongsToPlan,
}

/// <summary>Role of one reference edge when the relation distinguishes sides (registrations) or priorities.</summary>
public enum ClinicalReferenceRole
{
    Unspecified,
    Primary,
    Source,
    Target,
    Derived,
}

public enum ClinicalReferenceValidationState
{
    /// <summary>Target registered but not yet checked (for example pending import validation).</summary>
    Unresolved,

    /// <summary>Target checked and compatible (frame of reference, geometry, kind).</summary>
    Validated,

    /// <summary>Target checked and incompatible or missing; recorded, never silently dropped.</summary>
    Invalid,
}
