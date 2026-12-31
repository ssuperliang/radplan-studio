using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Server.Tests;

/// <summary>
/// Integration tests for the staged import pipeline API (F2.2 T2.2.4). Covers the acceptance red
/// line — incomplete references stay flagged and non-releasable (409 import_publish_refused,
/// nothing mutated) — plus UID collisions (flagged conflicting, never overwritten), ambiguous
/// identity (quarantined, never merged), and the complete path: CT series + RTSS + plan + dose
/// published atomically with revisions and DICOM provenance persisted. PostgreSQL required;
/// skips without <c>RADPLAN_TEST_POSTGRES</c> (CI always sets it).
/// </summary>
public sealed class ImportEndpointTests
{
    private const string PatientIdentityNote = "import test identity";

    // ---- Permission gates. ----

    [Fact]
    public async Task Import_endpoints_require_authentication()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        using var client = factory.CreateClient();

        using var unauthorized = await client.GetAsync($"/api/v1/import/staging/batches/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(unauthorized))
        {
            Assert.Equal("unauthorized", json.RootElement.GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task Staging_requires_the_plan_import_permission()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);

        // The physician role has no plan.import grant: staging is refused before any handler runs.
        using var physician = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "physician-imp", roles: ["physician"]));
        using var refused = await physician.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, "/api/v1/import/staging", StageBody([])));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(refused))
        {
            Assert.Equal("forbidden", json.RootElement.GetProperty("code").GetString());
        }
    }

    // ---- Transport-level validation vs quarantine. ----

    [Fact]
    public async Task Transport_level_payloads_are_validated_but_malformed_dicom_is_quarantined()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        using var client = PlannerClient(factory);

        using var unknownKind = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, "/api/v1/import/staging",
            new { sourceKind = "floppy", instances = Array.Empty<object>() }));
        Assert.Equal(HttpStatusCode.BadRequest, unknownKind.StatusCode);

        using var badBase64 = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, "/api/v1/import/staging",
            new { sourceKind = "folder", instances = new[] { new { sourceLocation = "x.dcm", contentBase64 = "%%%not-base64%%%" } } }));
        Assert.Equal(HttpStatusCode.BadRequest, badBase64.StatusCode);

        // Garbage bytes are NOT a 400: the parser quarantines them with a structured diagnostic.
        using var staged = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, "/api/v1/import/staging", StageBody([("junk.dcm", "definitely-not-dicom"u8.ToArray())])));
        Assert.Equal(HttpStatusCode.OK, staged.StatusCode);
        using var json = await ClinicalTestHarness.ReadJsonAsync(staged);
        var batchId = json.RootElement.GetProperty("batchId").GetGuid();
        Assert.Equal(1, json.RootElement.GetProperty("staged").GetInt32());

        var batch = await GetBatchAsync(client, batchId);
        var instance = batch.GetProperty("instances").EnumerateArray().Single();
        Assert.Equal("quarantined", instance.GetProperty("objectState").GetString());
        Assert.Contains("dicom.parse_failed", instance.GetProperty("diagnostics").EnumerateArray().Select(d => d.GetString() ?? string.Empty).First());
    }

    // ---- Complete path: atomic publish with revisions + provenance persisted. ----

    [Fact]
    public async Task Complete_batch_publishes_atomically_and_persists_revisions_with_dicom_provenance()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        using var client = PlannerClient(factory);

        var uids = TestUids.New();
        var payloads = CompleteBatchPayloads(uids);
        var batchId = await StageAsync(client, payloads);
        await ResolveAsync(client, batchId);

        var batch = await GetBatchAsync(client, batchId);
        Assert.Equal("ready", batch.GetProperty("status").GetString());
        Assert.Equal(4, batch.GetProperty("complete").GetInt32());

        using var preview = await client.GetAsync($"/api/v1/import/staging/batches/{batchId}/preview");
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        using var previewJson = await ClinicalTestHarness.ReadJsonAsync(preview);
        Assert.True(previewJson.RootElement.GetProperty("publishable").GetBoolean());

        using var publish = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/import/staging/batches/{batchId}/publish",
            new { idempotencyKey = "publish-run-1" }));
        Assert.Equal(HttpStatusCode.OK, publish.StatusCode);
        using var publishJson = await ClinicalTestHarness.ReadJsonAsync(publish);
        Assert.True(publishJson.RootElement.GetProperty("published").GetBoolean());
        var objects = publishJson.RootElement.GetProperty("objects").EnumerateArray().ToList();
        Assert.Equal(4, objects.Count); // one ImageSeries object + RTSS + plan + dose
        Assert.Contains(objects, o => o.GetProperty("kind").GetString() == "ImageSeries");
        Assert.Contains(objects, o => o.GetProperty("kind").GetString() == "StructureSet");
        Assert.Contains(objects, o => o.GetProperty("kind").GetString() == "Plan");
        Assert.Contains(objects, o => o.GetProperty("kind").GetString() == "Dose");
        Assert.All(objects, o => Assert.NotEmpty(o.GetProperty("revisionToken").GetString() ?? string.Empty));

        // Revisions and DICOM provenance are persisted in the canonical graph.
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<RadPlanDbContext>();
        var objectKinds = await context.ClinicalObjects
            .Where(record => uids.AllUids.Contains(record.DicomUid) || record.DicomUid == uids.ImageSeriesUid)
            .Select(record => record.Kind)
            .ToListAsync();
        Assert.Equal(4, objectKinds.Count);
        var provenanceCount = await context.RevisionProvenance
            .Where(entry => entry.EntryType == ClinicalProvenanceEntryType.DicomInstance)
            .CountAsync();
        Assert.True(provenanceCount >= 4, "each published object must record DICOM instance provenance");
        var batchRecord = await context.ImportBatches.Include(b => b.Instances).SingleAsync(b => b.BatchId == batchId);
        Assert.Equal(ImportBatchStatus.Published, batchRecord.Status);
        Assert.Equal("publish-run-1", batchRecord.PublishIdempotencyKey);
        Assert.All(batchRecord.Instances, instance => Assert.Equal(StagedObjectState.Published, instance.ObjectState));

        // Idempotent replay: the same key returns the same result without a second publish.
        using var replay = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/import/staging/batches/{batchId}/publish",
            new { idempotencyKey = "publish-run-1" }));
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using var replayJson = await ClinicalTestHarness.ReadJsonAsync(replay);
        Assert.True(replayJson.RootElement.GetProperty("replayed").GetBoolean());
        Assert.Equal(objects.Count, replayJson.RootElement.GetProperty("objects").GetArrayLength());
    }

    // ---- Red line: unresolved references are flagged and non-releasable. ----

    [Fact]
    public async Task Unresolved_references_stay_flagged_and_publish_is_refused_without_any_mutation()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        using var client = PlannerClient(factory);

        var uids = TestUids.New();
        // A dose whose plan was never staged: reference resolution fails closed.
        var payloads = new List<(string Name, byte[] Bytes)>
        {
            ("dose.dcm", SyntheticImportDicom.CreateRtDose(uids.StudyUid, uids.DoseSeriesUid, uids.DoseSopUid, uids.PlanSopUid)),
        };
        var batchId = await StageAsync(client, payloads);
        await ResolveAsync(client, batchId);

        var batch = await GetBatchAsync(client, batchId);
        Assert.Equal("blocked", batch.GetProperty("status").GetString());
        var instance = batch.GetProperty("instances").EnumerateArray().Single();
        Assert.Equal("unresolved", instance.GetProperty("objectState").GetString());
        Assert.Contains(
            instance.GetProperty("diagnostics").EnumerateArray().Select(d => d.GetString() ?? string.Empty),
            diagnostic => diagnostic.StartsWith("import.unresolved_plan_reference", StringComparison.Ordinal));

        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<RadPlanDbContext>();
        var objectsBefore = await context.ClinicalObjects.CountAsync();

        using var publish = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/import/staging/batches/{batchId}/publish", new { idempotencyKey = "refused-run" }));
        Assert.Equal(HttpStatusCode.Conflict, publish.StatusCode);
        using var json = await ClinicalTestHarness.ReadJsonAsync(publish);
        Assert.Equal("import_publish_refused", json.RootElement.GetProperty("code").GetString());
        var refusals = json.RootElement.GetProperty("refusals").EnumerateArray().ToList();
        Assert.Single(refusals);
        Assert.Equal("unresolved", refusals[0].GetProperty("objectState").GetString());

        // Nothing mutated: the red line holds.
        var objectsAfter = await context.ClinicalObjects.CountAsync();
        Assert.Equal(objectsBefore, objectsAfter);
        var refusedBatch = await GetBatchAsync(client, batchId);
        Assert.Equal("blocked", refusedBatch.GetProperty("status").GetString());
        Assert.Equal("unresolved", refusedBatch.GetProperty("instances").EnumerateArray().Single().GetProperty("objectState").GetString());
    }

    // ---- Red line: UID collisions are flagged, never silently overwritten. ----

    [Fact]
    public async Task Uid_collision_is_flagged_conflicting_and_the_original_is_never_overwritten()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        using var client = PlannerClient(factory);

        var uids = TestUids.New();
        var original = SyntheticImportDicom.CreateRtPlan(uids.StudyUid, uids.PlanSeriesUid, uids.PlanSopUid, uids.RtssSopUid);
        var variant = SyntheticImportDicom.CreateRtPlanVariant(uids.StudyUid, uids.PlanSeriesUid, uids.PlanSopUid, uids.RtssSopUid);

        var batchId = await StageAsync(client, [("original.dcm", original), ("variant.dcm", variant)]);
        using var stagedJson = await ClinicalTestHarness.ReadJsonAsync(
            await client.GetAsync($"/api/v1/import/staging/batches/{batchId}"));
        Assert.Equal(1, stagedJson.RootElement.GetProperty("conflicting").GetInt32());
        Assert.Equal(2, stagedJson.RootElement.GetProperty("total").GetInt32());

        // Resolution keeps the flagged state: collisions are never silently re-evaluated.
        await ResolveAsync(client, batchId);
        var batch = await GetBatchAsync(client, batchId);
        var conflicting = batch.GetProperty("instances").EnumerateArray()
            .Single(instance => instance.GetProperty("objectState").GetString() == "conflicting");
        Assert.Contains(
            conflicting.GetProperty("diagnostics").EnumerateArray().Select(d => d.GetString() ?? string.Empty),
            diagnostic => diagnostic.StartsWith("import.uid_collision", StringComparison.Ordinal));
        Assert.Equal("blocked", batch.GetProperty("status").GetString());

        using var publish = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/import/staging/batches/{batchId}/publish", new { }));
        Assert.Equal(HttpStatusCode.Conflict, publish.StatusCode);
        using var json = await ClinicalTestHarness.ReadJsonAsync(publish);
        Assert.Equal("import_publish_refused", json.RootElement.GetProperty("code").GetString());
    }

    // ---- Red line: ambiguous identity is quarantined, never merged. ----

    [Fact]
    public async Task Ambiguous_patient_identity_is_quarantined_and_refuses_publish()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        using var client = PlannerClient(factory);

        // Two patients bound to the same issuer-qualified identifier → the identity is ambiguous.
        await using var seedScope = factory.Services.CreateAsyncScope();
        var identity = seedScope.ServiceProvider.GetRequiredService<PatientIdentityService>();
        var seedActor = new ClinicalActor("seed@example.org", justification: PatientIdentityNote);
        var first = (await identity.RegisterPatientAsync(seedActor, SyntheticImportDicom.PatientIssuer, SyntheticImportDicom.PatientIdentifier)).PatientId!.Value;
        var second = (await identity.RegisterPatientAsync(seedActor, SyntheticImportDicom.PatientIssuer, $"IMP-PID-0002-{Guid.NewGuid():N}"[..20])).PatientId!.Value;
        var attachment = await identity.AttachIdentifierAsync(seedActor, second, SyntheticImportDicom.PatientIssuer, SyntheticImportDicom.PatientIdentifier);
        Assert.Equal(IdentifierAttachmentOutcome.ConflictRecorded, attachment.Outcome);

        var uids = TestUids.New();
        var batchId = await StageAsync(client, [("ct.dcm", SyntheticImportDicom.CreateImage(uids.StudyUid, uids.ImageSeriesUid, uids.CtSopUid, uids.FrameOfReferenceUid))]);
        await ResolveAsync(client, batchId);

        var batch = await GetBatchAsync(client, batchId);
        var instance = batch.GetProperty("instances").EnumerateArray().Single();
        Assert.Equal("quarantined", instance.GetProperty("objectState").GetString());
        Assert.Contains(
            instance.GetProperty("diagnostics").EnumerateArray().Select(d => d.GetString() ?? string.Empty),
            diagnostic => diagnostic.StartsWith("import.identity_ambiguous", StringComparison.Ordinal));
        Assert.Equal("blocked", batch.GetProperty("status").GetString());

        using var publish = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/import/staging/batches/{batchId}/publish", new { }));
        Assert.Equal(HttpStatusCode.Conflict, publish.StatusCode);
        using var json = await ClinicalTestHarness.ReadJsonAsync(publish);
        Assert.Equal("import_publish_refused", json.RootElement.GetProperty("code").GetString());
    }

    // ---- Status/progress data for the import UI (T2.2.5), PHI-free. ----

    [Fact]
    public async Task Batch_status_view_reports_progress_data_and_never_leaks_phi()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        using var client = PlannerClient(factory);

        var uids = TestUids.New();
        var batchId = await StageAsync(client, CompleteBatchPayloads(uids));
        await ResolveAsync(client, batchId);

        using var list = await client.GetAsync("/api/v1/import/staging/batches?limit=10");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var listJson = await ClinicalTestHarness.ReadJsonAsync(list);
        Assert.Contains(listJson.RootElement.EnumerateArray(), batch => batch.GetProperty("batchId").GetGuid() == batchId);

        var batch = await GetBatchAsync(client, batchId);
        Assert.Equal(4, batch.GetProperty("total").GetInt32());
        Assert.Equal("ready", batch.GetProperty("status").GetString());
        Assert.NotEmpty(batch.GetProperty("instances").EnumerateArray());
        Assert.All(
            batch.GetProperty("instances").EnumerateArray(),
            instance => Assert.True(instance.TryGetProperty("sopInstanceUid", out _)));

        // PHI red line: the status payload never contains patient demographics.
        Assert.DoesNotContain(SyntheticImportDicom.PatientName, batch.GetRawText());
        Assert.DoesNotContain(SyntheticImportDicom.PatientIdentifier, batch.GetRawText());
    }

    // ---- Helpers. ----

    private static HttpClient PlannerClient(WebApplicationFactory<Program> factory) =>
        ClinicalTestHarness.CreateAuthenticatedClient(factory, TestAuthentication.CreateToken(subject: "planner-imp", roles: ["planner"]));

    private static async Task ApplyMigrationsAsync(WebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
    }

    private static object StageBody(IReadOnlyList<(string Name, byte[] Bytes)> payloads, string sourceKind = "folder") => new
    {
        sourceKind,
        sourceLabel = "integration test folder",
        instances = payloads.Select(payload => new
        {
            sourceLocation = payload.Name,
            contentBase64 = Convert.ToBase64String(payload.Bytes),
        }).ToArray(),
    };

    private static async Task<Guid> StageAsync(HttpClient client, IReadOnlyList<(string Name, byte[] Bytes)> payloads)
    {
        using var response = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, "/api/v1/import/staging", StageBody(payloads)));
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

    private static async Task<JsonElement> GetBatchAsync(HttpClient client, Guid batchId)
    {
        using var response = await client.GetAsync($"/api/v1/import/staging/batches/{batchId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await ClinicalTestHarness.ReadJsonAsync(response);
        return json.RootElement.Clone();
    }

    private static List<(string Name, byte[] Bytes)> CompleteBatchPayloads(TestUids uids) =>
    [
        ("ct.dcm", SyntheticImportDicom.CreateImage(uids.StudyUid, uids.ImageSeriesUid, uids.CtSopUid, uids.FrameOfReferenceUid)),
        ("rtss.dcm", SyntheticImportDicom.CreateRtss(uids.StudyUid, uids.RtssSeriesUid, uids.RtssSopUid, uids.CtSopUid)),
        ("plan.dcm", SyntheticImportDicom.CreateRtPlan(uids.StudyUid, uids.PlanSeriesUid, uids.PlanSopUid, uids.RtssSopUid)),
        ("dose.dcm", SyntheticImportDicom.CreateRtDose(uids.StudyUid, uids.DoseSeriesUid, uids.DoseSopUid, uids.PlanSopUid)),
    ];

    /// <summary>Deterministic-per-test DICOM UID set.</summary>
    private sealed record TestUids(
        string StudyUid,
        string ImageSeriesUid,
        string RtssSeriesUid,
        string PlanSeriesUid,
        string DoseSeriesUid,
        string FrameOfReferenceUid,
        string CtSopUid,
        string RtssSopUid,
        string PlanSopUid,
        string DoseSopUid)
    {
        public string[] AllUids { get; } = [CtSopUid, RtssSopUid, PlanSopUid, DoseSopUid];

        public static TestUids New()
        {
            // DICOM UI VR accepts digits and dots only: derive a numeric segment from a fresh GUID.
            string Uid() => "1.2.826.0.1.3680043.10.555.9" + string.Concat(
                Guid.NewGuid().ToByteArray().Select(b => (b % 10).ToString()));
            return new TestUids(
                Uid(), Uid(), Uid(), Uid(), Uid(),
                Uid(), Uid(), Uid(), Uid(), Uid());
        }
    }
}
