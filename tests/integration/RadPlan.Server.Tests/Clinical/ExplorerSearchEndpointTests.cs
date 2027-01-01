using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Server.Tests;

/// <summary>
/// Integration tests for explorer search and filters (F2.4 T2.4.4). Seeds two patients with the
/// same display name and birth date but different identifiers/studies, then verifies modality,
/// study date range, ROI/structure-set, plan, approval, source and identifier filters, combined
/// filter semantics, validation errors and authorization. Similar patients never merge.
/// </summary>
public sealed class ExplorerSearchEndpointTests
{
    private const string SearchRoute = "/api/v1/explorer/search";

    [Fact]
    public async Task Search_filters_and_keeps_similarly_named_patients_distinguishable()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        using var planner = PlannerClient(factory);

        // Patient A: published import (CT/RTSS/Plan/Dose, study 2024-03-01, source folder, draft).
        var uids = TestUids.New();
        var batchId = await StageAndResolveAsync(planner, uids);
        using (var publish = await planner.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/import/staging/batches/{batchId}/publish", new { idempotencyKey = "search-seed" })))
        {
            Assert.Equal(HttpStatusCode.OK, publish.StatusCode);
        }
        var list = await GetJsonAsync(planner, "/api/v1/explorer/patients");
        var patientA = list.RootElement.EnumerateArray()
            .Single(item => item.GetProperty("displayName").GetString() == SyntheticImportDicom.PatientName)
            .GetProperty("patientId").GetGuid();

        // Patient B: same name and birth date, different identifier, MR study 2024-06-15, named plan/RTSS.
        var actor = new ClinicalActor("search-seed@example.org", justification: "search test");
        // DICOM UIDs must be dot-separated digits with no leading zeros in any component.
        string NewUid() => "1.2.826.0.1.3680043.10.556." + string.Join(".", Enumerable.Range(0, 3).Select(_ =>
        {
            var bytes = Guid.NewGuid().ToByteArray();
            return (bytes[0] % 9 + 1).ToString() + string.Concat(bytes.Skip(1).Take(7).Select(b => (b % 10).ToString()));
        }));
        var studyBUid = NewUid();
        var seriesBUid = NewUid();
        var sopBUid = NewUid();
        Guid patientB, studyB, seriesB, planB, rtssB, approvedPlanRevision;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var identity = scope.ServiceProvider.GetRequiredService<PatientIdentityService>();
            var graph = scope.ServiceProvider.GetRequiredService<ClinicalGraphService>();
            var revisions = scope.ServiceProvider.GetRequiredService<ClinicalRevisionService>();
            patientB = (await identity.RegisterPatientAsync(actor, SyntheticImportDicom.PatientIssuer, "IMP-PID-0002")).PatientId!.Value;
            studyB = (await identity.CreateStudyAsync(
                actor,
                patientB,
                studyBUid,
                new DateTimeOffset(2024, 6, 15, 0, 0, 0, TimeSpan.Zero),
                "MR study B")).StudyId;
            seriesB = (await identity.CreateSeriesAsync(actor, studyB, seriesBUid, "MR", "1.2.3.777.B")).SeriesId;
            await graph.RegisterObjectAsync(
                actor,
                patientB,
                ClinicalObjectKind.ImageSeries,
                logicalName: "MR series B",
                dicomUid: seriesBUid);
            planB = (await graph.RegisterObjectAsync(actor, patientB, ClinicalObjectKind.Plan, logicalName: "Lung SBRT Plan B")).ObjectId;
            rtssB = (await graph.RegisterObjectAsync(actor, patientB, ClinicalObjectKind.StructureSet, logicalName: "PTV_Lung")).ObjectId;
            var draft = await revisions.CreateDraftAsync(actor, planB, new string('7', 64), [ClinicalTestHarness.SchemaMarker()]);
            approvedPlanRevision = draft.RevisionId;
            await revisions.ApproveAsync(actor, approvedPlanRevision, "approved plan B");

            // Demographics identical to patient A; identifier and internal patient ID stay distinct.
            await using var context = await scope.ServiceProvider
                .GetRequiredService<IDbContextFactory<RadPlanDbContext>>()
                .CreateDbContextAsync();
            var demographicsBatch = Guid.NewGuid();
            context.ImportBatches.Add(new ImportBatchRecord
            {
                BatchId = demographicsBatch,
                SourceKind = "folder",
                SourceLabel = "search demographics",
                Status = ImportBatchStatus.Published,
                CreatedByIdentity = actor.Identity,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
            });
            var importedStudy = await context.Studies.SingleAsync(row => row.StudyInstanceUid == uids.StudyUid);
            importedStudy.StudyDate = new DateTimeOffset(2024, 3, 1, 0, 0, 0, TimeSpan.Zero);
            context.StagedInstances.Add(new StagedInstanceRecord
            {
                StagedInstanceId = Guid.NewGuid(),
                BatchId = demographicsBatch,
                SourceKind = "folder",
                StudyInstanceUid = "1.2.826.0.1.3680043.10.557.1",
                SeriesInstanceUid = "1.2.826.0.1.3680043.10.557.2",
                SopInstanceUid = "1.2.826.0.1.3680043.10.557.3",
                PatientIdentifier = "IMP-PID-0002",
                PatientIdentifierIssuer = SyntheticImportDicom.PatientIssuer,
                PatientName = SyntheticImportDicom.PatientName,
                PatientBirthDate = SyntheticImportDicom.PatientBirthDate,
                PatientSex = SyntheticImportDicom.PatientSex,
                MatchedPatientId = patientB,
                ObjectState = StagedObjectState.Published,
                ChecksumSha256 = new string('e', 64),
                ByteLength = 10,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
            });
            await context.SaveChangesAsync();
        }

        // ---- Free-text query matches both similar patients without merging them. ----
        var queryHits = await SearchAsync(planner, "query=Doe");
        Assert.Equal(2, queryHits.Count);
        var hitA = queryHits.Single(item => item.GetProperty("patient").GetProperty("patientId").GetGuid() == patientA);
        var hitB = queryHits.Single(item => item.GetProperty("patient").GetProperty("patientId").GetGuid() == patientB);
        Assert.Equal(SyntheticImportDicom.PatientName, hitA.GetProperty("patient").GetProperty("displayName").GetString());
        Assert.Equal(SyntheticImportDicom.PatientName, hitB.GetProperty("patient").GetProperty("displayName").GetString());
        Assert.Equal(SyntheticImportDicom.PatientBirthDate, hitA.GetProperty("patient").GetProperty("birthDate").GetString());
        Assert.Equal(SyntheticImportDicom.PatientBirthDate, hitB.GetProperty("patient").GetProperty("birthDate").GetString());
        Assert.NotEqual(patientA, patientB);
        Assert.Contains(hitA.GetProperty("patient").GetProperty("identifiers").EnumerateArray(), item =>
            item.GetProperty("identifier").GetString() == SyntheticImportDicom.PatientIdentifier);
        Assert.Contains(hitB.GetProperty("patient").GetProperty("identifiers").EnumerateArray(), item =>
            item.GetProperty("identifier").GetString() == "IMP-PID-0002");
        Assert.Contains("query", hitA.GetProperty("matchReasons").EnumerateArray().Select(item => item.GetString()));
        Assert.Contains("query", hitB.GetProperty("matchReasons").EnumerateArray().Select(item => item.GetString()));

        // ---- Identifier filter selects exactly one of the similarly named patients. ----
        var identifierHits = await SearchAsync(planner, "identifier=IMP-PID-0002");
        var identifierHit = Assert.Single(identifierHits);
        Assert.Equal(patientB, identifierHit.GetProperty("patient").GetProperty("patientId").GetGuid());
        Assert.Contains("identifier", identifierHit.GetProperty("matchReasons").EnumerateArray().Select(item => item.GetString()));
        var identifierByIssuer = await SearchAsync(planner, $"identifier={Uri.EscapeDataString($"{SyntheticImportDicom.PatientIssuer} / {SyntheticImportDicom.PatientIdentifier}")}");
        Assert.Equal(patientA, Assert.Single(identifierByIssuer).GetProperty("patient").GetProperty("patientId").GetGuid());

        // ---- Modality filter. ----
        var mrHits = await SearchAsync(planner, "modality=MR");
        var mrHit = Assert.Single(mrHits);
        Assert.Equal(patientB, mrHit.GetProperty("patient").GetProperty("patientId").GetGuid());
        var mrSeries = Assert.Single(mrHit.GetProperty("matchedSeries").EnumerateArray());
        Assert.Equal(seriesB, mrSeries.GetProperty("seriesId").GetGuid());
        Assert.Equal(seriesBUid, mrSeries.GetProperty("seriesInstanceUid").GetString());
        var ctHits = await SearchAsync(planner, "modality=ct");
        var ctHit = Assert.Single(ctHits);
        Assert.Equal(patientA, ctHit.GetProperty("patient").GetProperty("patientId").GetGuid());
        Assert.All(ctHit.GetProperty("matchedSeries").EnumerateArray(), series =>
            Assert.Equal("CT", series.GetProperty("modality").GetString()));

        // ---- Study date range (inclusive). ----
        Assert.Equal(patientB, Assert.Single(await SearchAsync(planner, "studyFrom=2024-05-01")).GetProperty("patient").GetProperty("patientId").GetGuid());
        Assert.Equal(patientA, Assert.Single(await SearchAsync(planner, "studyTo=2024-03-31")).GetProperty("patient").GetProperty("patientId").GetGuid());
        var exactDay = Assert.Single(await SearchAsync(planner, "studyFrom=2024-03-01&studyTo=2024-03-01"));
        Assert.Equal(patientA, exactDay.GetProperty("patient").GetProperty("patientId").GetGuid());
        Assert.Empty(await SearchAsync(planner, "studyFrom=2024-04-01&studyTo=2024-05-01"));

        // ---- ROI/structure-set name and plan name filters. ----
        var roiHit = Assert.Single(await SearchAsync(planner, "roi=ptv"));
        Assert.Equal(patientB, roiHit.GetProperty("patient").GetProperty("patientId").GetGuid());
        var roiObject = Assert.Single(roiHit.GetProperty("matchedObjects").EnumerateArray());
        Assert.Equal(rtssB, roiObject.GetProperty("objectId").GetGuid());
        Assert.Equal("StructureSet", roiObject.GetProperty("kind").GetString());
        Assert.Equal("PTV_Lung", roiObject.GetProperty("logicalName").GetString());

        var planHit = Assert.Single(await SearchAsync(planner, "plan=sbrt"));
        Assert.Equal(patientB, planHit.GetProperty("patient").GetProperty("patientId").GetGuid());
        var planObject = Assert.Single(planHit.GetProperty("matchedObjects").EnumerateArray());
        Assert.Equal(planB, planObject.GetProperty("objectId").GetGuid());
        Assert.Equal("Plan", planObject.GetProperty("kind").GetString());
        Assert.Equal("approved", planObject.GetProperty("approvalState").GetString());
        Assert.Equal(approvedPlanRevision, planObject.GetProperty("currentApprovedRevisionId").GetGuid());
        Assert.Empty(await SearchAsync(planner, "plan=nonexistent"));

        // ---- Approval state and source filters. ----
        var approvedHits = await SearchAsync(planner, "approval=approved");
        var approvedHit = Assert.Single(approvedHits);
        Assert.Equal(patientB, approvedHit.GetProperty("patient").GetProperty("patientId").GetGuid());
        Assert.Single(approvedHit.GetProperty("matchedObjects").EnumerateArray());
        var draftHits = await SearchAsync(planner, "approval=draft");
        var draftHit = Assert.Single(draftHits);
        Assert.Equal(patientA, draftHit.GetProperty("patient").GetProperty("patientId").GetGuid());
        Assert.Equal(4, draftHit.GetProperty("matchedObjects").GetArrayLength());
        var noneHits = await SearchAsync(planner, "approval=none");
        var noneHit = Assert.Single(noneHits);
        Assert.Equal(patientB, noneHit.GetProperty("patient").GetProperty("patientId").GetGuid());
        Assert.Equal(2, noneHit.GetProperty("matchedObjects").GetArrayLength());

        var folderHits = await SearchAsync(planner, "source=folder");
        var folderHit = Assert.Single(folderHits);
        Assert.Equal(patientA, folderHit.GetProperty("patient").GetProperty("patientId").GetGuid());
        var unknownSourceHit = Assert.Single(await SearchAsync(planner, "source=unknown"));
        Assert.Equal(patientB, unknownSourceHit.GetProperty("patient").GetProperty("patientId").GetGuid());
        Assert.Contains("source", unknownSourceHit.GetProperty("matchReasons").EnumerateArray().Select(item => item.GetString()));

        // ---- Combined filters AND across categories; non-matching combinations return empty. ----
        var combined = Assert.Single(await SearchAsync(planner, "modality=MR&approval=approved"));
        Assert.Equal(patientB, combined.GetProperty("patient").GetProperty("patientId").GetGuid());
        var combinedReasons = combined.GetProperty("matchReasons").EnumerateArray().Select(item => item.GetString()).ToList();
        Assert.Contains("modality", combinedReasons);
        Assert.Contains("approval", combinedReasons);
        Assert.Single(combined.GetProperty("matchedSeries").EnumerateArray());
        Assert.Single(combined.GetProperty("matchedObjects").EnumerateArray());
        Assert.Empty(await SearchAsync(planner, "modality=CT&approval=approved"));
        Assert.Empty(await SearchAsync(planner, "query=NoSuchPatient"));
    }

    [Fact]
    public async Task Search_validates_filters_and_requires_authentication_and_patient_read()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);

        using var anonymous = factory.CreateClient();
        using (var unauthorized = await anonymous.GetAsync($"{SearchRoute}?query=Doe"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        }

        using var admin = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "admin-search", roles: ["admin"]));
        using (var forbidden = await admin.GetAsync($"{SearchRoute}?query=Doe"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(forbidden);
            Assert.Equal("forbidden", json.RootElement.GetProperty("code").GetString());
        }

        using var physician = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "physician-search", roles: ["physician"]));
        using (var ok = await physician.GetAsync($"{SearchRoute}?query=Doe"))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(ok);
            Assert.Equal(0, json.RootElement.GetProperty("results").GetArrayLength());
        }

        foreach (var (queryString, field) in new[]
        {
            ("", "filters"),
            ("studyFrom=2024-13-40", "studyFrom"),
            ("studyTo=not-a-date", "studyTo"),
            ("studyFrom=2024-06-01&studyTo=2024-03-01", "studyFrom"),
            ("approval=final", "approval"),
        })
        {
            using var bad = await physician.GetAsync(string.IsNullOrEmpty(queryString) ? SearchRoute : $"{SearchRoute}?{queryString}");
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(bad);
            Assert.Equal("validation_failed", json.RootElement.GetProperty("code").GetString());
            Assert.True(json.RootElement.GetProperty("errors").TryGetProperty(field, out _));
        }
    }

    private static HttpClient PlannerClient(WebApplicationFactory<Program> factory) =>
        ClinicalTestHarness.CreateAuthenticatedClient(factory, TestAuthentication.CreateToken(subject: "planner-search", roles: ["planner"]));

    private static async Task ApplyMigrationsAsync(WebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
    }

    private static async Task<List<JsonElement>> SearchAsync(HttpClient client, string queryString)
    {
        using var response = await client.GetAsync($"{SearchRoute}?{queryString}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await ClinicalTestHarness.ReadJsonAsync(response);
        return json.RootElement.GetProperty("results").EnumerateArray().Select(item => item.Clone()).ToList();
    }

    private static async Task<JsonDocument> GetJsonAsync(HttpClient client, string route)
    {
        using var response = await client.GetAsync(route);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ClinicalTestHarness.ReadJsonAsync(response);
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
        using var staged = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, "/api/v1/import/staging", new
            {
                sourceKind = "folder",
                sourceLabel = "search test folder",
                instances = payloads.Select(payload => new
                {
                    sourceLocation = payload.Name,
                    contentBase64 = Convert.ToBase64String(payload.Bytes),
                }).ToArray(),
            }));
        Assert.Equal(HttpStatusCode.OK, staged.StatusCode);
        using var json = await ClinicalTestHarness.ReadJsonAsync(staged);
        var batchId = json.RootElement.GetProperty("batchId").GetGuid();
        using var resolved = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/import/staging/batches/{batchId}/resolution", null));
        Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
        return batchId;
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
            string Uid() => "1.2.826.0.1.3680043.10.555.9" + string.Concat(
                Guid.NewGuid().ToByteArray().Select(b => (b % 10).ToString()));
            return new TestUids(Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid(), Uid());
        }
    }
}
