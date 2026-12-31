using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// Specification-based oracle for dependency invalidation (T2.1.4, ADR-007). Pure rule-engine
/// tests that always run without a database: currency evaluation, transitive propagation, cycles,
/// idempotency and interrupted-propagation recovery.
/// </summary>
public sealed class DependencyInvalidationRulesTests
{
    private const string HashA1 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string HashA2 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private static readonly Guid ImageObject = Guid.NewGuid();
    private static readonly Guid RtssObject = Guid.NewGuid();
    private static readonly Guid PlanObject = Guid.NewGuid();
    private static readonly Guid DoseObject = Guid.NewGuid();

    [Fact]
    public void Approving_a_new_upstream_revision_marks_pinned_dependents_stale()
    {
        var imageRev1 = Guid.NewGuid();
        var imageRev2 = Guid.NewGuid();
        var rtssRev1 = Guid.NewGuid();
        var snapshot = Snapshot(
            CurrentApproved: [(ImageObject, imageRev2), (RtssObject, rtssRev1)],
            Approved: [imageRev1, imageRev2, rtssRev1],
            Hashes: [(imageRev1, HashA1), (imageRev2, HashA2), (rtssRev1, HashA1)],
            Edges: [Edge(Guid.NewGuid(), rtssRev1, ImageObject, imageRev1, ClinicalDependencyKind.Contour, HashA1)]);

        var plan = DependencyInvalidationRules.BuildPlan(snapshot);

        var decision = Assert.Single(plan.Decisions);
        Assert.Equal(ClinicalDependencyStatus.Stale, decision.TargetStatus);
        Assert.Equal(ClinicalDependencyStaleReason.UpstreamSuperseded, decision.Reason);
        Assert.Equal(0, plan.Waves);
    }

    [Fact]
    public void Staleness_propagates_transitively_in_waves()
    {
        // rtssRev1 (approved, current) depends on imageRev1; doseRev1 depends on rtssRev1;
        // planRev1 depends on doseRev1. Approving imageRev2 must stale the whole chain.
        var imageRev1 = Guid.NewGuid();
        var imageRev2 = Guid.NewGuid();
        var rtssRev1 = Guid.NewGuid();
        var doseRev1 = Guid.NewGuid();
        var planRev1 = Guid.NewGuid();
        var snapshot = Snapshot(
            CurrentApproved: [(ImageObject, imageRev2), (RtssObject, rtssRev1), (PlanObject, planRev1), (DoseObject, doseRev1)],
            Approved: [imageRev1, imageRev2, rtssRev1, doseRev1, planRev1],
            Hashes: [(imageRev1, HashA1), (imageRev2, HashA2), (rtssRev1, HashA1), (doseRev1, HashA1), (planRev1, HashA1)],
            Edges:
            [
                Edge(Guid.NewGuid(), rtssRev1, ImageObject, imageRev1, ClinicalDependencyKind.Contour, HashA1),
                Edge(Guid.NewGuid(), doseRev1, RtssObject, rtssRev1, ClinicalDependencyKind.Dose, HashA1),
                Edge(Guid.NewGuid(), planRev1, DoseObject, doseRev1, ClinicalDependencyKind.Dose, HashA1),
            ]);

        var plan = DependencyInvalidationRules.BuildPlan(snapshot);

        Assert.Equal(2, plan.Waves);
        Assert.All(plan.Decisions, decision => Assert.Equal(ClinicalDependencyStatus.Stale, decision.TargetStatus));
        Assert.Contains(plan.Decisions, decision => decision.Reason == ClinicalDependencyStaleReason.UpstreamSuperseded);
        Assert.Equal(2, plan.Decisions.Count(decision => decision.Reason == ClinicalDependencyStaleReason.UpstreamStale));
    }

    [Fact]
    public void Content_hash_drift_stales_even_when_the_pinned_revision_is_current()
    {
        var imageRev1 = Guid.NewGuid();
        var rtssRev1 = Guid.NewGuid();
        var snapshot = Snapshot(
            CurrentApproved: [(ImageObject, imageRev1), (RtssObject, rtssRev1)],
            Approved: [imageRev1, rtssRev1],
            Hashes: [(imageRev1, HashA2), (rtssRev1, HashA1)],
            Edges: [Edge(Guid.NewGuid(), rtssRev1, ImageObject, imageRev1, ClinicalDependencyKind.Image, HashA1)]);

        var plan = DependencyInvalidationRules.BuildPlan(snapshot);

        var decision = Assert.Single(plan.Decisions);
        Assert.Equal(ClinicalDependencyStatus.Stale, decision.TargetStatus);
        Assert.Equal(ClinicalDependencyStaleReason.ContentHashMismatch, decision.Reason);
    }

    [Fact]
    public void Current_edges_stay_current_without_propagation()
    {
        var imageRev1 = Guid.NewGuid();
        var rtssRev1 = Guid.NewGuid();
        var snapshot = Snapshot(
            CurrentApproved: [(ImageObject, imageRev1), (RtssObject, rtssRev1)],
            Approved: [imageRev1, rtssRev1],
            Hashes: [(imageRev1, HashA1), (rtssRev1, HashA1)],
            Edges: [Edge(Guid.NewGuid(), rtssRev1, ImageObject, imageRev1, ClinicalDependencyKind.Contour, HashA1)]);

        var plan = DependencyInvalidationRules.BuildPlan(snapshot);

        var decision = Assert.Single(plan.Decisions);
        Assert.Equal(ClinicalDependencyStatus.Current, decision.TargetStatus);
        Assert.Null(decision.Reason);
        Assert.Equal(0, plan.Waves);
    }

    [Fact]
    public void The_plan_is_idempotent_and_self_healing()
    {
        var imageRev1 = Guid.NewGuid();
        var imageRev2 = Guid.NewGuid();
        var rtssRev1 = Guid.NewGuid();
        var edge = Edge(Guid.NewGuid(), rtssRev1, ImageObject, imageRev1, ClinicalDependencyKind.Contour, HashA1);
        var snapshot = Snapshot(
            CurrentApproved: [(ImageObject, imageRev2), (RtssObject, rtssRev1)],
            Approved: [imageRev1, imageRev2, rtssRev1],
            Hashes: [(imageRev1, HashA1), (imageRev2, HashA2), (rtssRev1, HashA1)],
            Edges: [edge]);

        var first = DependencyInvalidationRules.BuildPlan(snapshot);
        var second = DependencyInvalidationRules.BuildPlan(snapshot);

        Assert.Equal(first.Decisions, second.Decisions);
        Assert.Equal(first.Waves, second.Waves);
    }

    [Fact]
    public void Partially_propagated_state_converges_on_the_next_sweep()
    {
        // Simulate an interrupted run: the middle edge (dose → RTSS) was already marked stale in
        // the database, but the downstream edge (plan → dose) was not reached. The plan must
        // still stale the downstream edge (chain completion) and keep everything else consistent.
        var imageRev1 = Guid.NewGuid();
        var imageRev2 = Guid.NewGuid();
        var rtssRev1 = Guid.NewGuid();
        var doseRev1 = Guid.NewGuid();
        var planRev1 = Guid.NewGuid();
        var midEdge = Edge(Guid.NewGuid(), doseRev1, RtssObject, rtssRev1, ClinicalDependencyKind.Dose, HashA1);
        var snapshot = Snapshot(
            CurrentApproved: [(ImageObject, imageRev2), (RtssObject, rtssRev1), (DoseObject, doseRev1), (PlanObject, planRev1)],
            Approved: [imageRev1, imageRev2, rtssRev1, doseRev1, planRev1],
            Hashes: [(imageRev1, HashA1), (imageRev2, HashA2), (rtssRev1, HashA1), (doseRev1, HashA1), (planRev1, HashA1)],
            Edges:
            [
                Edge(Guid.NewGuid(), rtssRev1, ImageObject, imageRev1, ClinicalDependencyKind.Contour, HashA1),
                midEdge,
                Edge(Guid.NewGuid(), planRev1, DoseObject, doseRev1, ClinicalDependencyKind.Dose, HashA1),
            ]);
        snapshot = snapshot with
        {
            Edges = snapshot.Edges
                .Select(edge => edge.DependencyId == midEdge.DependencyId
                    ? edge with { Status = ClinicalDependencyStatus.Stale }
                    : edge)
                .ToList(),
        };

        var plan = DependencyInvalidationRules.BuildPlan(snapshot);

        Assert.All(plan.Decisions, decision => Assert.Equal(ClinicalDependencyStatus.Stale, decision.TargetStatus));
    }

    [Fact]
    public void Cycles_do_not_loop_forever()
    {
        // Defensive: mutual dependency edges between revisions are cut by the visited set.
        var imageRev1 = Guid.NewGuid();
        var imageRev2 = Guid.NewGuid();
        var rtssRev1 = Guid.NewGuid();
        var snapshot = Snapshot(
            CurrentApproved: [(ImageObject, imageRev2), (RtssObject, rtssRev1)],
            Approved: [imageRev1, imageRev2, rtssRev1],
            Hashes: [(imageRev1, HashA1), (imageRev2, HashA2), (rtssRev1, HashA1)],
            Edges:
            [
                Edge(Guid.NewGuid(), rtssRev1, ImageObject, imageRev1, ClinicalDependencyKind.Contour, HashA1),
                Edge(Guid.NewGuid(), imageRev1, RtssObject, rtssRev1, ClinicalDependencyKind.Image, HashA1),
            ]);

        var plan = DependencyInvalidationRules.BuildPlan(snapshot);

        Assert.All(plan.Decisions, decision => Assert.Equal(ClinicalDependencyStatus.Stale, decision.TargetStatus));
    }

    private static DependencyInvalidationRules.DependencyEdgeState Edge(
        Guid dependencyId,
        Guid dependentRevisionId,
        Guid upstreamObjectId,
        Guid upstreamRevisionId,
        ClinicalDependencyKind kind,
        string expectedHash) => new(dependencyId, dependentRevisionId, upstreamObjectId, upstreamRevisionId, kind, expectedHash, ClinicalDependencyStatus.Current);

    private static DependencyInvalidationRules.GraphSnapshot Snapshot(
        IReadOnlyList<(Guid Object, Guid Revision)> CurrentApproved,
        IReadOnlyList<Guid> Approved,
        IReadOnlyList<(Guid Revision, string Hash)> Hashes,
        IReadOnlyList<DependencyInvalidationRules.DependencyEdgeState> Edges) => new(
        Edges,
        CurrentApproved.ToDictionary(pair => pair.Object, pair => pair.Revision),
        Approved.ToHashSet(),
        Hashes.ToDictionary(pair => pair.Revision, pair => pair.Hash));
}
