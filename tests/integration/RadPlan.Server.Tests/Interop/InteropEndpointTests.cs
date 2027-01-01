namespace RadPlan.Server.Tests;

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence;
using Xunit;

/// <summary>
/// Endpoint tests for the interoperability capability-profile API (F2.3 T2.3.3): permission
/// gating, refresh from a wired connector, pre-flight verify (allowed/409-refused) and unknown
/// source handling. PostgreSQL required; skips without <c>RADPLAN_TEST_POSTGRES</c>.
/// </summary>
public sealed class InteropEndpointTests
{
    private const string ProfilesRoute = "/api/v1/interoperability/capability-profiles";
    private const string RefreshRoute = "/api/v1/interoperability/capability-profiles/refresh";
    private const string VerifyRoute = "/api/v1/interoperability/capability-profiles/verify";

    [Fact]
    public async Task Interop_endpoints_require_the_plan_import_permission()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);

        // The physician role has no plan.import grant; contract operations are refused up front.
        using var physician = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "physician-interop", roles: ["physician"]));
        using var refused = await physician.GetAsync(ProfilesRoute);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        using var unauthorized = await factory.CreateClient().GetAsync(ProfilesRoute);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
    }

    [Fact]
    public async Task Refresh_records_a_profile_from_a_wired_connector_and_verify_enforces_it()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var tempRoot = new TempDirectory();
        using var factory = TestAuthentication.CreateFactory(
            connectionString: database.ConnectionString,
            extraConfiguration: new Dictionary<string, string?>
            {
                ["Interop:Sources:0:Kind"] = "folder",
                ["Interop:Sources:0:Label"] = "lab-share",
                ["Interop:Sources:0:RootPath"] = tempRoot.Path,
            });
        await ApplyMigrationsAsync(factory);
        using var client = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "planner-interop", roles: ["planner"]));

        // Unknown sources 404 before anything is recorded.
        using var unknown = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, RefreshRoute, new { sourceKind = "dicomweb", sourceLabel = "not-wired" }));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        // A wired folder source refreshes its profile from declared capabilities.
        using var refresh = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, RefreshRoute, new { sourceKind = "folder", sourceLabel = "lab-share" }));
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        using var refreshJson = await ClinicalTestHarness.ReadJsonAsync(refresh);
        Assert.Equal("folder", refreshJson.RootElement.GetProperty("sourceKind").GetString());
        Assert.Equal("lab-share", refreshJson.RootElement.GetProperty("sourceLabel").GetString());
        Assert.Equal(ConnectorSdkVersion, refreshJson.RootElement.GetProperty("sdkVersion").GetString());
        Assert.True(refreshJson.RootElement.GetProperty("supportsRetrieve").GetBoolean());
        Assert.False(refreshJson.RootElement.GetProperty("supportsPush").GetBoolean());

        // Listing is PHI-free and carries the profile.
        using var list = await client.GetAsync(ProfilesRoute);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var listJson = await ClinicalTestHarness.ReadJsonAsync(list);
        Assert.Equal(1, listJson.RootElement.GetProperty("profiles").GetArrayLength());

        // Declared operations pass pre-flight; undeclared push refuses with the stable code.
        using var allowed = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, VerifyRoute,
            new { sourceKind = "folder", sourceLabel = "lab-share", operation = "retrieve" }));
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        using (var allowedJson = await ClinicalTestHarness.ReadJsonAsync(allowed))
        {
            Assert.True(allowedJson.RootElement.GetProperty("allowed").GetBoolean());
        }

        using var refused = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, VerifyRoute,
            new { sourceKind = "folder", sourceLabel = "lab-share", operation = "push" }));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        using (var refusedJson = await ClinicalTestHarness.ReadJsonAsync(refused))
        {
            Assert.Equal("interop.operation_unsupported", refusedJson.RootElement.GetProperty("code").GetString());
        }

        // Unknown operations are a 400, never a silent pass.
        using var badOperation = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, VerifyRoute,
            new { sourceKind = "folder", sourceLabel = "lab-share", operation = "teleport" }));
        Assert.Equal(HttpStatusCode.BadRequest, badOperation.StatusCode);
    }

    [Fact]
    public async Task Pinned_sources_refuse_silent_refresh_until_the_operator_acknowledges()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var tempRoot = new TempDirectory();
        using var factory = TestAuthentication.CreateFactory(
            connectionString: database.ConnectionString,
            extraConfiguration: new Dictionary<string, string?>
            {
                ["Interop:Sources:0:Kind"] = "folder",
                ["Interop:Sources:0:Label"] = "pinned-share",
                ["Interop:Sources:0:RootPath"] = tempRoot.Path,
                ["Interop:Sources:0:Pinned"] = "true",
            });
        await ApplyMigrationsAsync(factory);
        using var client = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "planner-interop", roles: ["planner"]));

        // First refresh records the pinned profile.
        using var initial = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, RefreshRoute, new { sourceKind = "folder", sourceLabel = "pinned-share" }));
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(initial))
        {
            Assert.True(json.RootElement.GetProperty("pinned").GetBoolean());
        }

        // A second refresh without acknowledgement is refused as a conflict, not silently applied.
        using var silent = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, RefreshRoute, new { sourceKind = "folder", sourceLabel = "pinned-share" }));
        Assert.Equal(HttpStatusCode.Conflict, silent.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(silent))
        {
            Assert.Equal("capability_profile_pinned", json.RootElement.GetProperty("code").GetString());
        }

        // Explicit acknowledgement lets the operator refresh the pinned evidence.
        using var acknowledged = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, RefreshRoute,
            new { sourceKind = "folder", sourceLabel = "pinned-share", acknowledgePinnedRefresh = true }));
        Assert.Equal(HttpStatusCode.OK, acknowledged.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(acknowledged))
        {
            Assert.True(json.RootElement.GetProperty("pinned").GetBoolean());
        }
    }

    private const string ConnectorSdkVersion = "1.1.0";

    private static Task ApplyMigrationsAsync(WebApplicationFactory<Program> factory) =>
        factory.Services.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();

    /// <summary>Test-scoped temp directory for the folder connector root.</summary>
    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "interop-test-" + Guid.NewGuid().ToString("N"));

        public TempDirectory() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
    }
}
