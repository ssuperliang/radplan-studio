namespace RadPlan.Persistence.Clinical;

public enum RevisionCreationOutcome
{
    /// <summary>A new draft revision was created for the object.</summary>
    Created,

    /// <summary>An earlier create with the same idempotency key is returned (durable-operation idempotency, architecture §6).</summary>
    IdempotentReplay,
}

public sealed record RevisionCreationResult(
    RevisionCreationOutcome Outcome,
    Guid RevisionId,
    int RevisionNo,
    string RevisionToken,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);

public sealed record RevisionTransitionResult(
    Guid RevisionId,
    ClinicalRevisionStatus Status,
    string RevisionToken,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);

public sealed record RevisionSnapshot(
    Guid RevisionId,
    Guid ObjectId,
    int RevisionNo,
    ClinicalRevisionStatus Status,
    string ContentHash,
    string ProvenanceManifestHash,
    string RevisionToken,
    IReadOnlyList<ClinicalProvenanceEntry> Provenance);

public sealed record ClinicalProvenanceEntry(
    Guid ProvenanceId,
    ClinicalProvenanceEntryType EntryType,
    string? ExternalReference,
    Guid? ReferencedRevisionId,
    string? ArtifactSha256,
    string? Detail);
