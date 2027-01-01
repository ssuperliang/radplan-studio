using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Server.Tests;

/// <summary>
/// Integration tests for the patient/course explorer endpoints (F2.4 T2.4.1). Seeds a published
/// multi-series import (two CT series, two RTSS, two plans and one dose) through the real staging
/// pipeline and asserts every object is reachable without re-import, relation/approval badges are
/// projected and authorization is enforced by the server.
/// </summary>
public sealed class ExplorerEndpointTests
{
    private const string PatientsRoute = "/api/v1/explorer/patients";

    [Fact]
    public async Task Explorer_lists_patients_and_exposes_every_published_object_with_badges()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        using var planner = PlannerClient(factory);

        var uids = TestUids.New();
        var payloads = new List<(string Name, byte[] Bytes)>
        {
            ("ct-a.dcm", SyntheticImportDicom.CreateImage(uids.StudyUid, uids.SeriesAUid, uids.CtASopUid, uids.FrameUid, "CT A")),
            ("rtss-a.dcm", SyntheticImportDicom.CreateRtss(uids.StudyUid, uids.RtssASeriesUid, uids.RtssASopUid, uids.CtASopUid)),
            ("plan-a.dcm", SyntheticImportDicom.CreateRtPlan(uids.StudyUid, uids.PlanASeriesUid, uids.PlanASopUid, uids.RtssASopUid)),
            ("dose-a.dcm", SyntheticImportDicom.CreateRtDose(uids.StudyUid, uids.DoseASeriesUid, uids.DoseASopUid, uids.PlanASopUid)),
            ("ct-b.dcm", SyntheticImportDicom.CreateImage(uids.StudyUid, uids.SeriesBUid, uids.CtBSopUid, uids.FrameUid, "CT B")),
            ("rtss-b.dcm", SyntheticImportDicom.CreateRtss(uids.StudyUid, uids.RtssBSeriesUid, uids.RtssBSopUid, uids.CtBSopUid)),
            ("plan-b.dcm", SyntheticImportDicom.CreateRtPlan(uids.StudyUid, uids.PlanBSeriesUid, uids.PlanBSopUid, uids.RtssBSopUid)),
        };

        var batchId = await StageAsync(planner, payloads);
        await ResolveAsync(planner, batchId);
        using (var publish = await planner.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/import/staging/batches/{batchId}/publish", new { idempotencyKey = "explorer-seed" })))
        {
            Assert.Equal(HttpStatusCode.OK, publish.StatusCode);
        }

        // ---- Patient list: display name from staged data, identifiers preserved. ----
        using (var list = await planner.GetAsync(PatientsRoute))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(list);
            var patient = Assert.Single(json.RootElement.EnumerateArray(), item =>
                item.GetProperty("displayName").GetString() == SyntheticImportDicom.PatientName);
            Assert.Contains(patient.GetProperty("identifiers").EnumerateArray(), identifier =>
                identifier.GetProperty("issuer").GetString() == SyntheticImportDicom.PatientIssuer
                && identifier.GetProperty("identifier").GetString() == SyntheticImportDicom.PatientIdentifier);
            var patientId = patient.GetProperty("patientId").GetGuid();

            // ---- Explorer projection. ----
            using var explorer = await planner.GetAsync($"{PatientsRoute}/{patientId}");
            Assert.Equal(HttpStatusCode.OK, explorer.StatusCode);
            using var view = await ClinicalTestHarness.ReadJsonAsync(explorer);
            var root = view.RootElement;

            var study = Assert.Single(root.GetProperty("studies").EnumerateArray());
            var series = study.GetProperty("series").EnumerateArray().ToList();
            Assert.True(series.Count >= 2);
            Assert.Contains(series, item => item.GetProperty("modality").GetString() == "CT");
            Assert.Contains(series, item => item.GetProperty("modality").GetString() == "RTSTRUCT");
            Assert.Contains(series, item => item.GetProperty("modality").GetString() == "RTPLAN");
            Assert.Contains(series, item => item.GetProperty("modality").GetString() == "RTDOSE");
            Assert.All(series.Where(item => item.GetProperty("modality").GetString() == "CT"), item =>
                Assert.Equal(uids.FrameUid, item.GetProperty("frameOfReferenceUid").GetString()));

            var objects = root.GetProperty("objects").EnumerateArray().ToList();
            var byId = objects.ToDictionary(item => item.GetProperty("objectId").GetGuid());
            Assert.Equal(7, objects.Count);
            Assert.Equal(2, objects.Count(item => item.GetProperty("kind").GetString() == "ImageSeries"));
            Assert.Equal(2, objects.Count(item => item.GetProperty("kind").GetString() == "StructureSet"));
            Assert.Equal(2, objects.Count(item => item.GetProperty("kind").GetString() == "Plan"));
            Assert.Equal(1, objects.Count(item => item.GetProperty("kind").GetString() == "Dose"));
            Assert.All(objects, item =>
            {
                Assert.Equal("draft", item.GetProperty("approvalState").GetString());
                Assert.Equal("folder", item.GetProperty("sourceKind").GetString());
                Assert.Equal(1, item.GetProperty("revisionCount").GetInt32());
                Assert.Equal(JsonValueKind.Null, item.GetProperty("currentApprovedRevisionId").ValueKind);
            });

            // Every object is reachable without re-import: series anchors or the unfiled list.
            var reachable = series.SelectMany(item => item.GetProperty("objectIds").EnumerateArray().Select(id => id.GetGuid()))
                .Concat(root.GetProperty("unfiledObjectIds").EnumerateArray().Select(id => id.GetGuid()))
                .ToHashSet();
            Assert.All(byId.Keys, id => Assert.Contains(id, reachable));

            var relations = root.GetProperty("relations").EnumerateArray().ToList();
            Assert.Contains(relations, row => row.GetProperty("relationType").GetString() == "ContourReferencesImageSeries"
                && row.GetProperty("validationState").GetString() == "validated");
            Assert.Contains(relations, row => row.GetProperty("relationType").GetString() == "PlanUsesStructureSet");
            var doseRelation = Assert.Single(relations, row => row.GetProperty("relationType").GetString() == "DoseForPlan");
            Assert.Equal("validated", doseRelation.GetProperty("validationState").GetString());

            // ---- Approval badge reflects the latest revision after a new approved draft. ----
            var planA = objects.Single(item => item.GetProperty("kind").GetString() == "Plan"
                && item.GetProperty("dicomUid").GetString() == uids.PlanASopUid);
            var planAId = planA.GetProperty("objectId").GetGuid();
            Guid approvedRevisionId;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var revisions = scope.ServiceProvider.GetRequiredService<ClinicalRevisionService>();
                var actor = new ClinicalActor("seed-physician@example.org", justification: "explorer test approval");
                var draft = await revisions.CreateDraftAsync(
                    actor, planAId, new string('e', 64), [ClinicalTestHarness.SchemaMarker()]);
                approvedRevisionId = draft.RevisionId;
                await revisions.ApproveAsync(actor, draft.RevisionId, "approved for explorer badge test");
            }

            using var refreshed = await planner.GetAsync($"{PatientsRoute}/{patientId}");
            Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
            using var refreshedJson = await ClinicalTestHarness.ReadJsonAsync(refreshed);
            var approvedPlan = refreshedJson.RootElement.GetProperty("objects").EnumerateArray()
                .Single(item => item.GetProperty("objectId").GetGuid() == planAId);
            Assert.Equal("approved", approvedPlan.GetProperty("approvalState").GetString());
            Assert.Equal(approvedRevisionId, approvedPlan.GetProperty("latestRevisionId").GetGuid());
            Assert.Equal(approvedRevisionId, approvedPlan.GetProperty("currentApprovedRevisionId").GetGuid());
            Assert.Equal(2, approvedPlan.GetProperty("revisionCount").GetInt32());
        }
    }

    [Fact]
    public async Task Explorer_requires_authentication_and_patient_read_permission()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);

        using var anonymous = factory.CreateClient();
        using (var unauthorized = await anonymous.GetAsync(PatientsRoute))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        }

        // Admin has no patient.read grant: explorer endpoints are refused before any data is read.
        using var admin = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "admin-explorer", roles: ["admin"]));
        using (var forbidden = await admin.GetAsync(PatientsRoute))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(forbidden);
            Assert.Equal("forbidden", json.RootElement.GetProperty("code").GetString());
        }

        // Physician (patient.read, no plan.edit) may read the explorer.
        using var physician = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "physician-explorer", roles: ["physician"]));
        using (var ok = await physician.GetAsync(PatientsRoute))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        using (var missing = await physician.GetAsync($"{PatientsRoute}/{Guid.NewGuid()}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(missing);
            Assert.Equal("not_found", json.RootElement.GetProperty("code").GetString());
        }
    }

    private static HttpClient PlannerClient(WebApplicationFactory<Program> factory) =>
        ClinicalTestHarness.CreateAuthenticatedClient(factory, TestAuthentication.CreateToken(subject: "planner-explorer", roles: ["planner"]));

    private static async Task ApplyMigrationsAsync(WebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
    }

    private static async Task<Guid> StageAsync(HttpClient client, IReadOnlyList<(string Name, byte[] Bytes)> payloads)
    {
        using var response = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, "/api/v1/import/staging", new
            {
                sourceKind = "folder",
                sourceLabel = "explorer test folder",
                instances = payloads.Select(payload => new
                {
                    sourceLocation = payload.Name,
                    contentBase64 = Convert.ToBase64String(payload.Bytes),
                }).ToArray(),
            }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await ClinicalTestHarness.ReadJsonAsync(response);
        return json.RootElement.GetProperty("batchId").GetGuid();
    }

    private static async Task ResolveAsync(HttpClient client, Guid batchId)
    {
        using var response = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/import/staging/batches/{batchId}/resolution", null));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private sealed record TestUids(
        string StudyUid,
        string SeriesAUid,
        string SeriesBUid,
        string RtssASeriesUid,
        string PlanASeriesUid,
        string DoseASeriesUid,
        string RtssBSeriesUid,
        string PlanBSeriesUid,
        string FrameUid,
        string CtASopUid,
        string CtBSopUid,
        string RtssASopUid,
        string PlanASopUid,
        string DoseASopUid,
        string RtssBSopUid,
        string PlanBSopUid)
    {
        public static TestUids New()
        {
            string Uid() => "1.2.826.0.1.3680043.10.555.7" + string.Concat(
                Guid.NewGuid().ToByteArray().Select(b => (b % 10).ToString()));
            return new TestUids(Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid());
        }
    }
}
