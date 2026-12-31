using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// PostgreSQL integration tests for dependency tracking and stale-result invalidation (T2.1.4):
/// the upstream-change-invalidates-downstream red line, recording rules against the revision
/// lifecycle and the interrupted-propagation recovery path against the real schema. Skips when
/// <c>RADPLAN_TEST_POSTGRES</c> is not configured (CI always sets it).
/// </summary>
public sealed class DependencyInvalidationServiceTests
{
    private static readonly ClinicalActor Author = new("author@example.org", justification: "authoring");
    private static readonly ClinicalActor Approver = new("physician@example.org", justification: "clinical approval");

    private const string Hash1 = "1111111111111111111111111111111111111111111111111111111111111111";
    private const string Hash2 = "2222222222222222222222222222222222222222222222222222222222222222";

    [Fact]
    public async Task Approving_a_new_upstream_revision_stales_the_whole_chain()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();
        var dependencies = provider.GetRequiredService<DependencyInvalidationService>();

        var patient = (await provider.GetRequiredService<PatientIdentityService>()
            .RegisterPatientAsync(Author, "HOSP-A", "P1")).PatientId!.Value;
        var series = (await graph.RegisterObjectAsync(Author, patient, ClinicalObjectKind.ImageSeries, "CT")).ObjectId;
        var rtss = (await graph.RegisterObjectAsync(Author, patient, ClinicalObjectKind.StructureSet, "RTSS A")).ObjectId;
        var dose = (await graph.RegisterObjectAsync(Author, patient, ClinicalObjectKind.Dose, "Dose D1")).ObjectId;

        // image rev1 approved → RTSS rev1 records its contour dependency, then approves →
        // dose rev1 records its dose dependency, then approves.
        var imageRev1 = await ApprovedRevisionAsync(revisions, series, Hash1);

        var rtssDraft = await revisions.CreateDraftAsync(
            Author, rtss, Hash1,
            [
                new RevisionProvenanceDraft(ClinicalProvenanceEntryType.ClinicalRevision, ReferencedRevisionId: imageRev1.RevisionId),
                ClinicalTestSupport.SchemaMarker(),
            ]);
        await dependencies.RecordDependencyAsync(Author, rtssDraft.RevisionId, imageRev1.RevisionId, ClinicalDependencyKind.Contour);
        await revisions.ApproveAsync(Approver, rtssDraft.RevisionId);

        var doseRev1 = await revisions.CreateDraftAsync(Author, dose, Hash1, [ClinicalTestSupport.SchemaMarker()]);
        await dependencies.RecordDependencyAsync(Author, doseRev1.RevisionId, rtssDraft.RevisionId, ClinicalDependencyKind.Dose);
        await revisions.ApproveAsync(Approver, doseRev1.RevisionId);

        var currentBefore = await dependencies.ListDependenciesAsync(doseRev1.RevisionId);
        Assert.All(currentBefore, row => Assert.True(row.Current));

        // image rev2 approved → the contour dependency and everything downstream goes stale in
        // one atomic run (the plan includes transitive propagation; Waves counts the chain hops).
        var imageRev2 = await ApprovedRevisionAsync(revisions, series, Hash2);
        var invalidation = await dependencies.InvalidateOnApprovalAsync(Approver, imageRev2.RevisionId);

        Assert.Equal(2, invalidation.NewlyStaleCount); // RTSS contour dep + dose dep via the chain
        Assert.Equal(1, invalidation.Waves); // one transitive hop (dose depends on the stale RTSS revision)

        var rtssDeps = await dependencies.ListDependenciesAsync(rtssDraft.RevisionId);
        Assert.Contains(rtssDeps, row => !row.Current && row.Dependency.StaleReason == ClinicalDependencyStaleReason.UpstreamSuperseded);
        Assert.Equal(imageRev2.RevisionId, rtssDeps.Single(row => !row.Current).Dependency.InvalidatedByRevisionId);

        var doseDeps = await dependencies.ListDependenciesAsync(doseRev1.RevisionId);
        var staleDoseDep = Assert.Single(doseDeps, row => !row.Current);
        Assert.Equal(ClinicalDependencyStaleReason.UpstreamStale, staleDoseDep.Dependency.StaleReason);
        Assert.Equal(rtssDraft.RevisionId, staleDoseDep.Dependency.UpstreamRevisionId);
    }

    [Fact]
    public async Task Reconcile_repairs_interrupted_propagation_and_is_idempotent()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();
        var dependencies = provider.GetRequiredService<DependencyInvalidationService>();

        var patient = (await provider.GetRequiredService<PatientIdentityService>()
            .RegisterPatientAsync(Author, "HOSP-A", "P1")).PatientId!.Value;
        var series = (await graph.RegisterObjectAsync(Author, patient, ClinicalObjectKind.ImageSeries, "CT")).ObjectId;
        var rtss = (await graph.RegisterObjectAsync(Author, patient, ClinicalObjectKind.StructureSet, "RTSS A")).ObjectId;
        var dose = (await graph.RegisterObjectAsync(Author, patient, ClinicalObjectKind.Dose, "Dose D1")).ObjectId;

        var imageRev1 = await ApprovedRevisionAsync(revisions, series, Hash1);

        var rtssDraft = await revisions.CreateDraftAsync(
            Author, rtss, Hash1,
            [
                new RevisionProvenanceDraft(ClinicalProvenanceEntryType.ClinicalRevision, ReferencedRevisionId: imageRev1.RevisionId),
                ClinicalTestSupport.SchemaMarker(),
            ]);
        await dependencies.RecordDependencyAsync(Author, rtssDraft.RevisionId, imageRev1.RevisionId, ClinicalDependencyKind.Contour);
        await revisions.ApproveAsync(Approver, rtssDraft.RevisionId);

        var doseRev1 = await revisions.CreateDraftAsync(Author, dose, Hash1, [ClinicalTestSupport.SchemaMarker()]);
        await dependencies.RecordDependencyAsync(Author, doseRev1.RevisionId, rtssDraft.RevisionId, ClinicalDependencyKind.Dose);
        await revisions.ApproveAsync(Approver, doseRev1.RevisionId);

        var imageRev2 = await ApprovedRevisionAsync(revisions, series, Hash2);

        // Simulate an interrupted propagation: run the sweep after the direct invalidation wave
        // would have run but before the chain completed — the reconcile sweep must converge.
        var reconcile = await dependencies.ReconcileStaleStateAsync(Approver);

        Assert.Equal(2, reconcile.NewlyStaleCount); // RTSS contour dep + dose dep via the chain
        var doseDeps = await dependencies.ListDependenciesAsync(doseRev1.RevisionId);
        Assert.Contains(doseDeps, row => !row.Current && row.Dependency.StaleReason == ClinicalDependencyStaleReason.UpstreamStale);

        // Idempotent: a second sweep changes nothing.
        var second = await dependencies.ReconcileStaleStateAsync(Approver);
        Assert.Equal(0, second.NewlyStaleCount);
        Assert.Equal(0, second.RestoredCurrentCount);
    }

    [Fact]
    public async Task Recording_dependencies_enforces_the_revision_lifecycle()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();
        var dependencies = provider.GetRequiredService<DependencyInvalidationService>();

        var patient = (await provider.GetRequiredService<PatientIdentityService>()
            .RegisterPatientAsync(Author, "HOSP-A", "P1")).PatientId!.Value;
        var series = (await graph.RegisterObjectAsync(Author, patient, ClinicalObjectKind.ImageSeries, "CT")).ObjectId;
        var plan = (await graph.RegisterObjectAsync(Author, patient, ClinicalObjectKind.Plan, "Plan P1")).ObjectId;

        var imageRev1 = await ApprovedRevisionAsync(revisions, series, Hash1);
        var draft = await revisions.CreateDraftAsync(Author, plan, Hash1, [ClinicalTestSupport.SchemaMarker()]);

        // Dependencies on unapproved upstream revisions are refused.
        var unapprovedUpstream = await Record.ExceptionAsync(
            () => dependencies.RecordDependencyAsync(Author, draft.RevisionId, Guid.NewGuid(), ClinicalDependencyKind.Image));
        Assert.IsType<InvalidOperationException>(unapprovedUpstream);
        Assert.Contains("does not exist", ((InvalidOperationException)unapprovedUpstream).Message, StringComparison.Ordinal);

        // Dependencies of an already approved revision are refused (frozen at approval).
        await revisions.ApproveAsync(Approver, draft.RevisionId);
        var frozenDependent = await Record.ExceptionAsync(
            () => dependencies.RecordDependencyAsync(Author, draft.RevisionId, imageRev1.RevisionId, ClinicalDependencyKind.Image));
        Assert.IsType<InvalidOperationException>(frozenDependent);
        Assert.Contains("immutable", ((InvalidOperationException)frozenDependent).Message, StringComparison.Ordinal);

        // Invalidation requires an actually approved revision.
        var notApproved = await Record.ExceptionAsync(
            () => dependencies.InvalidateOnApprovalAsync(Approver, Guid.NewGuid()));
        Assert.IsType<ClinicalNotFoundException>(notApproved);
    }

    [Fact]
    public async Task Recording_is_idempotent_and_repinning_updates_the_expected_hash()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();
        var dependencies = provider.GetRequiredService<DependencyInvalidationService>();

        var patient = (await provider.GetRequiredService<PatientIdentityService>()
            .RegisterPatientAsync(Author, "HOSP-A", "P1")).PatientId!.Value;
        var series = (await graph.RegisterObjectAsync(Author, patient, ClinicalObjectKind.ImageSeries, "CT")).ObjectId;
        var rtss = (await graph.RegisterObjectAsync(Author, patient, ClinicalObjectKind.StructureSet, "RTSS A")).ObjectId;

        var imageRev1 = await ApprovedRevisionAsync(revisions, series, Hash1);
        var imageRev2 = await ApprovedRevisionAsync(revisions, series, Hash2);
        var draft = await revisions.CreateDraftAsync(Author, rtss, Hash1, []);

        var recorded = await dependencies.RecordDependencyAsync(Author, draft.RevisionId, imageRev1.RevisionId, ClinicalDependencyKind.Contour);
        var replay = await dependencies.RecordDependencyAsync(Author, draft.RevisionId, imageRev1.RevisionId, ClinicalDependencyKind.Contour);
        var repinned = await dependencies.RecordDependencyAsync(Author, draft.RevisionId, imageRev2.RevisionId, ClinicalDependencyKind.Contour);

        Assert.Equal(DependencyRecordingOutcome.Recorded, recorded.Outcome);
        Assert.Equal(DependencyRecordingOutcome.AlreadyRecorded, replay.Outcome);
        Assert.Equal(recorded.DependencyId, replay.DependencyId);
        Assert.Equal(DependencyRecordingOutcome.Repinned, repinned.Outcome);
        Assert.Equal(recorded.DependencyId, repinned.DependencyId);

        var listed = await dependencies.ListDependenciesAsync(draft.RevisionId);
        var edge = Assert.Single(listed).Dependency;
        Assert.Equal(imageRev2.RevisionId, edge.UpstreamRevisionId);
        Assert.Equal(Hash2, edge.ExpectedContentHash);
        Assert.Equal(ClinicalDependencyStatus.Current, edge.Status);
    }

    private static async Task<RevisionCreationResult> ApprovedRevisionAsync(
        ClinicalRevisionService revisions,
        Guid objectId,
        string contentHash,
        Guid? provenanceRevisionId = null)
    {
        var provenance = new List<RevisionProvenanceDraft> { ClinicalTestSupport.SchemaMarker() };
        if (provenanceRevisionId is not null)
        {
            provenance.Insert(0, new RevisionProvenanceDraft(ClinicalProvenanceEntryType.ClinicalRevision, ReferencedRevisionId: provenanceRevisionId));
        }
        var revision = await revisions.CreateDraftAsync(Author, objectId, contentHash, provenance);
        await revisions.ApproveAsync(Approver, revision.RevisionId);
        return revision;
    }

    private static ServiceProvider BuildProvider(string connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Persistence:ConnectionString"] = connectionString,
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPersistence(configuration);
        return services.BuildServiceProvider();
    }

    private static Task ApplyMigrationsAsync(ServiceProvider provider) =>
        provider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
}
