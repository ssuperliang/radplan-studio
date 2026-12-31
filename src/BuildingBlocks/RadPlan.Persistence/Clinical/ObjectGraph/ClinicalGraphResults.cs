namespace RadPlan.Persistence.Clinical;

public enum ObjectRegistrationOutcome
{
    /// <summary>A new canonical object was created.</summary>
    Created,

    /// <summary>An object of the same kind with the same DICOM UID already exists (idempotent).</summary>
    Existing,
}

public sealed record ObjectRegistrationResult(
    ObjectRegistrationOutcome Outcome,
    Guid ObjectId,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);

public enum ReferenceCreationOutcome
{
    /// <summary>The typed reference edge was created in state <see cref="ClinicalReferenceValidationState.Unresolved"/>.</summary>
    Created,

    /// <summary>An identical edge already exists (idempotent); the existing reference is returned.</summary>
    Existing,

    /// <summary>An existing identical edge was found in a different state; nothing was changed.</summary>
    ExistingWithState,
}

public sealed record ReferenceCreationResult(
    ReferenceCreationOutcome Outcome,
    Guid ReferenceId,
    ClinicalReferenceValidationState ValidationState,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);

public sealed record ReferenceValidationResult(
    Guid ReferenceId,
    ClinicalReferenceValidationState ValidationState,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);

/// <summary>One node of a patient graph projection.</summary>
public sealed record ClinicalGraphNode(
    Guid ObjectId,
    ClinicalObjectKind Kind,
    string? LogicalName,
    string? DicomUid,
    Guid? CourseId);

/// <summary>One typed edge of a patient graph projection.</summary>
public sealed record ClinicalGraphEdge(
    Guid ReferenceId,
    Guid SourceObjectId,
    Guid TargetObjectId,
    ClinicalReferenceType RelationType,
    ClinicalReferenceRole Role,
    ClinicalReferenceValidationState ValidationState);

/// <summary>
/// Navigation projection of the canonical graph for one patient (ADR-013: the classic RT tree is
/// computed from typed edges, never enforced by schema).
/// </summary>
public sealed record PatientClinicalGraph(
    Guid PatientId,
    IReadOnlyList<ClinicalGraphNode> Objects,
    IReadOnlyList<ClinicalGraphEdge> References);
