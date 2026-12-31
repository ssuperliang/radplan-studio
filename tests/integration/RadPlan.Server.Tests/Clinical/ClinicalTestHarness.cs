using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence.Clinical;
using RadPlan.Persistence;

namespace RadPlan.Server.Tests;

/// <summary>
/// Seeding and HTTP helpers for the clinical revision/lease endpoint tests (F2.1 T2.1.5):
/// seeds patient → object → draft revision through the persistence services and issues bearer
/// tokens for the separation-of-duties roles (planner edits, physician approves).
/// </summary>
internal static class ClinicalTestHarness
{
    public const string ContentHashV1 = "1111111111111111111111111111111111111111111111111111111111111111";
    public const string ContentHashV2 = "2222222222222222222222222222222222222222222222222222222222222222";

    public const string PlannerOneSubject = "planner-1";
    public const string PlannerTwoSubject = "planner-2";

    public static string PlannerToken(string subject = PlannerOneSubject) =>
        TestAuthentication.CreateToken(subject: subject, roles: ["planner"]);

    public static string PhysicianToken(string subject = "physician-1") =>
        TestAuthentication.CreateToken(subject: subject, roles: ["physician"]);

    /// <summary>Current-schema provenance marker draft, in lockstep with <see cref="HistoricalPlanRules"/>.</summary>
    public static RevisionProvenanceDraft SchemaMarker() =>
        new(ClinicalProvenanceEntryType.SchemaVersion,
            ExternalReference: HistoricalPlanRules.CurrentPlanContentSchemaVersion,
            Detail: HistoricalPlanRules.SchemaVersionProvenanceDetail);

    public static HttpClient CreateAuthenticatedClient(WebApplicationFactory<Program> factory, string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public static async Task<(Guid PatientId, Guid ObjectId, Guid RevisionId, string RevisionToken)> SeedPlanDraftAsync(
        WebApplicationFactory<Program> factory,
        string contentHash = ContentHashV1,
        string label = "Seeded plan",
        bool legacy = false)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        // Idempotent: the first seed applies all migrations (including the audit schema the
        // endpoints append to); later seeds are no-ops.
        await scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        var actor = new ClinicalActor("seed@example.org", justification: "seed");
        var patient = (await scope.ServiceProvider.GetRequiredService<PatientIdentityService>()
            .RegisterPatientAsync(actor, "HOSP-A", $"P-{Guid.NewGuid():N}")).PatientId!.Value;
        var objectId = (await scope.ServiceProvider.GetRequiredService<ClinicalGraphService>()
            .RegisterObjectAsync(actor, patient, ClinicalObjectKind.Plan, label)).ObjectId;

        // Current-schema seeds carry the schema version marker and are editable. Legacy seeds
        // (T2.1.6 tests) omit it: they are historical, read-only by the fail-safe rule.
        var provenance = new List<RevisionProvenanceDraft>();
        if (!legacy)
        {
            provenance.Add(new RevisionProvenanceDraft(
                ClinicalProvenanceEntryType.SchemaVersion,
                ExternalReference: HistoricalPlanRules.CurrentPlanContentSchemaVersion,
                Detail: HistoricalPlanRules.SchemaVersionProvenanceDetail));
        }

        provenance.Add(new RevisionProvenanceDraft(ClinicalProvenanceEntryType.Artifact, ArtifactSha256: contentHash, Detail: "seeded draft content"));

        var revision = await scope.ServiceProvider.GetRequiredService<ClinicalRevisionService>()
            .CreateDraftAsync(actor, objectId, contentHash, provenance);
        return (patient, objectId, revision.RevisionId, revision.RevisionToken);
    }

    public static async Task ApproveRevisionAsync(WebApplicationFactory<Program> factory, Guid revisionId, string justification = "seeded approval")
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var revisions = scope.ServiceProvider.GetRequiredService<ClinicalRevisionService>();
        await revisions.ApproveAsync(new ClinicalActor("seed-physician@example.org", justification: justification), revisionId, justification);
    }

    public static HttpRequestMessage Json(HttpMethod method, string route, object? body = null)
    {
        var request = new HttpRequestMessage(method, route);
        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }

        return request;
    }

    public static HttpRequestMessage JsonIfMatch(HttpMethod method, string route, string ifMatch, object? body = null)
    {
        var request = Json(method, route, body);
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{ifMatch}\"");
        return request;
    }

    public static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response)
    {
        var content = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(content.Length == 0 ? "null" : content);
    }

    public static string? ETagOf(HttpResponseMessage response) =>
        response.Headers.ETag?.Tag.Trim('"');
}
