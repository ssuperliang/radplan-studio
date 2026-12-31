namespace RadPlan.Persistence.Clinical;

/// <summary>
/// Pure invalidation engine for the clinical dependency graph (T2.1.4, ADR-007).
/// Specification-based oracle: given a graph snapshot it computes the complete, converging
/// invalidation plan (per-edge target status and reason plus the number of propagation waves).
/// <see cref="DependencyInvalidationService"/> applies the plan to the database, and
/// <see cref="DependencyInvalidationService.ReconcileStaleStateAsync"/> reuses the same plan as an
/// idempotent recovery sweep after an interrupted propagation. Unit tests exercise this class
/// without a database.
/// </summary>
public static class DependencyInvalidationRules
{
    /// <summary>Immutable snapshot of the dependency graph plus revision/object state.</summary>
    /// <param name="Edges">All recorded dependency edges.</param>
    /// <param name="CurrentApprovedRevisionByObject"> objectId → revision id of the current approved revision (max revision number).</param>
    /// <param name="ApprovedRevisionIds">Set of revision ids with approved status.</param>
    /// <param name="ContentHashByRevision">revision id → content hash.</param>
    public sealed record GraphSnapshot(
        IReadOnlyList<DependencyEdgeState> Edges,
        IReadOnlyDictionary<Guid, Guid> CurrentApprovedRevisionByObject,
        IReadOnlySet<Guid> ApprovedRevisionIds,
        IReadOnlyDictionary<Guid, string> ContentHashByRevision);

    public sealed record DependencyEdgeState(
        Guid DependencyId,
        Guid DependentRevisionId,
        Guid UpstreamObjectId,
        Guid UpstreamRevisionId,
        ClinicalDependencyKind Kind,
        string ExpectedContentHash,
        ClinicalDependencyStatus Status);

    /// <summary>One planned row update: the edge and the status/reason it must end with.</summary>
    public sealed record InvalidationDecision(
        Guid DependencyId,
        ClinicalDependencyStatus TargetStatus,
        ClinicalDependencyStaleReason? Reason);

    /// <summary>Complete plan for one propagation/reconciliation run.</summary>
    /// <param name="Decisions">Target status per edge; edges keep their current state when unchanged.</param>
    /// <param name="Waves">
    /// Number of *transitive* propagation rounds executed (review fix F8, fixed semantics): the
    /// direct currency evaluation is round 0 and is not counted, so a directly superseded edge
    /// with no transitive downstream reports <c>0</c>; each additional frontier round that stales
    /// further dependents counts as one wave.
    /// </param>
    public sealed record InvalidationPlan(
        IReadOnlyList<InvalidationDecision> Decisions,
        int Waves);

    /// <summary>
    /// Computes the invalidation plan: every edge is evaluated against the current approved
    /// revision and content hash of its upstream object, then staleness propagates transitively
    /// (an edge whose pinned upstream revision is stale becomes stale itself). The plan also
    /// restores edges wrongly marked stale (interrupted/partial propagation), making application
    /// idempotent and self-healing. Cycles are cut by the visited set.
    /// </summary>
    public static InvalidationPlan BuildPlan(GraphSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var decisions = new Dictionary<Guid, InvalidationDecision>();
        var staleRevisions = new HashSet<Guid>();
        var staleByEdge = new Dictionary<Guid, (ClinicalDependencyStaleReason Reason, Guid? CausedByRevisionId)>();

        // Pass 1: direct currency evaluation per edge.
        foreach (var edge in snapshot.Edges)
        {
            var decision = EvaluateDirectly(edge, snapshot);
            decisions[edge.DependencyId] = decision;
            if (decision.TargetStatus == ClinicalDependencyStatus.Stale)
            {
                staleRevisions.Add(edge.DependentRevisionId);
                staleByEdge[edge.DependencyId] = (decision.Reason!.Value, null);
            }
        }

        // Pass 2..n: transitive propagation in waves until fixpoint.
        var edgesByUpstreamRevision = snapshot.Edges
            .Where(edge => decisions[edge.DependencyId].TargetStatus != ClinicalDependencyStatus.Stale)
            .GroupBy(edge => edge.UpstreamRevisionId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var waves = 0;
        var frontier = new HashSet<Guid>(staleRevisions);
        while (frontier.Count > 0)
        {
            var nextFrontier = new HashSet<Guid>();
            foreach (var staleRevision in frontier)
            {
                if (!edgesByUpstreamRevision.TryGetValue(staleRevision, out var dependents))
                {
                    continue;
                }

                foreach (var edge in dependents)
                {
                    if (staleByEdge.ContainsKey(edge.DependencyId))
                    {
                        continue;
                    }

                    decisions[edge.DependencyId] = new InvalidationDecision(
                        edge.DependencyId, ClinicalDependencyStatus.Stale, ClinicalDependencyStaleReason.UpstreamStale);
                    staleByEdge[edge.DependencyId] = (ClinicalDependencyStaleReason.UpstreamStale, staleRevision);
                    staleRevisions.Add(edge.DependentRevisionId);
                    nextFrontier.Add(edge.DependentRevisionId);
                }
            }

            frontier = nextFrontier;
            if (frontier.Count > 0)
            {
                waves++;
            }
        }

        return new InvalidationPlan([.. decisions.Values], waves);
    }

    /// <summary>Direct currency evaluation: superseded upstream, hash drift, or current.</summary>
    private static InvalidationDecision EvaluateDirectly(DependencyEdgeState edge, GraphSnapshot snapshot)
    {
        var isCurrentApproved = snapshot.CurrentApprovedRevisionByObject.TryGetValue(edge.UpstreamObjectId, out var currentApproved)
            && currentApproved == edge.UpstreamRevisionId;
        if (!isCurrentApproved)
        {
            return new InvalidationDecision(edge.DependencyId, ClinicalDependencyStatus.Stale, ClinicalDependencyStaleReason.UpstreamSuperseded);
        }

        if (!snapshot.ApprovedRevisionIds.Contains(edge.UpstreamRevisionId))
        {
            // Defensive: a pinned revision that is neither approved nor current must not count as
            // a usable input; treated as superseded so the dependent is never considered current.
            return new InvalidationDecision(edge.DependencyId, ClinicalDependencyStatus.Stale, ClinicalDependencyStaleReason.UpstreamSuperseded);
        }

        if (!snapshot.ContentHashByRevision.TryGetValue(edge.UpstreamRevisionId, out var actualHash)
            || !string.Equals(actualHash, edge.ExpectedContentHash, StringComparison.Ordinal))
        {
            return new InvalidationDecision(edge.DependencyId, ClinicalDependencyStatus.Stale, ClinicalDependencyStaleReason.ContentHashMismatch);
        }

        return new InvalidationDecision(edge.DependencyId, ClinicalDependencyStatus.Current, null);
    }
}
