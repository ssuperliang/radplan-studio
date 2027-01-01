using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Contracts.Errors;
using RadPlan.Persistence.Clinical;
using RadPlan.Persistence.Workspace;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// PostgreSQL integration tests for versioned workspace navigation state (F2.4 T2.4.5, IF-15):
/// optimistic concurrency, idempotent replay, owner isolation, structural validation and the
/// red line that saving UI state never mutates clinical objects or revisions.
/// Skips when <c>RADPLAN_TEST_POSTGRES</c> is not configured.
/// </summary>
public sealed class WorkspaceSnapshotServiceTests
{
    private const string Owner = "https://identity.example|planner-1";
    private static readonly ClinicalActor Actor = new("workspace@example.org", justification: "workspace test");

    [Fact]
    public async Task Snapshots_support_conditional_versioning_and_idempotent_replay()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var identity = provider.GetRequiredService<PatientIdentityService>();
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();
        var workspaces = provider.GetRequiredService<WorkspaceSnapshotService>();

        var patientId = (await identity.RegisterPatientAsync(Actor, "HOSP-W", "MRN-W1")).PatientId!.Value;
        var planId = (await graph.RegisterObjectAsync(Actor, patientId, ClinicalObjectKind.Plan, "Plan W")).ObjectId;
        var revisionId = (await revisions.CreateDraftAsync(Actor, planId, new string('a', 64), [ClinicalTestSupport.SchemaMarker()])).RevisionId;
        var workspaceId = Guid.NewGuid();

        var initial = State(patientId, planId, revisionId, layout: "single", xMm: 0, sliceIndex: 3);
        var v1 = await workspaces.PutAsync(workspaceId, Owner, patientId, 0, "key-1", initial);
        Assert.Equal(1, v1.SnapshotVersion);
        Assert.Equal("v1", v1.ETag);
        Assert.Equal("single", v1.State.Tabs[0].State.Layout);
        Assert.Equal(3, v1.State.Tabs[0].State.Viewport.SliceIndex);

        var fetched = await workspaces.GetAsync(workspaceId, Owner);
        Assert.NotNull(fetched);
        Assert.Equal("v1", fetched.ETag);
        Assert.Single(await workspaces.ListForPatientAsync(patientId, Owner));
        Assert.Empty(await workspaces.ListForPatientAsync(patientId, "https://identity.example|other"));

        // Exact replay with the same idempotency key and payload does not increment the version.
        var replay = await workspaces.PutAsync(workspaceId, Owner, patientId, 1, "key-1", initial);
        Assert.Equal(1, replay.SnapshotVersion);

        // A different payload under the same key is a conflict, never a silent overwrite.
        var changed = State(patientId, planId, revisionId, layout: "mpr", xMm: 12.5, sliceIndex: 9);
        var keyConflict = await Assert.ThrowsAsync<ClinicalConflictException>(
            () => workspaces.PutAsync(workspaceId, Owner, patientId, 1, "key-1", changed));
        Assert.Equal(RadPlanErrorCodes.Conflict, keyConflict.ProblemCode);

        var v2 = await workspaces.PutAsync(workspaceId, Owner, patientId, 1, "key-2", changed);
        Assert.Equal(2, v2.SnapshotVersion);
        Assert.Equal("v2", v2.ETag);
        Assert.Equal("mpr", v2.State.Tabs[0].State.Layout);
        Assert.Equal(12.5, v2.State.Tabs[0].State.CrosshairMm.XMm);

        // Stale writer and create-over-existing are refused with actionable diagnostics.
        var stale = await Assert.ThrowsAsync<ClinicalConflictException>(
            () => workspaces.PutAsync(workspaceId, Owner, patientId, 1, "key-3", initial));
        Assert.Equal(RadPlanErrorCodes.PreconditionFailed, stale.ProblemCode);
        Assert.Contains("current is 2", stale.Message);
        var duplicate = await Assert.ThrowsAsync<ClinicalConflictException>(
            () => workspaces.PutAsync(workspaceId, Owner, patientId, 0, "key-4", initial));
        Assert.Equal(RadPlanErrorCodes.Conflict, duplicate.ProblemCode);
        var missingUpdate = await Assert.ThrowsAsync<ClinicalConflictException>(
            () => workspaces.PutAsync(Guid.NewGuid(), Owner, patientId, 3, "key-5", initial));
        Assert.Equal(RadPlanErrorCodes.PreconditionFailed, missingUpdate.ProblemCode);

        // Owner isolation and unknown patient fail closed.
        await Assert.ThrowsAsync<WorkspaceOwnerMismatchException>(() => workspaces.GetAsync(workspaceId, "https://identity.example|other"));
        var unknownPatient = Guid.NewGuid();
        await Assert.ThrowsAsync<ClinicalNotFoundException>(
            () => workspaces.PutAsync(Guid.NewGuid(), Owner, unknownPatient, 0, null,
                State(unknownPatient, null, null, "single", 0, 0)));

        await Assert.ThrowsAsync<WorkspaceOwnerMismatchException>(
            () => workspaces.PutAsync(workspaceId, "https://identity.example|other", patientId, 2, null, initial));

        // Clinical graph is untouched: exactly one object and one revision remain.
        await using var context = await provider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>().CreateDbContextAsync();
        Assert.Equal(1, await context.ClinicalObjects.CountAsync(row => row.PatientId == patientId));
        Assert.Equal(1, await context.ClinicalRevisions.CountAsync(row => row.ObjectId == planId));
        Assert.Equal(revisionId, (await context.ClinicalRevisions.SingleAsync(row => row.ObjectId == planId)).RevisionId);
    }

    [Fact]
    public async Task Invalid_state_and_cross_patient_references_are_rejected_before_writing()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var identity = provider.GetRequiredService<PatientIdentityService>();
        var workspaces = provider.GetRequiredService<WorkspaceSnapshotService>();
        var patientId = (await identity.RegisterPatientAsync(Actor, "HOSP-W", "MRN-W2")).PatientId!.Value;
        var workspaceId = Guid.NewGuid();

        var badVersion = State(patientId, null, null, "single", 0, 0) with { StateVersion = 99 };
        var ex1 = await Assert.ThrowsAsync<WorkspaceValidationException>(
            () => workspaces.PutAsync(workspaceId, Owner, patientId, 0, null, badVersion));
        Assert.Equal("state.stateVersion", ex1.Field);

        var badCrosshair = State(patientId, null, null, "single", double.NaN, 0);
        var ex2 = await Assert.ThrowsAsync<WorkspaceValidationException>(
            () => workspaces.PutAsync(workspaceId, Owner, patientId, 0, null, badCrosshair));
        Assert.Equal("state.tabs", ex2.Field);

        var badWindow = State(patientId, null, null, "single", 0, 0) with
        {
            Tabs = [Tab("tab-1", "View 1", Viewport(patientId, null, null, "single", 0, 0) with
            {
                Viewport = new WorkspaceViewportState(1, 0, 0, 0),
            })],
        };
        var ex3 = await Assert.ThrowsAsync<WorkspaceValidationException>(
            () => workspaces.PutAsync(workspaceId, Owner, patientId, 0, null, badWindow));
        Assert.Equal("state.tabs", ex3.Field);

        var crossPatientHistory = State(patientId, null, null, "single", 0, 0) with
        {
            History =
            [
                new WorkspaceHistoryEntry(
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    null,
                    "object",
                    "Other patient",
                    Viewport(patientId, null, null, "single", 0, 0),
                    TimeProvider.System.GetUtcNow()),
            ],
            HistoryIndex = 1,
        };
        var ex4 = await Assert.ThrowsAsync<WorkspaceValidationException>(
            () => workspaces.PutAsync(workspaceId, Owner, patientId, 0, null, crossPatientHistory));
        Assert.Equal("state.history", ex4.Field);

        var badIndex = State(patientId, null, null, "single", 0, 0) with { HistoryIndex = 5 };
        await Assert.ThrowsAsync<WorkspaceValidationException>(
            () => workspaces.PutAsync(workspaceId, Owner, patientId, 0, null, badIndex));

        Assert.Null(await workspaces.GetAsync(workspaceId, Owner));
    }

    private static WorkspaceViewState Viewport(
        Guid patientId,
        Guid? planId,
        Guid? revisionId,
        string layout,
        double xMm,
        int sliceIndex) => new(
        planId,
        revisionId,
        layout,
        null,
        null,
        false,
        [],
        [],
        planId is null ? [] : [planId.Value],
        new WorkspaceCrosshair(xMm, 0, 0),
        new WorkspaceViewportState(1, 40, 400, sliceIndex));

    private static WorkspaceTabState Tab(string id, string title, WorkspaceViewState state) => new(id, title, state);

    private static WorkspaceSnapshotState State(
        Guid patientId,
        Guid? planId,
        Guid? revisionId,
        string layout,
        double xMm,
        int sliceIndex)
    {
        var view = Viewport(patientId, planId, revisionId, layout, xMm, sliceIndex);
        return new WorkspaceSnapshotState(
            1,
            patientId,
            "tab-1",
            planId,
            [Tab("tab-1", "View 1", view)],
            [],
            [],
            0,
            planId is null ? [] : [new WorkspacePlanViewState(planId.Value, revisionId, "tab-1", [Tab("tab-1", "View 1", view)], view)]);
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
