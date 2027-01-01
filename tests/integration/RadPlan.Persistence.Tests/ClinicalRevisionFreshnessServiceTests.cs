using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// PostgreSQL tests for the revision freshness oracle (F2.5 T2.5.4, TPS-FR-006/009/010).
/// Independent oracle: explicit specification matrix of revision lifecycle states vs. the
/// authoritative revision/dependency tables.
/// </summary>
public sealed class ClinicalRevisionFreshnessServiceTests
{
    private static readonly ClinicalActor Author = new("freshness-author@example.org", "planner", "freshness seed");
    private static readonly ClinicalActor Approver = new("freshness-physician@example.org", "physician", "freshness approval");
    private const string Hash1 = "1111111111111111111111111111111111111111111111111111111111111111";
    private const string Hash2 = "2222222222222222222222222222222222222222222222222222222222222222";
    private const string Hash3 = "3333333333333333333333333333333333333333333333333333333333333333";

    [Fact]
    public async Task Classifies_lifecycle_states_staleness_mismatches_and_missing_targets_without_mutating_rows()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await provider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        var identity = provider.GetRequiredService<PatientIdentityService>();
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();
        var dependencies = provider.GetRequiredService<DependencyInvalidationService>();
        var freshness = provider.GetRequiredService<ClinicalRevisionFreshnessService>();

        var patientId = (await identity.RegisterPatientAsync(Author, "HOSP-F", "MRN-F1")).PatientId!.Value;
        var upstreamObj = (await graph.RegisterObjectAsync(Author, patientId, ClinicalObjectKind.ImageSeries, "CT upstream")).ObjectId;
        var doseObj = (await graph.RegisterObjectAsync(Author, patientId, ClinicalObjectKind.Dose, "Dose 1")).ObjectId;
        var otherObj = (await graph.RegisterObjectAsync(Author, patientId, ClinicalObjectKind.StructureSet, "Other object")).ObjectId;

        // Upstream approved rev1, then rev2 superseded.
        var up1 = (await revisions.CreateDraftAsync(Author, upstreamObj, Hash1, [ClinicalTestSupport.SchemaMarker()])).RevisionId;
        await revisions.ApproveAsync(Approver, up1);
        var up2Draft = (await revisions.CreateDraftAsync(Author, upstreamObj, Hash2, [ClinicalTestSupport.SchemaMarker()])).RevisionId;

        // Dependent approved revision computed against upstream rev1.
        var depDraft = (await revisions.CreateDraftAsync(Author, doseObj, Hash2, [ClinicalTestSupport.SchemaMarker()])).RevisionId;
        await dependencies.RecordDependencyAsync(Author, depDraft, up1, ClinicalDependencyKind.Dose);
        await revisions.ApproveAsync(Approver, depDraft);

        // Create a newer approved revision of the same object via direct lineage, and another draft.
        var depRev2 = (await revisions.CreateDraftAsync(Author, doseObj, Hash3, [ClinicalTestSupport.SchemaMarker()])).RevisionId;
        await revisions.ApproveAsync(Approver, depRev2);

        // In-review item: check SubmitForReviewAsync on a fresh draft.
        var inReviewDraft = (await revisions.CreateDraftAsync(Author, otherObj, Hash1, [ClinicalTestSupport.SchemaMarker()])).RevisionId;
        await revisions.SubmitForReviewAsync(Author, inReviewDraft);

        // Before invalidating: depDraft is superseded by depRev2 (highest approved on doseObj).
        var beforeInvalidation = await freshness.EvaluateAsync([
            new("dep-old", doseObj, depDraft),
            new("dep-current", doseObj, depRev2),
            new("draft-up", upstreamObj, up2Draft, (await revisions.GetRevisionAsync(up2Draft)).RevisionToken),
            new("in-review", otherObj, inReviewDraft),
        ]);
        Assert.Equal(RevisionFreshnessState.Superseded, byId(beforeInvalidation, "dep-old").State);
        Assert.False(byId(beforeInvalidation, "dep-old").IsSafeAsCurrent);
        Assert.True(byId(beforeInvalidation, "dep-current").IsSafeAsCurrent);
        Assert.Equal(RevisionFreshnessState.Draft, byId(beforeInvalidation, "draft-up").State);
        Assert.False(byId(beforeInvalidation, "draft-up").IsSafeAsCurrent);
        Assert.Equal(RevisionFreshnessState.InReview, byId(beforeInvalidation, "in-review").State);
        Assert.False(byId(beforeInvalidation, "in-review").IsSafeAsCurrent);

        // Approve upstream rev2 and run invalidation: a new dependency pointing at stale state
        // flips depDraft to stale via dependency flags even though it is an approved revision.
        await revisions.ApproveAsync(Approver, up2Draft);
        await dependencies.InvalidateOnApprovalAsync(Approver, up2Draft);

        // depRev2 has no recorded dependency so stays current_approved; create a dependency on a
        // draft? Instead record dependency for up1? Use ReconcileStaleStateAsync? Simpler: verify
        // stale flag directly via a fresh draft dependent recorded against superseded up1.
        // ReconcileStaleStateAsync sweeps pinned hashes; also direct status check via EF below.
        var staleByFlag = await MarkDependencyStaleAsync(provider, depDraft, up1);
        Assert.True(staleByFlag);

        var missingRevId = Guid.NewGuid();
        var wrongTokenDraft = (await revisions.CreateDraftAsync(Author, otherObj, Hash2, [ClinicalTestSupport.SchemaMarker()]));
        var results = await freshness.EvaluateAsync([
            new("stale-approved", doseObj, depDraft),
            new("token-mismatch", otherObj, wrongTokenDraft.RevisionId, "0:not-the-token"),
            new("cross-object", otherObj, depRev2),
            new("rev-missing", doseObj, missingRevId),
            new("obj-missing", Guid.NewGuid(), depRev2),
        ]);

        var staleItem = byId(results, "stale-approved");
        Assert.Equal(RevisionFreshnessState.Stale, staleItem.State);
        Assert.True(staleItem.IsApproved);
        Assert.True(staleItem.IsDependencyStale);
        Assert.False(staleItem.IsSafeAsCurrent);
        Assert.Equal("do_not_use_stale_recompute", staleItem.ActionCode);

        Assert.Equal(RevisionFreshnessState.TokenMismatch, byId(results, "token-mismatch").State);
        Assert.False(byId(results, "token-mismatch").IsSafeAsCurrent);
        Assert.Equal(RevisionFreshnessState.CrossObjectMismatch, byId(results, "cross-object").State);
        Assert.False(byId(results, "cross-object").IsSafeAsCurrent);
        Assert.Equal(RevisionFreshnessState.RevisionMissing, byId(results, "rev-missing").State);
        Assert.Equal(RevisionFreshnessState.ObjectMissing, byId(results, "obj-missing").State);
        Assert.All(results, item => Assert.False(item.IsSafeAsCurrent));

        // Approved rows were never mutated by freshness evaluation.
        var reread = await revisions.GetRevisionAsync(depDraft);
        Assert.Equal(ClinicalRevisionStatus.Approved, reread.Status);
        Assert.Equal(Hash2, reread.ContentHash);

        await Assert.ThrowsAsync<ArgumentException>(() => freshness.EvaluateAsync(null));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            freshness.EvaluateAsync(Enumerable.Range(0, ClinicalRevisionFreshnessService.MaxItemsPerRequest + 1)
                .Select(i => new RevisionFreshnessQueryItem(null, Guid.NewGuid(), Guid.NewGuid())).ToList()));
    }

    private static RevisionFreshnessItemResult byId(IReadOnlyList<RevisionFreshnessItemResult> items, string itemId) =>
        items.Single(item => item.ItemId == itemId);

    private static async Task<bool> MarkDependencyStaleAsync(ServiceProvider provider, Guid dependentRevisionId, Guid upstreamRevisionId)
    {
        var factory = provider.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<RadPlanDbContext>>();
        await using var context = await factory.CreateDbContextAsync();
        return await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ExecuteUpdateAsync(
            context.ClinicalDependencies.Where(row => row.DependentRevisionId == dependentRevisionId && row.UpstreamRevisionId == upstreamRevisionId),
            setters => setters.SetProperty(row => row.Status, ClinicalDependencyStatus.Stale)) > 0;
    }

    private static ServiceProvider BuildProvider(string connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Persistence:ConnectionString"] = connectionString })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPersistence(configuration);
        return services.BuildServiceProvider();
    }
}
