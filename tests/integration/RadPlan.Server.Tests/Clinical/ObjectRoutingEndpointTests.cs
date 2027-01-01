using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Server.Tests;

/// <summary>
/// Integration tests for object-centric routing and deep links (F2.4 T2.4.2). Seeds a published
/// import, creates a historical approved revision plus a newer draft, and asserts that a pinned
/// deep link restores the exact revision (not the latest), unpinned links resolve the latest
/// revision, mismatched/cross-patient links return 404 not_found, and authorization is enforced.
/// </summary>
public sealed class ObjectRoutingEndpointTests
{
    private const string PatientsRoute = "/api/v1/explorer/patients";

    [Fact]
    public async Task Deep_link_restores_exact_revision_and_reports_historical_state_without_mutating_clinical_data()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        using var planner = PlannerClient(factory);

        var uids = TestUids.New();
        var batchId = await StageAndResolveAsync(planner, uids);
        using (var publish = await planner.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/import/staging/batches/{batchId}/publish", new { idempotencyKey = "routing-seed" })))
        {
            Assert.Equal(HttpStatusCode.OK, publish.StatusCode);
        }

        var patientId = await FindPatientIdAsync(planner);
        var explorer = await GetJsonAsync(planner, $"{PatientsRoute}/{patientId}");
        var objects = explorer.RootElement.GetProperty("objects").EnumerateArray().ToList();
        var ct = objects.Single(item => item.GetProperty("kind").GetString() == "ImageSeries");
        var ctId = ct.GetProperty("objectId").GetGuid();
        var ctRevisionId = ct.GetProperty("latestRevisionId").GetGuid();
        var rtss = objects.Single(item => item.GetProperty("kind").GetString() == "StructureSet");
        var rtssId = rtss.GetProperty("objectId").GetGuid();
        var rtssRevisionId = rtss.GetProperty("latestRevisionId").GetGuid();

        // A current-schema plan (schema version marker present) so v1 can be approved; then a
        // newer draft v2 on top of it.
        Guid planId;
        Guid planV1;
        Guid planV2;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var graph = scope.ServiceProvider.GetRequiredService<ClinicalGraphService>();
            var revisions = scope.ServiceProvider.GetRequiredService<ClinicalRevisionService>();
            var actor = new ClinicalActor("routing-test@example.org", justification: "object routing test");
            planId = (await graph.RegisterObjectAsync(actor, patientId, ClinicalObjectKind.Plan, "Routing Plan", courseId: null)).ObjectId;
            var v1 = await revisions.CreateDraftAsync(actor, planId, new string('1', 64), [ClinicalTestHarness.SchemaMarker()]);
            planV1 = v1.RevisionId;
            await revisions.ApproveAsync(actor, planV1, "approved v1 for routing test");
            var v2 = await revisions.CreateDraftAsync(actor, planId, new string('f', 64), [ClinicalTestHarness.SchemaMarker()]);
            planV2 = v2.RevisionId;
        }

        var basePath = $"{PatientsRoute}/{patientId}/objects";

        // ---- Pinned deep link to the historical approved revision restores exactly v1. ----
        using (var pinned = await planner.GetAsync($"{basePath}/{planId}/revisions/{planV1}"))
        {
            Assert.Equal(HttpStatusCode.OK, pinned.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(pinned);
            var root = json.RootElement;
            Assert.Equal("exact", root.GetProperty("resolvedFrom").GetString());
            Assert.True(root.GetProperty("isHistorical").GetBoolean());
            Assert.Equal(planV1, root.GetProperty("requestedRevisionId").GetGuid());
            Assert.Equal(patientId, root.GetProperty("patient").GetProperty("patientId").GetGuid());

            var revision = root.GetProperty("revision");
            Assert.Equal(planV1, revision.GetProperty("revisionId").GetGuid());
            Assert.Equal(planId, revision.GetProperty("objectId").GetGuid());
            Assert.Equal(1, revision.GetProperty("revisionNo").GetInt32());
            Assert.Equal("approved", revision.GetProperty("status").GetString());
            Assert.Matches("^[0-9a-f]{64}$", revision.GetProperty("contentHash").GetString());
            Assert.False(string.IsNullOrWhiteSpace(revision.GetProperty("revisionToken").GetString()));
            Assert.Contains(revision.GetProperty("provenance").EnumerateArray(), entry =>
                entry.GetProperty("entryType").GetString() == "schema_version");

            // The object badges still describe the object's latest state (v2 draft, v1 approved).
            var objectView = root.GetProperty("object");
            Assert.Equal(planV2, objectView.GetProperty("latestRevisionId").GetGuid());
            Assert.Equal(2, objectView.GetProperty("latestRevisionNo").GetInt32());
            Assert.Equal("draft", objectView.GetProperty("approvalState").GetString());
            Assert.Equal(planV1, objectView.GetProperty("currentApprovedRevisionId").GetGuid());
            Assert.Equal(2, objectView.GetProperty("revisionCount").GetInt32());
            Assert.Equal("unknown", objectView.GetProperty("sourceKind").GetString());
        }

        // ---- Pinned latest revision and unpinned object route both resolve v2 as current. ----
        using (var pinnedLatest = await planner.GetAsync($"{basePath}/{planId}/revisions/{planV2}"))
        {
            Assert.Equal(HttpStatusCode.OK, pinnedLatest.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(pinnedLatest);
            var root = json.RootElement;
            Assert.Equal("exact", root.GetProperty("resolvedFrom").GetString());
            Assert.False(root.GetProperty("isHistorical").GetBoolean());
            Assert.Equal(planV2, root.GetProperty("revision").GetProperty("revisionId").GetGuid());
            Assert.Equal("draft", root.GetProperty("revision").GetProperty("status").GetString());
            Assert.Equal(new string('f', 64), root.GetProperty("revision").GetProperty("contentHash").GetString());
        }

        using (var latest = await planner.GetAsync($"{basePath}/{planId}"))
        {
            Assert.Equal(HttpStatusCode.OK, latest.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(latest);
            var root = json.RootElement;
            Assert.Equal("latest", root.GetProperty("resolvedFrom").GetString());
            Assert.False(root.GetProperty("isHistorical").GetBoolean());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, root.GetProperty("requestedRevisionId").ValueKind);
            Assert.Equal(planV2, root.GetProperty("revision").GetProperty("revisionId").GetGuid());
        }

        // ---- Image series deep link exposes its own revision, frame and warnings. ----
        using (var image = await planner.GetAsync($"{basePath}/{ctId}/revisions/{ctRevisionId}"))
        {
            Assert.Equal(HttpStatusCode.OK, image.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(image);
            var root = json.RootElement;
            Assert.Equal("ImageSeries", root.GetProperty("object").GetProperty("kind").GetString());
            Assert.Equal(uids.FrameUid, root.GetProperty("object").GetProperty("frameOfReferenceUid").GetString());
            Assert.Equal(ctRevisionId, root.GetProperty("revision").GetProperty("revisionId").GetGuid());
        }

        // ---- A deep link to an imported RTSS object carries its validated image-series relation. ----
        using (var rtssLink = await planner.GetAsync($"{basePath}/{rtssId}/revisions/{rtssRevisionId}"))
        {
            Assert.Equal(HttpStatusCode.OK, rtssLink.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(rtssLink);
            var root = json.RootElement;
            Assert.Equal("StructureSet", root.GetProperty("object").GetProperty("kind").GetString());
            Assert.Equal("folder", root.GetProperty("object").GetProperty("sourceKind").GetString());
            Assert.Contains(root.GetProperty("relations").EnumerateArray(), relation =>
                relation.GetProperty("relationType").GetString() == "ContourReferencesImageSeries"
                && relation.GetProperty("validationState").GetString() == "validated");
        }

        // ---- A revision that belongs to another object is refused, not re-targeted. ----
        using (var crossObject = await planner.GetAsync($"{basePath}/{planId}/revisions/{ctRevisionId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossObject.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(crossObject);
            Assert.Equal("not_found", json.RootElement.GetProperty("code").GetString());
            Assert.Contains("does not belong to object", json.RootElement.GetProperty("detail").GetString());
        }

        // ---- An object from another patient is refused under this patient's route. ----
        Guid otherPatientId;
        Guid otherObjectId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var identity = scope.ServiceProvider.GetRequiredService<PatientIdentityService>();
            var graph = scope.ServiceProvider.GetRequiredService<ClinicalGraphService>();
            var actor = new ClinicalActor("routing-seed@example.org", justification: "object routing test");
            otherPatientId = (await identity.RegisterPatientAsync(actor, "HOSP-B", "MRN-B")).PatientId!.Value;
            otherObjectId = (await graph.RegisterObjectAsync(actor, otherPatientId, ClinicalObjectKind.Dose, "Other patient dose")).ObjectId;
        }
        using (var crossPatient = await planner.GetAsync($"{PatientsRoute}/{patientId}/objects/{otherObjectId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossPatient.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(crossPatient);
            Assert.Equal("not_found", json.RootElement.GetProperty("code").GetString());
        }
        using (var otherPatientView = await planner.GetAsync($"{PatientsRoute}/{otherPatientId}/objects/{otherObjectId}"))
        {
            Assert.Equal(HttpStatusCode.OK, otherPatientView.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(otherPatientView);
            Assert.Equal("none", json.RootElement.GetProperty("resolvedFrom").GetString());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, json.RootElement.GetProperty("revision").ValueKind);
        }

        // ---- Unknown revision and unknown patient fail closed with not_found. ----
        using (var unknownRevision = await planner.GetAsync($"{basePath}/{planId}/revisions/{Guid.NewGuid()}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknownRevision.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(unknownRevision);
            Assert.Equal("not_found", json.RootElement.GetProperty("code").GetString());
        }
        using (var unknownPatient = await planner.GetAsync($"{PatientsRoute}/{Guid.NewGuid()}/objects/{planId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknownPatient.StatusCode);
        }
    }

    [Fact]
    public async Task Object_routes_require_authentication_and_clinical_read_permissions()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);

        var patientId = Guid.NewGuid();
        var objectId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        var routes = new[]
        {
            $"{PatientsRoute}/{patientId}/objects/{objectId}",
            $"{PatientsRoute}/{patientId}/objects/{objectId}/revisions/{revisionId}",
        };

        using var anonymous = factory.CreateClient();
        foreach (var route in routes)
        {
            using var unauthorized = await anonymous.GetAsync(route);
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        }

        // Admin has no patient.read/plan.read grant: refused before any data is read.
        using var admin = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "admin-routing", roles: ["admin"]));
        foreach (var route in routes)
        {
            using var forbidden = await admin.GetAsync(route);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(forbidden);
            Assert.Equal("forbidden", json.RootElement.GetProperty("code").GetString());
        }

        // Physician (patient.read + plan.read, no plan.edit) may resolve links; unknown ids are not found.
        using var physician = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "physician-routing", roles: ["physician"]));
        foreach (var route in routes)
        {
            using var missing = await physician.GetAsync(route);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
    }

    private static HttpClient PlannerClient(WebApplicationFactory<Program> factory) =>
        ClinicalTestHarness.CreateAuthenticatedClient(factory, TestAuthentication.CreateToken(subject: "planner-routing", roles: ["planner"]));

    private static async Task ApplyMigrationsAsync(WebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
    }

    private static async Task<Guid> StageAndResolveAsync(HttpClient client, TestUids uids)
    {
        var payloads = new (string Name, byte[] Bytes)[]
        {
            ("ct.dcm", SyntheticImportDicom.CreateImage(uids.StudyUid, uids.CtSeriesUid, uids.CtSopUid, uids.FrameUid, "CT")),
            ("rtss.dcm", SyntheticImportDicom.CreateRtss(uids.StudyUid, uids.RtssSeriesUid, uids.RtssSopUid, uids.CtSopUid)),
            ("plan.dcm", SyntheticImportDicom.CreateRtPlan(uids.StudyUid, uids.PlanSeriesUid, uids.PlanSopUid, uids.RtssSopUid)),
            ("dose.dcm", SyntheticImportDicom.CreateRtDose(uids.StudyUid, uids.DoseSeriesUid, uids.DoseSopUid, uids.PlanSopUid)),
        };
        using (var staged = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, "/api/v1/import/staging", new
            {
                sourceKind = "folder",
                sourceLabel = "routing test folder",
                instances = payloads.Select(payload => new
                {
                    sourceLocation = payload.Name,
                    contentBase64 = Convert.ToBase64String(payload.Bytes),
                }).ToArray(),
            })))
        {
            Assert.Equal(HttpStatusCode.OK, staged.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(staged);
            var batchId = json.RootElement.GetProperty("batchId").GetGuid();
            using var resolved = await client.SendAsync(ClinicalTestHarness.Json(
                HttpMethod.Post, $"/api/v1/import/staging/batches/{batchId}/resolution", null));
            Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
            return batchId;
        }
    }

    private static async Task<Guid> FindPatientIdAsync(HttpClient client)
    {
        using var list = await client.GetAsync(PatientsRoute);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var json = await ClinicalTestHarness.ReadJsonAsync(list);
        var patient = json.RootElement.EnumerateArray().Single(item =>
            item.GetProperty("displayName").GetString() == SyntheticImportDicom.PatientName);
        return patient.GetProperty("patientId").GetGuid();
    }

    private static async Task<System.Text.Json.JsonDocument> GetJsonAsync(HttpClient client, string route)
    {
        using var response = await client.GetAsync(route);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ClinicalTestHarness.ReadJsonAsync(response);
    }

    private sealed record TestUids(
        string StudyUid,
        string FrameUid,
        string CtSeriesUid,
        string CtSopUid,
        string RtssSeriesUid,
        string RtssSopUid,
        string PlanSeriesUid,
        string PlanSopUid,
        string DoseSeriesUid,
        string DoseSopUid)
    {
        public static TestUids New()
        {
            string Uid() => "1.2.826.0.1.3680043.10.555.8" + string.Concat(
                Guid.NewGuid().ToByteArray().Select(b => (b % 10).ToString()));
            return new TestUids(Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid());
        }
    }
}
