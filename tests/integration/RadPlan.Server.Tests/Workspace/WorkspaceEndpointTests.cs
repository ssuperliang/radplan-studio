using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Contracts.Errors;
using RadPlan.Persistence;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Server.Tests;

/// <summary>
/// Integration tests for versioned workspace navigation state (F2.4 T2.4.5, IF-15):
/// conditional saves with ETag/If-Match, idempotent replay, conflict diagnostics, owner
/// isolation, role authorization and verification that no clinical object or revision is mutated.
/// </summary>
public sealed class WorkspaceEndpointTests
{
    private const string WorkspacesRoute = "/api/v1/workspaces";

    [Fact]
    public async Task Workspace_snapshot_save_restore_and_conflict_paths_never_touch_clinical_state()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        using var planner = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());

        var (patientId, planA, _, _) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        Guid planB;
        await using (var planScope = factory.Services.CreateAsyncScope())
        {
            planB = (await planScope.ServiceProvider.GetRequiredService<ClinicalGraphService>()
                .RegisterObjectAsync(
                    new ClinicalActor("workspace-test@example.org", justification: "second plan"),
                    patientId,
                    ClinicalObjectKind.Plan,
                    "Plan B")).ObjectId;
        }

        var workspaceId = Guid.NewGuid();
        var stateV1 = State(patientId, planA, "single", xMm: 1.5, sliceIndex: 4);

        // Create requires strong If-Match "v0"; an idempotency key protects interrupted retries.
        using var missingIfMatch = await PutAsync(planner, workspaceId, patientId, 0, stateV1, ifMatch: null);
        Assert.Equal(HttpStatusCode.PreconditionRequired, missingIfMatch.StatusCode);
        await AssertProblemAsync(missingIfMatch, RadPlanErrorCodes.PreconditionRequired);

        using var weakIfMatch = await PutAsync(planner, workspaceId, patientId, 0, stateV1, ifMatch: "W/\"v0\"");
        Assert.Equal(HttpStatusCode.PreconditionRequired, weakIfMatch.StatusCode);

        using var created = await PutAsync(planner, workspaceId, patientId, 0, stateV1, ifMatch: "\"v0\"", key: "save-1");
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        Assert.Equal("\"v1\"", created.Headers.ETag?.Tag);
        using var createdJson = await ClinicalTestHarness.ReadJsonAsync(created);
        Assert.Equal(1, createdJson.RootElement.GetProperty("snapshotVersion").GetInt32());
        Assert.Equal("v1", createdJson.RootElement.GetProperty("eTag").GetString());
        Assert.Equal("single", createdJson.RootElement.GetProperty("state").GetProperty("tabs")[0]
            .GetProperty("state").GetProperty("layout").GetString());
        Assert.Equal(1.5, createdJson.RootElement.GetProperty("state").GetProperty("tabs")[0]
            .GetProperty("state").GetProperty("crosshairMm").GetProperty("xMm").GetDouble());

        using var get = await planner.GetAsync($"{WorkspacesRoute}/{workspaceId}");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal("\"v1\"", get.Headers.ETag?.Tag);

        using var list = await planner.GetAsync($"{WorkspacesRoute}?patientId={patientId}");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var listJson = await ClinicalTestHarness.ReadJsonAsync(list);
        Assert.Equal(workspaceId, Assert.Single(listJson.RootElement.EnumerateArray()).GetProperty("workspaceId").GetGuid());

        // Replay with the same key and payload does not bump the version.
        using var replay = await PutAsync(planner, workspaceId, patientId, 1, stateV1, ifMatch: "\"v1\"", key: "save-1");
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using var replayJson = await ClinicalTestHarness.ReadJsonAsync(replay);
        Assert.Equal(1, replayJson.RootElement.GetProperty("snapshotVersion").GetInt32());

        // Switching plans stores each plan's view state; the second save carries both plan states.
        var planBState = State(patientId, planB, "mpr", xMm: 9.25, sliceIndex: 12);
        var stateV2 = State(patientId, planB, "mpr", xMm: 9.25, sliceIndex: 12) with
        {
            PlanViewStates =
            [
                new WorkspacePlanViewStateJson(planA, null, "tab-1", stateV1.Tabs, stateV1.Tabs[0].State),
                new WorkspacePlanViewStateJson(planB, null, "tab-1", planBState.Tabs, planBState.Tabs[0].State),
            ],
        };
        using var updated = await PutAsync(planner, workspaceId, patientId, 1, stateV2, ifMatch: "\"v1\"", key: "save-2");
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal("\"v2\"", updated.Headers.ETag?.Tag);
        using var updatedJson = await ClinicalTestHarness.ReadJsonAsync(updated);
        Assert.Equal(2, updatedJson.RootElement.GetProperty("snapshotVersion").GetInt32());
        var planStates = updatedJson.RootElement.GetProperty("state").GetProperty("planViewStates").EnumerateArray().ToList();
        Assert.Equal(2, planStates.Count);
        Assert.Contains(planStates, entry => entry.GetProperty("planObjectId").GetGuid() == planA
            && entry.GetProperty("state").GetProperty("layout").GetString() == "single");
        Assert.Contains(planStates, entry => entry.GetProperty("planObjectId").GetGuid() == planB
            && entry.GetProperty("state").GetProperty("layout").GetString() == "mpr"
            && entry.GetProperty("state").GetProperty("crosshairMm").GetProperty("xMm").GetDouble() == 9.25);

        // Stale and create-over-existing writers fail closed with stable codes and trace IDs.
        using var stale = await PutAsync(planner, workspaceId, patientId, 1, stateV1, ifMatch: "\"v1\"", key: "stale");
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        await AssertProblemAsync(stale, RadPlanErrorCodes.PreconditionFailed);

        using var duplicate = await PutAsync(planner, workspaceId, patientId, 0, stateV1, ifMatch: "\"v0\"", key: "dup");
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        await AssertProblemAsync(duplicate, RadPlanErrorCodes.Conflict);

        using var keyReuse = await PutAsync(planner, workspaceId, patientId, 2, stateV1, ifMatch: "\"v2\"", key: "save-2");
        Assert.Equal(HttpStatusCode.Conflict, keyReuse.StatusCode);
        await AssertProblemAsync(keyReuse, RadPlanErrorCodes.Conflict);

        using var invalid = await PutAsync(planner, workspaceId, patientId, 2, stateV2 with { StateVersion = 99 }, ifMatch: "\"v2\"");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        await AssertProblemAsync(invalid, RadPlanErrorCodes.ValidationFailed);

        // No clinical object, revision or approval was created or modified by workspace writes.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RadPlanDbContext>();
        Assert.Equal(2, await db.ClinicalObjects.CountAsync(row => row.PatientId == patientId));
        Assert.Equal(1, await db.ClinicalRevisions.CountAsync(row => row.ObjectId == planA));
        Assert.Equal(0, await db.ClinicalRevisions.CountAsync(row => row.ObjectId == planB));
    }

    [Fact]
    public async Task Workspace_snapshots_are_owner_scoped_and_role_gated()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        var (patientId, planA, _, _) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);

        var workspaceId = Guid.NewGuid();
        var state = State(patientId, planA, "single", 0, 0);
        using (var planner = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken()))
        using (var created = await PutAsync(planner, workspaceId, patientId, 0, state, "\"v0\""))
        {
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        }

        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{WorkspacesRoute}/{workspaceId}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await PutAsync(anonymous, workspaceId, patientId, 1, state, "\"v1\"")).StatusCode);

        using var admin = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "admin-1", roles: ["admin"]));
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync($"{WorkspacesRoute}/{workspaceId}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await PutAsync(admin, workspaceId, patientId, 1, state, "\"v1\"")).StatusCode);

        using var otherPlanner = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken(ClinicalTestHarness.PlannerTwoSubject));
        using var crossOwnerGet = await otherPlanner.GetAsync($"{WorkspacesRoute}/{workspaceId}");
        Assert.Equal(HttpStatusCode.Forbidden, crossOwnerGet.StatusCode);
        await AssertProblemAsync(crossOwnerGet, RadPlanErrorCodes.Forbidden);
        using var crossOwnerPut = await PutAsync(otherPlanner, workspaceId, patientId, 1, state, "\"v1\"");
        Assert.Equal(HttpStatusCode.Forbidden, crossOwnerPut.StatusCode);
        await AssertProblemAsync(crossOwnerPut, RadPlanErrorCodes.Forbidden);

        using var missing = await otherPlanner.GetAsync($"{WorkspacesRoute}/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        await AssertProblemAsync(missing, RadPlanErrorCodes.NotFound);

        // An owner can save a separate workspace for the same patient without visibility to the other.
        var otherWorkspaceId = Guid.NewGuid();
        using (var own = await PutAsync(otherPlanner, otherWorkspaceId, patientId, 0, state, "\"v0\""))
        {
            Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        }
        using var otherList = await otherPlanner.GetAsync($"{WorkspacesRoute}?patientId={patientId}");
        using var otherListJson = await ClinicalTestHarness.ReadJsonAsync(otherList);
        var otherIds = otherListJson.RootElement.EnumerateArray().Select(item => item.GetProperty("workspaceId").GetGuid()).ToList();
        Assert.Contains(otherWorkspaceId, otherIds);
        Assert.DoesNotContain(workspaceId, otherIds);

        // Physician has patient.read + plan.read and may save/restore their own workspace;
        // another user's workspace stays forbidden even for that role.
        using var physician = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PhysicianToken());
        using var physicianForeign = await physician.GetAsync($"{WorkspacesRoute}/{workspaceId}");
        Assert.Equal(HttpStatusCode.Forbidden, physicianForeign.StatusCode);
        await AssertProblemAsync(physicianForeign, RadPlanErrorCodes.Forbidden);
        var physicianWorkspaceId = Guid.NewGuid();
        using (var created = await PutAsync(physician, physicianWorkspaceId, patientId, 0, state, "\"v0\""))
        {
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await physician.GetAsync($"{WorkspacesRoute}/{physicianWorkspaceId}")).StatusCode);
    }

    [Fact]
    public async Task Workspace_schema_envelope_supports_contexts_and_refuses_unknown_versions()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        using var planner = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());

        var (patientId, planId, draftRevisionId, draftToken) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        Guid courseId;
        Guid otherCourseId;
        Guid otherPatientId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var identity = scope.ServiceProvider.GetRequiredService<PatientIdentityService>();
            var actor = new ClinicalActor("schema-endpoint@example.org", justification: "course context");
            courseId = (await identity.RegisterCourseAsync(actor, patientId, "Course S1")).CourseId;
            otherPatientId = (await identity.RegisterPatientAsync(actor, "HOSP-EP", "MRN-EP-OTHER")).PatientId!.Value;
            otherCourseId = (await identity.RegisterCourseAsync(actor, otherPatientId, "Other course")).CourseId;
        }

        var courseWs = Guid.NewGuid();
        var patientWs = Guid.NewGuid();
        var view = new WorkspaceViewStateJson(planId, draftRevisionId, "multi", null, null, false, [], [], [planId],
            new WorkspaceCrosshairJson(0, 0, 0), new WorkspaceViewportJson(1, 40, 400, 2));
        object StateBody(int stateVersion = 1) => new
        {
            stateVersion,
            patientId,
            activeTabId = "tab-1",
            activePlanObjectId = planId,
            tabs = new[] { new WorkspaceTabJson("tab-1", "View 1", view) },
            savedViews = Array.Empty<object>(),
            history = Array.Empty<object>(),
            historyIndex = 0,
            planViewStates = Array.Empty<WorkspacePlanViewStateJson>(),
        };

        // Course context create.
        using var courseCreate = await PutBodyAsync(planner, courseWs, new
        {
            patientId,
            expectedSnapshotVersion = 0,
            stateSchemaVersion = "1.0.0",
            contextKind = "course",
            courseId,
            state = StateBody(),
        }, "\"v0\"", "course-key-1");
        Assert.Equal(HttpStatusCode.OK, courseCreate.StatusCode);
        using (var doc = await ClinicalTestHarness.ReadJsonAsync(courseCreate))
        {
            Assert.Equal("1.0.0", doc.RootElement.GetProperty("stateSchemaVersion").GetString());
            Assert.Equal("course", doc.RootElement.GetProperty("contextKind").GetString());
            Assert.Equal(courseId, doc.RootElement.GetProperty("courseId").GetGuid());
        }

        // Separate patient context for the same patient also succeeds.
        using var patientCreate = await PutBodyAsync(planner, patientWs, new
        {
            patientId,
            expectedSnapshotVersion = 0,
            contextKind = "patient",
            state = StateBody(),
        }, "\"v0\"", "patient-key-1");
        Assert.Equal(HttpStatusCode.OK, patientCreate.StatusCode);

        // Unknown stateSchemaVersion -> 400 validation_failed with traceId.
        using var badVersion = await PutBodyAsync(planner, Guid.NewGuid(), new
        {
            patientId,
            expectedSnapshotVersion = 0,
            stateSchemaVersion = "99.0.0",
            state = StateBody(),
        }, "\"v0\"", "bad-ver");
        Assert.Equal(HttpStatusCode.BadRequest, badVersion.StatusCode);
        await AssertProblemAsync(badVersion, RadPlanErrorCodes.ValidationFailed);

        // Course belonging to another patient -> 400, no write.
        using var wrongCourse = await PutBodyAsync(planner, Guid.NewGuid(), new
        {
            patientId,
            expectedSnapshotVersion = 0,
            contextKind = "course",
            courseId = otherCourseId,
            state = StateBody(),
        }, "\"v0\"", "wrong-course");
        Assert.Equal(HttpStatusCode.BadRequest, wrongCourse.StatusCode);
        await AssertProblemAsync(wrongCourse, RadPlanErrorCodes.ValidationFailed);

        // Context filter on list returns only the requested context.
        using var listCourse = await planner.GetAsync($"{WorkspacesRoute}?patientId={patientId}&contextKind=course");
        Assert.Equal(HttpStatusCode.OK, listCourse.StatusCode);
        using (var listDoc = await ClinicalTestHarness.ReadJsonAsync(listCourse))
        {
            Assert.Single(listDoc.RootElement.EnumerateArray());
        }

        // Approval neutrality: referenced draft revision is still draft and unchanged.
        using var draftGet = await planner.GetAsync($"/api/v1/clinical/revisions/{draftRevisionId}");
        Assert.Equal(HttpStatusCode.OK, draftGet.StatusCode);
        using var draftDoc = await ClinicalTestHarness.ReadJsonAsync(draftGet);
        Assert.Equal("draft", draftDoc.RootElement.GetProperty("status").GetString()!.ToLowerInvariant());
        Assert.Equal(draftToken, draftDoc.RootElement.GetProperty("revisionToken").GetString());
    }

    private static async Task<HttpResponseMessage> PutBodyAsync(
        HttpClient client, Guid workspaceId, object body, string? ifMatch, string? key = null)
    {
        using var request = ClinicalTestHarness.Json(HttpMethod.Put, $"{WorkspacesRoute}/{workspaceId}", body);
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        if (key is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PutAsync(
        HttpClient client,
        Guid workspaceId,
        Guid patientId,
        int expectedVersion,
        object state,
        string? ifMatch,
        string? key = null)
    {
        using var request = ClinicalTestHarness.Json(
            HttpMethod.Put,
            $"{WorkspacesRoute}/{workspaceId}",
            new { patientId, expectedSnapshotVersion = expectedVersion, state });
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        if (key is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, string expectedCode)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var json = await ClinicalTestHarness.ReadJsonAsync(response);
        Assert.Equal(expectedCode, json.RootElement.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("traceId").GetString()));
    }

    private static WorkspaceStateJson State(Guid patientId, Guid planId, string layout, double xMm, int sliceIndex)
    {
        var view = new WorkspaceViewStateJson(
            planId,
            null,
            layout,
            null,
            null,
            false,
            [],
            [],
            [planId],
            new WorkspaceCrosshairJson(xMm, 0, 0),
            new WorkspaceViewportJson(1, 40, 400, sliceIndex));
        return new WorkspaceStateJson(
            1,
            patientId,
            "tab-1",
            planId,
            [new WorkspaceTabJson("tab-1", "View 1", view)],
            [],
            [],
            0,
            [new WorkspacePlanViewStateJson(planId, null, "tab-1", [new WorkspaceTabJson("tab-1", "View 1", view)], view)]);
    }

    private static Task ApplyMigrationsAsync(WebApplicationFactory<Program> factory) =>
        factory.Services.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();

    private sealed record WorkspaceViewportJson(double Zoom, double WindowCenter, double WindowWidth, int SliceIndex);

    private sealed record WorkspaceCrosshairJson(double XMm, double YMm, double ZMm);

    private sealed record WorkspaceViewStateJson(
        Guid? ActivePlanObjectId,
        Guid? ActivePlanRevisionId,
        string Layout,
        Guid? PrimarySeriesObjectId,
        Guid? SecondarySeriesObjectId,
        bool Linked,
        Guid[] OverlayObjectIds,
        Guid[] DoseObjectIds,
        Guid[] SelectedObjectIds,
        WorkspaceCrosshairJson CrosshairMm,
        WorkspaceViewportJson Viewport);

    private sealed record WorkspaceTabJson(string TabId, string Title, WorkspaceViewStateJson State);

    private sealed record WorkspacePlanViewStateJson(
        Guid PlanObjectId,
        Guid? RevisionId,
        string ActiveTabId,
        WorkspaceTabJson[] Tabs,
        WorkspaceViewStateJson State);

    private sealed record WorkspaceStateJson(
        int StateVersion,
        Guid PatientId,
        string ActiveTabId,
        Guid? ActivePlanObjectId,
        WorkspaceTabJson[] Tabs,
        object[] SavedViews,
        object[] History,
        int HistoryIndex,
        WorkspacePlanViewStateJson[] PlanViewStates);
}
