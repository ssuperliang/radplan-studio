using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Contracts.Errors;
using RadPlan.Persistence.Clinical;
using RadPlan.Persistence.Workspace;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// PostgreSQL tests for the versioned workspace snapshot schema envelope (F2.5 T2.5.1):
/// schema version negotiation, patient vs course context scoping, composite idempotency
/// fingerprinting, the schema-document contract and approval neutrality under interrupted writes.
/// </summary>
public sealed class WorkspaceSnapshotSchemaTests
{
    private const string Owner = "https://identity.example|planner-schema";
    private static readonly ClinicalActor Actor = new("planner-schema@example.org", justification: "workspace schema test");

    [Fact]
    public void Published_json_schema_matches_the_serialized_v1_state_contract()
    {
        var root = RepoRoot();
        using var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            root, "docs", "architecture", "schemas", "workspace-snapshot-1.0.0.schema.json")));
        Assert.Equal(1, schema.RootElement.GetProperty("properties").GetProperty("stateVersion").GetProperty("const").GetInt32());

        var view = new WorkspaceViewState(
            Guid.NewGuid(), Guid.NewGuid(), "mpr", Guid.NewGuid(), Guid.NewGuid(), true,
            [Guid.NewGuid()], [Guid.NewGuid()], [Guid.NewGuid()],
            new WorkspaceCrosshair(1, 2, 3), new WorkspaceViewportState(1.2, 40, 400, 5));
        var patientId = Guid.NewGuid();
        var state = new WorkspaceSnapshotState(
            1,
            patientId,
            "tab-1",
            Guid.NewGuid(),
            [new WorkspaceTabState("tab-1", "View 1", view)],
            [new WorkspaceSavedView(Guid.NewGuid(), "saved", patientId, null, view, DateTimeOffset.UtcNow)],
            [],
            0,
            []);
        using var serialized = JsonDocument.Parse(JsonSerializer.Serialize(state, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        AssertKeySetsEqual(schema.RootElement.GetProperty("required"), schema.RootElement.GetProperty("properties"), serialized.RootElement);

        var defs = schema.RootElement.GetProperty("$defs");
        AssertKeySetsEqual(defs.GetProperty("viewState").GetProperty("required"), defs.GetProperty("viewState").GetProperty("properties"), serialized.RootElement.GetProperty("tabs")[0].GetProperty("state"));
        AssertKeySetsEqual(defs.GetProperty("viewport").GetProperty("required"), defs.GetProperty("viewport").GetProperty("properties"), serialized.RootElement.GetProperty("tabs")[0].GetProperty("state").GetProperty("viewport"));
        AssertKeySetsEqual(defs.GetProperty("crosshair").GetProperty("required"), defs.GetProperty("crosshair").GetProperty("properties"), serialized.RootElement.GetProperty("tabs")[0].GetProperty("state").GetProperty("crosshairMm"));
        AssertKeySetsEqual(defs.GetProperty("tab").GetProperty("required"), defs.GetProperty("tab").GetProperty("properties"), serialized.RootElement.GetProperty("tabs")[0]);
    }

    [Fact]
    public async Task Context_envelopes_enforce_schema_version_and_course_ownership()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var identity = provider.GetRequiredService<PatientIdentityService>();
        var workspaces = provider.GetRequiredService<WorkspaceSnapshotService>();

        var patientA = (await identity.RegisterPatientAsync(Actor, "HOSP-S", "MRN-S1")).PatientId!.Value;
        var patientB = (await identity.RegisterPatientAsync(Actor, "HOSP-S", "MRN-S2")).PatientId!.Value;
        var courseA = (await identity.RegisterCourseAsync(Actor, patientA, "Course A")).CourseId;
        var courseB = (await identity.RegisterCourseAsync(Actor, patientB, "Course B")).CourseId;

        var wsPatient = Guid.NewGuid();
        var wsCourse = Guid.NewGuid();
        var state = State(patientA);

        // Default envelope defaults to stateSchemaVersion 1.0.0, context patient.
        var patientSnap = await workspaces.PutAsync(wsPatient, Owner, patientA, 0, "ctx-key-1", state);
        Assert.Equal("1.0.0", patientSnap.StateSchemaVersion);
        Assert.Equal("patient", patientSnap.ContextKind);
        Assert.Null(patientSnap.CourseId);

        // Course context for the same user+patient is a separate context row.
        var courseSnap = await workspaces.PutAsync(wsCourse, Owner, patientA, 0, "ctx-key-1", state, contextKind: "course", courseId: courseA);
        Assert.Equal("course", courseSnap.ContextKind);
        Assert.Equal(courseA, courseSnap.CourseId);

        // Replaying the same key under the patient context must not return the course snapshot.
        var replay = await workspaces.PutAsync(wsPatient, Owner, patientA, 1, "ctx-key-1", state);
        Assert.Equal(1, replay.SnapshotVersion);

        Assert.Single(await workspaces.ListForPatientAsync(patientA, Owner, contextKind: "course", courseId: courseA));
        Assert.Single(await workspaces.ListForPatientAsync(patientA, Owner, contextKind: "patient"));
        Assert.Equal(2, (await workspaces.ListForPatientAsync(patientA, Owner)).Count);

        // Unsupported envelope schema version -> actionable validation failure, nothing written.
        var badVersion = await Assert.ThrowsAsync<WorkspaceValidationException>(
            () => workspaces.PutAsync(Guid.NewGuid(), Owner, patientA, 0, null, state, stateSchemaVersion: "2.0.0"));
        Assert.Equal("stateSchemaVersion", badVersion.Field);
        Assert.Equal(RadPlanErrorCodes.ValidationFailed, badVersion.ProblemCode);

        // Cross-patient course, missing courseId, or courseId on patient context all refuse.
        await Assert.ThrowsAsync<WorkspaceValidationException>(
            () => workspaces.PutAsync(Guid.NewGuid(), Owner, patientA, 0, null, state, contextKind: "course", courseId: courseB));
        await Assert.ThrowsAsync<WorkspaceValidationException>(
            () => workspaces.PutAsync(Guid.NewGuid(), Owner, patientA, 0, null, state, contextKind: "course"));
        await Assert.ThrowsAsync<WorkspaceValidationException>(
            () => workspaces.PutAsync(Guid.NewGuid(), Owner, patientA, 0, null, state, contextKind: "patient", courseId: courseA));

        Assert.Null(await workspaces.GetAsync(Guid.NewGuid(), Owner));
        await Assert.ThrowsAsync<WorkspaceOwnerMismatchException>(() => workspaces.GetAsync(wsCourse, "https://identity.example|other-owner"));
        Assert.Equal(2, (await workspaces.ListForPatientAsync(patientA, Owner)).Count);
    }

    [Fact]
    public async Task Interrupted_or_conflicting_snapshot_writes_never_touch_clinical_state()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var identity = provider.GetRequiredService<PatientIdentityService>();
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();
        var seedWorkspaces = provider.GetRequiredService<WorkspaceSnapshotService>();

        var patientId = (await identity.RegisterPatientAsync(Actor, "HOSP-S", "MRN-APPR")).PatientId!.Value;
        var planId = (await graph.RegisterObjectAsync(Actor, patientId, ClinicalObjectKind.Plan, "Plan schema")).ObjectId;
        var draft = await revisions.CreateDraftAsync(Actor, planId, new string('c', 64), [ClinicalTestSupport.SchemaMarker()], "create-draft-appr");
        var approvedDraft = await revisions.CreateDraftAsync(Actor, planId, new string('d', 64), [ClinicalTestSupport.SchemaMarker()], "create-draft-appr-2");
        var approved = await revisions.ApproveAsync(new ClinicalActor("physician@example.org", "physician"), approvedDraft.RevisionId, "approve baseline");
        Assert.Equal(ClinicalRevisionStatus.Approved, approved.Status);

        var workspaceId = Guid.NewGuid();
        var state = State(patientId, planId, approvedDraft.RevisionId);
        await seedWorkspaces.PutAsync(workspaceId, Owner, patientId, 0, "save-v1", state);

        // Simulate a crash mid-write (SaveChanges throws after reaching the database interceptor stage).
        var faultFactory = new FaultingContextFactory(database.ConnectionString, new FailOnceSaveInterceptor());
        var faultingService = new WorkspaceSnapshotService(faultFactory);
        await Assert.ThrowsAsync<InjectedSaveFaultException>(() => faultingService.PutAsync(
            workspaceId, Owner, patientId, 1, "save-v2", State(patientId, planId, draft.RevisionId)));

        // Conflict path: stale expected version after the failed write is still v1.
        var conflict = await Assert.ThrowsAsync<ClinicalConflictException>(() => faultingService.PutAsync(
            workspaceId, Owner, patientId, 2, "save-v3", state));
        Assert.Equal(RadPlanErrorCodes.PreconditionFailed, conflict.ProblemCode);

        var reloaded = await seedWorkspaces.GetAsync(workspaceId, Owner);
        Assert.NotNull(reloaded);
        Assert.Equal(1, reloaded.SnapshotVersion);
        Assert.Equal(approvedDraft.RevisionId, reloaded.State.Tabs[0].State.ActivePlanRevisionId);

        // Clinical revisions are untouched: draft stayed draft, approved stayed approved & immutable.
        var draftAfter = await revisions.GetRevisionAsync(draft.RevisionId);
        Assert.Equal(ClinicalRevisionStatus.Draft, draftAfter.Status);
        Assert.Equal(draft.RevisionToken, draftAfter.RevisionToken);

        var approvedAfter = await revisions.GetRevisionAsync(approvedDraft.RevisionId);
        Assert.Equal(ClinicalRevisionStatus.Approved, approvedAfter.Status);
        Assert.Equal(approved.RevisionToken, approvedAfter.RevisionToken);

        // Recovery/approval-neutral write never approves a draft referenced in UI state.
        await seedWorkspaces.PutAsync(workspaceId, Owner, patientId, 1, "save-v4", State(patientId, planId, draft.RevisionId));
        Assert.Equal(ClinicalRevisionStatus.Draft, (await revisions.GetRevisionAsync(draft.RevisionId)).Status);
    }

    private static void AssertKeySetsEqual(JsonElement required, JsonElement properties, JsonElement payload)
    {
        var requiredSet = required.EnumerateArray().Select(item => item.GetString()!).ToHashSet(StringComparer.Ordinal);
        var propSet = properties.EnumerateObject().Select(item => item.Name).ToHashSet(StringComparer.Ordinal);
        var payloadSet = payload.EnumerateObject().Select(item => item.Name).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(requiredSet, propSet);
        Assert.Equal(propSet, payloadSet);
    }

    private static WorkspaceSnapshotState State(Guid patientId, Guid? planId = null, Guid? revisionId = null)
    {
        var view = new WorkspaceViewState(
            planId, revisionId, "mpr", null, null, false, [], [], planId is null ? [] : [planId.Value],
            new WorkspaceCrosshair(0, 0, 0), new WorkspaceViewportState(1, 40, 400, 1));
        return new WorkspaceSnapshotState(
            1, patientId, "tab-1", planId,
            [new WorkspaceTabState("tab-1", "View 1", view)], [], [], 0,
            planId is null ? [] : [new WorkspacePlanViewState(planId.Value, revisionId, "tab-1", [new WorkspaceTabState("tab-1", "View 1", view)], view)]);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "RadPlanStudio.slnx"))) return dir.FullName;
            dir = dir.Parent!;
        }
        throw new InvalidOperationException("Repository root not found from test base directory.");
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

    private static Task ApplyMigrationsAsync(ServiceProvider provider) =>
        provider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();

    private sealed class InjectedSaveFaultException() : Exception("Injected crash before SaveChanges commit");

    private sealed class FailOnceSaveInterceptor : SaveChangesInterceptor
    {
        private int _armed = 1;
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _armed, 0) == 1)
            {
                throw new InjectedSaveFaultException();
            }
            return ValueTask.FromResult(result);
        }
    }

    private sealed class FaultingContextFactory(string connectionString, IInterceptor interceptor) : IDbContextFactory<RadPlanDbContext>
    {
        public RadPlanDbContext CreateDbContext() => CreateDbContextAsync().GetAwaiter().GetResult();

        public Task<RadPlanDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            var options = new DbContextOptionsBuilder<RadPlanDbContext>()
                .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(typeof(RadPlanDbContext).Assembly.FullName))
                .AddInterceptors(interceptor)
                .Options;
            return Task.FromResult(new RadPlanDbContext(options));
        }
    }
}
