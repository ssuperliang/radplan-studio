namespace RadPlan.Persistence.Clinical;

/// <summary>
/// One recorded dependency of a revision on an approved upstream revision (T2.1.4, ADR-007).
/// Dependencies form the invalidation graph: when a new upstream revision is approved, dependents
/// pinned to older revisions become stale and staleness propagates transitively. Stale flags live
/// here — never on the immutable revision rows.
/// </summary>
public sealed class ClinicalDependencyRecord
{
    public Guid DependencyId { get; set; }

    /// <summary>Revision whose result depends on the upstream input (the dose, evaluation, export…).</summary>
    public Guid DependentRevisionId { get; set; }

    /// <summary>Upstream object the dependency is filed against.</summary>
    public Guid UpstreamObjectId { get; set; }

    /// <summary>Exact upstream revision the dependent was computed against (pinned at recording time).</summary>
    public Guid UpstreamRevisionId { get; set; }

    public ClinicalDependencyKind Kind { get; set; }

    /// <summary>Upstream content hash captured at recording time; currency is checked against it.</summary>
    public string ExpectedContentHash { get; set; } = string.Empty;

    public ClinicalDependencyStatus Status { get; set; } = ClinicalDependencyStatus.Current;

    public ClinicalDependencyStaleReason? StaleReason { get; set; }

    public DateTimeOffset? InvalidatedAt { get; set; }

    /// <summary>Revision whose approval caused the invalidation (provenance of the stale flag).</summary>
    public Guid? InvalidatedByRevisionId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Typed dependency kinds tracked for invalidation (T2.1.4 scope).</summary>
public enum ClinicalDependencyKind
{
    Image,
    Registration,
    Contour,
    Prescription,
    Machine,
    Beam,
    Dose,
}

public enum ClinicalDependencyStatus
{
    /// <summary>The pinned upstream revision is still the current approved revision and the hash matches.</summary>
    Current,

    /// <summary>The result is stale and must be recomputed or explicitly re-validated before clinical use.</summary>
    Stale,
}

public enum ClinicalDependencyStaleReason
{
    /// <summary>A newer revision of the upstream object was approved.</summary>
    UpstreamSuperseded,

    /// <summary>An upstream input itself went stale (transitive invalidation).</summary>
    UpstreamStale,

    /// <summary>The upstream revision content hash no longer matches the expected hash captured at recording time.</summary>
    ContentHashMismatch,
}
