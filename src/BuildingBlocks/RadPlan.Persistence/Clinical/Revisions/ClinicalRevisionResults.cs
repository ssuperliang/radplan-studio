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

/// <summary>Outcome of an optimistic-concurrency draft content update (F2.1 T2.1.5).</summary>
public enum DraftContentUpdateOutcome
{
    /// <summary>The draft content was replaced; the revision token changed.</summary>
    Updated,

    /// <summary>No revision with the given id exists.</summary>
    NotFound,

    /// <summary>The revision is not a draft (in_review/approved); its content cannot be updated.</summary>
    NotEditable,

    /// <summary>
    /// The supplied expected revision token did not match the stored one (or lost a concurrent
    /// race); the caller must re-read the current token and re-apply its change. Never silently
    /// overwrites (F2.1 acceptance: two editors cannot silently overwrite the same revision).
    /// </summary>
    RevisionConflict,
}

/// <summary>
/// Result of a conditional draft content update. On <see cref="DraftContentUpdateOutcome.RevisionConflict"/>
/// the <see cref="RevisionToken"/> carries the *current* stored token so the API can return 409
/// with the up-to-date state the caller must rebase on.
/// </summary>
public sealed record DraftContentUpdateResult(
    DraftContentUpdateOutcome Outcome,
    Guid RevisionId,
    string? RevisionToken,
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
