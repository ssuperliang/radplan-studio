using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace RadPlan.Persistence.Clinical;

/// <summary>
/// Dependency tracking and stale-result invalidation service (T2.1.4, ADR-007). Results record
/// typed dependencies pinned to exact approved upstream revisions with the expected content
/// hash; approving a new revision of an upstream object marks dependents stale and propagates
/// transitively. <see cref="ReconcileStaleStateAsync"/> is an idempotent full sweep that repairs
/// partially propagated state after an interruption. The decision logic lives in the pure
/// <see cref="DependencyInvalidationRules"/> engine; this service applies the plan to the
/// database in one transaction.
/// </summary>
public sealed class DependencyInvalidationService
{
    private readonly IDbContextFactory<RadPlanDbContext> _contextFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DependencyInvalidationService> _logger;

    public DependencyInvalidationService(
        IDbContextFactory<RadPlanDbContext> contextFactory,
        TimeProvider timeProvider,
        ILogger<DependencyInvalidationService> logger)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Records a dependency of a revision on an approved upstream revision, capturing the upstream
    /// content hash for currency checks. The dependent revision must not yet be approved
    /// (approved revisions are frozen); dependencies must be recorded before approval.
    /// </summary>
    public async Task<DependencyRecordingResult> RecordDependencyAsync(
        ClinicalActor actor,
        Guid dependentRevisionId,
        Guid upstreamRevisionId,
        ClinicalDependencyKind kind,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var now = _timeProvider.GetUtcNow();

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var dependent = await context.ClinicalRevisions
            .FindAsync(new object[] { dependentRevisionId }, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Dependent revision {dependentRevisionId} does not exist.");
        if (dependent.Status == ClinicalRevisionStatus.Approved)
        {
            throw new InvalidOperationException(
                $"Dependent revision {dependentRevisionId} is approved and immutable; dependencies must be recorded before approval.");
        }

        var upstream = await context.ClinicalRevisions
            .FindAsync(new object[] { upstreamRevisionId }, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Upstream revision {upstreamRevisionId} does not exist.");
        if (upstream.Status != ClinicalRevisionStatus.Approved)
        {
            throw new InvalidOperationException(
                $"Upstream revision {upstreamRevisionId} is not approved; results may only depend on approved clinical revisions.");
        }

        var upstreamObject = await context.ClinicalObjects
            .FindAsync(new object[] { upstream.ObjectId }, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"Upstream object {upstream.ObjectId} does not exist; the graph registry is inconsistent.");

        var existing = await context.ClinicalDependencies
            .SingleOrDefaultAsync(
                row => row.DependentRevisionId == dependentRevisionId
                    && row.Kind == kind
                    && row.UpstreamObjectId == upstream.ObjectId,
                cancellationToken)
            .ConfigureAwait(false);

        if (existing is null)
        {
            var dependency = new ClinicalDependencyRecord
            {
                DependencyId = Guid.NewGuid(),
                DependentRevisionId = dependentRevisionId,
                UpstreamObjectId = upstream.ObjectId,
                UpstreamRevisionId = upstreamRevisionId,
                Kind = kind,
                ExpectedContentHash = upstream.ContentHash,
                Status = ClinicalDependencyStatus.Current,
                CreatedAt = now,
                UpdatedAt = now,
            };
            context.ClinicalDependencies.Add(dependency);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            _logger.LogInformation(
                "Recorded {Kind} dependency {DependencyId} of revision {DependentRevisionId} on approved revision {UpstreamRevisionId} by {Actor}",
                kind, dependency.DependencyId, dependentRevisionId, upstreamRevisionId, actor.Identity);
            return new DependencyRecordingResult(DependencyRecordingOutcome.Recorded, dependency.DependencyId, []);
        }

        if (existing.UpstreamRevisionId == upstreamRevisionId)
        {
            return new DependencyRecordingResult(
                DependencyRecordingOutcome.AlreadyRecorded,
                existing.DependencyId,
                [new ClinicalDiagnostic("clinical_dependency.already_recorded", $"The {kind} dependency of revision {dependentRevisionId} on {upstreamRevisionId} is already recorded.")]);
        }

        existing.UpstreamRevisionId = upstreamRevisionId;
        existing.ExpectedContentHash = upstream.ContentHash;
        existing.Status = ClinicalDependencyStatus.Current;
        existing.StaleReason = null;
        existing.InvalidatedAt = null;
        existing.InvalidatedByRevisionId = null;
        existing.UpdatedAt = now;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Re-pinned {Kind} dependency {DependencyId} of revision {DependentRevisionId} to approved revision {UpstreamRevisionId} by {Actor}",
            kind, existing.DependencyId, dependentRevisionId, upstreamRevisionId, actor.Identity);
        return new DependencyRecordingResult(DependencyRecordingOutcome.Repinned, existing.DependencyId, []);
    }

    /// <summary>
    /// Invalidation entry point for a newly approved revision: marks all dependencies pinned to
    /// older revisions of the same upstream object stale (reason <c>upstream_superseded</c>) and
    /// propagates transitively. Idempotent; safe to re-run.
    /// </summary>
    public Task<InvalidationApplicationResult> InvalidateOnApprovalAsync(
        ClinicalActor actor,
        Guid newlyApprovedRevisionId,
        CancellationToken cancellationToken = default) =>
        InvalidateOnApprovalAsync(actor, newlyApprovedRevisionId, context: null, cancellationToken);

    /// <summary>
    /// Invalidation on the caller's already-open <paramref name="context"/> (review fix F2): no
    /// commit, no transaction of its own — the caller owns the transaction so approval,
    /// invalidation and the audit event commit atomically (entry-review D5). Pass <c>null</c>
    /// (or use the parameterless overload) to let the service run standalone.
    /// </summary>
    public async Task<InvalidationApplicationResult> InvalidateOnApprovalAsync(
        ClinicalActor actor,
        Guid newlyApprovedRevisionId,
        RadPlanDbContext? context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        if (context is not null)
        {
            return await InvalidateOnContextAsync(actor, newlyApprovedRevisionId, context, cancellationToken).ConfigureAwait(false);
        }

        await using var owned = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await InvalidateOnContextAsync(actor, newlyApprovedRevisionId, owned, cancellationToken).ConfigureAwait(false);
    }

    private async Task<InvalidationApplicationResult> InvalidateOnContextAsync(
        ClinicalActor actor,
        Guid newlyApprovedRevisionId,
        RadPlanDbContext context,
        CancellationToken cancellationToken)
    {
        var approvedRevision = await context.ClinicalRevisions
            .AsNoTracking()
            .SingleOrDefaultAsync(row => row.RevisionId == newlyApprovedRevisionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ClinicalNotFoundException($"Revision {newlyApprovedRevisionId} does not exist.");
        if (approvedRevision.Status != ClinicalRevisionStatus.Approved)
        {
            throw new ClinicalConflictException(
                RadPlan.Contracts.Errors.RadPlanErrorCodes.Conflict,
                $"Revision {newlyApprovedRevisionId} is not approved (status {approvedRevision.Status}); invalidation follows approval.");
        }

        var plan = DependencyInvalidationRules.BuildPlan(await BuildSnapshotAsync(context, cancellationToken).ConfigureAwait(false));
        var result = await ApplyPlanAsync(context, plan, newlyApprovedRevisionId, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Invalidation for approved revision {RevisionId} by {Actor}: {Stale} newly stale, {Restored} restored, {Waves} waves",
            newlyApprovedRevisionId, actor.Identity, result.NewlyStaleCount, result.RestoredCurrentCount, result.Waves);
        return result with
        {
            Diagnostics = [new ClinicalDiagnostic(
                "clinical_dependency.invalidation_complete",
                $"Approval of revision {newlyApprovedRevisionId} invalidated {result.NewlyStaleCount} downstream result(s) in {result.Waves} propagation wave(s); {result.RestoredCurrentCount} row(s) restored to current.")],
        };
    }

    /// <summary>
    /// Recovery sweep: recomputes the correct status of every dependency edge from the current
    /// approved revisions and content hashes and applies the difference. Idempotent; repairs
    /// partially propagated state after an interrupted run.
    /// </summary>
    public async Task<InvalidationApplicationResult> ReconcileStaleStateAsync(
        ClinicalActor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var plan = DependencyInvalidationRules.BuildPlan(await BuildSnapshotAsync(context, cancellationToken).ConfigureAwait(false));
        var result = await ApplyPlanAsync(context, plan, null, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Stale-state reconciliation by {Actor}: {Stale} newly stale, {Restored} restored, {Waves} waves",
            actor.Identity, result.NewlyStaleCount, result.RestoredCurrentCount, result.Waves);
        return result with
        {
            Diagnostics = [new ClinicalDiagnostic(
                "clinical_dependency.reconcile_complete",
                $"Reconciliation evaluated every dependency edge: {result.NewlyStaleCount} newly stale, {result.RestoredCurrentCount} restored, {result.Waves} propagation wave(s).")],
        };
    }

    /// <summary>Lists all dependency edges of one revision (its recorded upstream inputs and their currency).</summary>
    public async Task<IReadOnlyList<(ClinicalDependencyRecord Dependency, bool Current)>> ListDependenciesAsync(
        Guid revisionId,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var dependencies = await context.ClinicalDependencies
            .AsNoTracking()
            .Where(row => row.DependentRevisionId == revisionId)
            .OrderBy(row => row.Kind)
            .ThenBy(row => row.UpstreamObjectId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return dependencies.Select(row => (row, row.Status == ClinicalDependencyStatus.Current)).ToList();
    }

    private static async Task<DependencyInvalidationRules.GraphSnapshot> BuildSnapshotAsync(
        RadPlanDbContext context,
        CancellationToken cancellationToken)
    {
        var edges = await context.ClinicalDependencies
            .AsNoTracking()
            .Select(row => new DependencyInvalidationRules.DependencyEdgeState(
                row.DependencyId,
                row.DependentRevisionId,
                row.UpstreamObjectId,
                row.UpstreamRevisionId,
                row.Kind,
                row.ExpectedContentHash,
                row.Status))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var approvedRevisions = await context.ClinicalRevisions
            .AsNoTracking()
            .Where(row => row.Status == ClinicalRevisionStatus.Approved)
            .Select(row => new { row.RevisionId, row.ObjectId, row.RevisionNo, row.ContentHash })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Current approved revision per object: the approved revision with the highest number.
        var currentApprovedByObject = approvedRevisions
            .GroupBy(row => row.ObjectId)
            .ToDictionary(group => group.Key, group => group.MaxBy(row => row.RevisionNo)!.RevisionId);

        return new DependencyInvalidationRules.GraphSnapshot(
            edges,
            currentApprovedByObject,
            approvedRevisions.Select(row => row.RevisionId).ToHashSet(),
            approvedRevisions.ToDictionary(row => row.RevisionId, row => row.ContentHash));
    }

    private async Task<InvalidationApplicationResult> ApplyPlanAsync(
        RadPlanDbContext context,
        DependencyInvalidationRules.InvalidationPlan plan,
        Guid? triggerRevisionId,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var decisionsByDependency = plan.Decisions.ToDictionary(decision => decision.DependencyId);
        var plannedDependencyIds = decisionsByDependency.Keys.ToHashSet();

        var edges = await context.ClinicalDependencies
            .Where(row => plannedDependencyIds.Contains(row.DependencyId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var newlyStale = 0;
        var restored = 0;
        foreach (var edge in edges)
        {
            var decision = decisionsByDependency[edge.DependencyId];
            if (decision.TargetStatus == ClinicalDependencyStatus.Stale && edge.Status != ClinicalDependencyStatus.Stale)
            {
                edge.Status = ClinicalDependencyStatus.Stale;
                edge.StaleReason = decision.Reason;
                edge.InvalidatedAt = now;
                edge.InvalidatedByRevisionId = triggerRevisionId;
                edge.UpdatedAt = now;
                newlyStale++;
            }
            else if (decision.TargetStatus == ClinicalDependencyStatus.Current
                && (edge.Status != ClinicalDependencyStatus.Current || edge.StaleReason is not null))
            {
                edge.Status = ClinicalDependencyStatus.Current;
                edge.StaleReason = null;
                edge.InvalidatedAt = null;
                edge.InvalidatedByRevisionId = null;
                edge.UpdatedAt = now;
                restored++;
            }
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new InvalidationApplicationResult(triggerRevisionId, newlyStale, restored, plan.Waves, []);
    }
}
