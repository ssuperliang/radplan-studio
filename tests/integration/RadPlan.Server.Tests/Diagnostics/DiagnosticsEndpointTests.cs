using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using RadPlan.Audit;
using RadPlan.Contracts.Audit;
using RadPlan.Contracts.Pagination;
using RadPlan.Persistence;
using Xunit;

namespace RadPlan.Server.Tests.Diagnostics;

/// <summary>
/// Operations diagnostics endpoint (T1.5.4): administration permission enforcement, aggregated
/// output shape and degraded-mode reporting with failing health checks. Denied attempts are
/// recorded by the authorization audit events; permitted reads self-record as diagnostics.read.
/// </summary>
public sealed class DiagnosticsEndpointTests
{
    private static HttpClient CreateClient(WebApplicationFactory<Program> factory, string subject, string[] roles)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TestAuthentication.CreateToken(subject: subject, roles: roles));
        return client;
    }

    [Fact]
    public async Task Diagnostics_require_authentication_and_administration_permission()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;
        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        }

        using var anonymous = factory.CreateClient();
        using var unauthenticated = await anonymous.GetAsync("/api/v1/diagnostics/operations");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

        using var unauthorizedClient = CreateClient(factory, "no-admin", ["planner"]);
        using var forbidden = await unauthorizedClient.GetAsync("/api/v1/diagnostics/operations");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var problem = JsonDocument.Parse(await forbidden.Content.ReadAsStringAsync());
        Assert.Equal("forbidden", problem.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Diagnostics_snapshot_reports_aggregated_readiness_and_is_self_recorded()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;
        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        }

        using var client = CreateClient(factory, "ops-admin", ["admin"]);
        using var response = await client.GetAsync("/api/v1/diagnostics/operations");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        Assert.Equal("0.1.0", root.GetProperty("serverVersion").GetString());
        Assert.True(root.GetProperty("uptimeSeconds").GetInt64() >= 0);
        Assert.True(root.TryGetProperty("generatedAt", out _));
        Assert.True(root.TryGetProperty("overallReadiness", out _));

        var readinessNames = root.GetProperty("readiness").EnumerateArray()
            .Select(item => item.GetProperty("name").GetString())
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("self", readinessNames);
        Assert.Contains("postgresql", readinessNames);
        Assert.Contains("audit", readinessNames);

        // Permitted diagnostics reads self-record; denied attempts were recorded by the
        // authorization audit events (auth.forbidden) when the denied request above ran.
        var trail = factory.Services.GetRequiredService<IAuditTrail>();
        var page = await trail.ListAsync(PageRequest.Create(limit: 200));
        var actions = page.Items.Select(item => item.Action).ToList();
        Assert.Contains(AuditActions.DiagnosticsRead, actions);
        Assert.All(page.Items, item => Assert.DoesNotContain("password", item.ActorIdentity, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Diagnostics_report_degraded_readiness_when_the_schema_is_incompatible()
    {
        // Authentication needs the user store, so degraded mode is simulated with a reachable
        // database whose recorded schema version is unknown to this build: the postgresql
        // readiness check reports unhealthy (incompatible schema) while login still works.
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;
        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        }

        await using (var connection = new NpgsqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            await using var bump = new NpgsqlCommand(
                "UPDATE platform.schema_versions SET version = '9.9.9'", connection);
            await bump.ExecuteNonQueryAsync();
        }

        using var client = CreateClient(factory, "ops-admin", ["admin"]);
        using var response = await client.GetAsync("/api/v1/diagnostics/operations");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        Assert.Equal("Unhealthy", root.GetProperty("overallReadiness").GetString());
        var postgresql = root.GetProperty("readiness").EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == "postgresql");
        Assert.Equal("Unhealthy", postgresql.GetProperty("status").GetString());
        Assert.False(string.IsNullOrWhiteSpace(postgresql.GetProperty("description").GetString()));
        Assert.False(root.GetProperty("schema").GetProperty("compatible").GetBoolean());
    }
}
