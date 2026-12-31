namespace RadPlan.Persistence.Clinical;

/// <summary>Outcome of an identity lookup for an <c>(issuer, identifier)</c> pair.</summary>
public enum IdentityLookupOutcome
{
    Matched,
    Ambiguous,
    Unmatched,
}

public sealed record IdentityLookupResult(
    IdentityLookupOutcome Outcome,
    Guid? PatientId,
    Guid? ConflictId,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);

public enum PatientRegistrationOutcome
{
    /// <summary>A new patient and its first identifier binding were created.</summary>
    Created,

    /// <summary>The identifier was already registered; the existing patient is returned (idempotent).</summary>
    Existing,

    /// <summary>An open reconciliation conflict exists for this identity; nothing was created.</summary>
    Ambiguous,
}

public sealed record PatientRegistrationResult(
    PatientRegistrationOutcome Outcome,
    Guid? PatientId,
    Guid? ConflictId,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);

public enum IdentifierAttachmentOutcome
{
    Attached,
    AlreadyAttached,
    /// <summary>The identifier is bound to a different patient; an explicit conflict was recorded and nothing was re-bound.</summary>
    ConflictRecorded,
}

public sealed record IdentifierAttachmentResult(
    IdentifierAttachmentOutcome Outcome,
    Guid PatientId,
    Guid? ConflictId,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);

public sealed record PatientMergeResult(
    Guid SourcePatientId,
    Guid TargetPatientId,
    int RepointedIdentifiers,
    IReadOnlyList<string> DroppedDuplicateIdentifiers,
    int RepointedCourses,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);

public sealed record ConflictResolutionResult(
    Guid ConflictId,
    IdentityConflictStatus Status,
    Guid? ResolvedPatientId,
    PatientMergeResult? Merge,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);

public sealed record CourseRegistrationResult(Guid CourseId, IReadOnlyList<ClinicalDiagnostic> Diagnostics);

public enum StudyRegistrationOutcome
{
    Created,
    /// <summary>The study instance UID is already registered (idempotent); the existing study is returned.</summary>
    Existing,
}

public sealed record StudyRegistrationResult(
    StudyRegistrationOutcome Outcome,
    Guid StudyId,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);

public enum SeriesRegistrationOutcome
{
    Created,
    /// <summary>The series instance UID is already registered (idempotent); the existing series is returned.</summary>
    Existing,
}

public sealed record SeriesRegistrationResult(
    SeriesRegistrationOutcome Outcome,
    Guid SeriesId,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);
