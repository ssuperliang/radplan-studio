using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Server.Tests;

/// <summary>
/// Integration tests for the historical plan compatibility API surface (F2.1 T2.1.6): legacy
/// revisions load read-only (edits refused with legacy_revision_read_only), the migration
/// endpoint produces a new revision while the original stays immutable, and approvals are blocked
/// with unsupported_features_pending while the manifest still reports unsupported features.
/// PostgreSQL required; skips without <c>RADPLAN_TEST_POSTGRES</c> (CI always sets it).
/// </summary>
public sealed class ClinicalCompatibilityEndpointTests
{
    private const string CompatibilityRouteTemplate = "/api/v1/clinical/revisions/{0}/compatibility";
    private const string MigrationRouteTemplate = "/api/v1/clinical/revisions/{0}/compatibility/migration";

    [Fact]
    public async Task Legacy_revision_is_read_only_and_migration_creates_a_new_revision()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        var (_, _, legacyRevisionId, legacyToken) = await ClinicalTestHarness.SeedPlanDraftAsync(factory, label: "Legacy plan", legacy: true);
        using var planner = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());

        // Read-only adapter: the revision is reported legacy/immutable with no unsupported features.
        using var compatibility = await planner.GetAsync(string.Format(CompatibilityRouteTemplate, legacyRevisionId));
        Assert.Equal(HttpStatusCode.OK, compatibility.StatusCode);
        using var compatibilityJson = await ClinicalTestHarness.ReadJsonAsync(compatibility);
        Assert.True(compatibilityJson.RootElement.GetProperty("isLegacy").GetBoolean());
        Assert.True(compatibilityJson.RootElement.GetProperty("readOnly").GetBoolean());
        Assert.Equal(JsonValueKind.Null, compatibilityJson.RootElement.GetProperty("contentSchemaVersion").ValueKind);
        Assert.Empty(compatibilityJson.RootElement.GetProperty("unsupportedFeatures").EnumerateArray());

        // In-place editing of the legacy revision is refused — 409 legacy_revision_read_only.
        using var editRefused = await planner.SendAsync(ClinicalTestHarness.JsonIfMatch(
            HttpMethod.Put, $"/api/v1/clinical/revisions/{legacyRevisionId}/content", legacyToken,
            new { contentHash = ClinicalTestHarness.ContentHashV2 }));
        Assert.Equal(HttpStatusCode.Conflict, editRefused.StatusCode);
        using var editJson = await ClinicalTestHarness.ReadJsonAsync(editRefused);
        Assert.Equal("legacy_revision_read_only", editJson.RootElement.GetProperty("code").GetString());

        // Migration adapter: copy into a new draft revision under the current schema.
        using var migrated = await planner.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, string.Format(MigrationRouteTemplate, legacyRevisionId),
            new { contentHash = ClinicalTestHarness.ContentHashV2, justification = "upgrade to current schema" }));
        Assert.Equal(HttpStatusCode.OK, migrated.StatusCode);
        using var migratedJson = await ClinicalTestHarness.ReadJsonAsync(migrated);
        Assert.Equal(2, migratedJson.RootElement.GetProperty("revisionNo").GetInt32());
        var migratedRevisionId = Guid.Parse(migratedJson.RootElement.GetProperty("revisionId").GetString()!);

        // The migrated revision is current and editable; the legacy original is untouched.
        using var migratedCompatibility = await planner.GetAsync(string.Format(CompatibilityRouteTemplate, migratedRevisionId));
        using var migratedCompatibilityJson = await ClinicalTestHarness.ReadJsonAsync(migratedCompatibility);
        Assert.False(migratedCompatibilityJson.RootElement.GetProperty("isLegacy").GetBoolean());
        Assert.Equal("2.0.0", migratedCompatibilityJson.RootElement.GetProperty("contentSchemaVersion").GetString());

        using var legacyAfter = await planner.GetAsync($"/api/v1/clinical/revisions/{legacyRevisionId}");
        using var legacyAfterJson = await ClinicalTestHarness.ReadJsonAsync(legacyAfter);
        Assert.Equal("draft", legacyAfterJson.RootElement.GetProperty("status").GetString());
        Assert.Equal(ClinicalTestHarness.ContentHashV1, legacyAfterJson.RootElement.GetProperty("contentHash").GetString());
        Assert.Equal($"\"{legacyToken}\"", legacyAfter.Headers.ETag?.ToString());

        // The legacy original now reports its migration lineage (provenance on the new revision).
        using var migratedSnapshot = await planner.GetAsync($"/api/v1/clinical/revisions/{migratedRevisionId}");
        using var migratedSnapshotJson = await ClinicalTestHarness.ReadJsonAsync(migratedSnapshot);
        Assert.Contains(migratedSnapshotJson.RootElement.GetProperty("provenance").EnumerateArray(), entry =>
            entry.GetProperty("entryType").GetString() == "clinical_revision"
            && entry.GetProperty("referencedRevisionId").GetString() == legacyRevisionId.ToString());
        Assert.Contains(migratedSnapshotJson.RootElement.GetProperty("provenance").EnumerateArray(), entry =>
            entry.GetProperty("entryType").GetString() == "schema_version");
    }

    [Fact]
    public async Task Unsupported_features_are_visible_and_block_approval_until_resolved()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        var (_, _, legacyRevisionId, _) = await ClinicalTestHarness.SeedPlanDraftAsync(factory, label: "Legacy plan with unsupported features", legacy: true);
        using var planner = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());
        using var physician = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PhysicianToken());

        // Migration with one explicitly reported unsupported feature.
        using var migrated = await planner.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, string.Format(MigrationRouteTemplate, legacyRevisionId),
            new
            {
                contentHash = ClinicalTestHarness.ContentHashV2,
                unsupportedFeatures = new[] { new { featureCode = "mlc.dynamics", detail = "legacy beam model cannot be expressed exactly" } },
            }));
        Assert.Equal(HttpStatusCode.OK, migrated.StatusCode);
        var migratedRevisionId = Guid.Parse((await ClinicalTestHarness.ReadJsonAsync(migrated)).RootElement.GetProperty("revisionId").GetString()!);

        // The report is API-visible with the actionable detail.
        using var compatibility = await planner.GetAsync(string.Format(CompatibilityRouteTemplate, migratedRevisionId));
        using var compatibilityJson = await ClinicalTestHarness.ReadJsonAsync(compatibility);
        var feature = Assert.Single(compatibilityJson.RootElement.GetProperty("unsupportedFeatures").EnumerateArray());
        Assert.Equal("mlc.dynamics", feature.GetProperty("featureCode").GetString());
        Assert.Equal("legacy beam model cannot be expressed exactly", feature.GetProperty("detail").GetString());

        // Approval is blocked while the report is pending — 409 unsupported_features_pending.
        using var approveRefused = await physician.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/clinical/revisions/{migratedRevisionId}/approval", new { justification = "premature" }));
        Assert.Equal(HttpStatusCode.Conflict, approveRefused.StatusCode);
        using var approveJson = await ClinicalTestHarness.ReadJsonAsync(approveRefused);
        Assert.Equal("unsupported_features_pending", approveJson.RootElement.GetProperty("code").GetString());

        // Resolution: a second migration of the same legacy source without the feature is
        // approvable; the blocked revision remains a draft and the legacy source stays immutable.
        using var resolved = await planner.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, string.Format(MigrationRouteTemplate, legacyRevisionId),
            new { contentHash = ClinicalTestHarness.ContentHashV2 }));
        Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
        var resolvedRevisionId = Guid.Parse((await ClinicalTestHarness.ReadJsonAsync(resolved)).RootElement.GetProperty("revisionId").GetString()!);
        Assert.Equal(3, (await ClinicalTestHarness.ReadJsonAsync(resolved)).RootElement.GetProperty("revisionNo").GetInt32());

        using var approved = await physician.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/clinical/revisions/{resolvedRevisionId}/approval", new { justification = "unsupported features resolved by re-migration" }));
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        using var approvedJson = await ClinicalTestHarness.ReadJsonAsync(approved);
        Assert.Equal("approved", approvedJson.RootElement.GetProperty("status").GetString());

        // The blocked draft is still blocked (the append-only report cannot be erased).
        using var stillRefused = await physician.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/clinical/revisions/{migratedRevisionId}/approval", null));
        Assert.Equal(HttpStatusCode.Conflict, stillRefused.StatusCode);
    }

    [Fact]
    public async Task Migration_refuses_current_revisions_and_unknown_feature_codes()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        var (_, _, legacyRevisionId, _) = await ClinicalTestHarness.SeedPlanDraftAsync(factory, label: "Legacy plan", legacy: true);
        using var planner = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());

        using var migrated = await planner.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, string.Format(MigrationRouteTemplate, legacyRevisionId),
            new { contentHash = ClinicalTestHarness.ContentHashV2 }));
        Assert.Equal(HttpStatusCode.OK, migrated.StatusCode);
        var migratedRevisionId = Guid.Parse((await ClinicalTestHarness.ReadJsonAsync(migrated)).RootElement.GetProperty("revisionId").GetString()!);

        // The migrated (current) revision is not a migration source: actionable 409.
        using var notLegacy = await planner.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, string.Format(MigrationRouteTemplate, migratedRevisionId),
            new { contentHash = ClinicalTestHarness.ContentHashV2 }));
        Assert.Equal(HttpStatusCode.Conflict, notLegacy.StatusCode);
        using var notLegacyJson = await ClinicalTestHarness.ReadJsonAsync(notLegacy);
        Assert.Equal("conflict", notLegacyJson.RootElement.GetProperty("code").GetString());

        // Invalid feature codes are validated server-side: 400 with field errors.
        using var badCode = await planner.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, string.Format(MigrationRouteTemplate, legacyRevisionId),
            new
            {
                contentHash = ClinicalTestHarness.ContentHashV2,
                unsupportedFeatures = new[] { new { featureCode = "BAD CODE!", detail = "x" } },
            }));
        Assert.Equal(HttpStatusCode.BadRequest, badCode.StatusCode);
        using var badCodeJson = await ClinicalTestHarness.ReadJsonAsync(badCode);
        Assert.Equal("validation_failed", badCodeJson.RootElement.GetProperty("code").GetString());

        // Unknown source revision → 404.
        using var missing = await planner.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, string.Format(MigrationRouteTemplate, Guid.NewGuid()),
            new { contentHash = ClinicalTestHarness.ContentHashV2 }));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
}
