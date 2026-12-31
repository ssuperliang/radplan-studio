using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence;
using Xunit;

namespace RadPlan.Server.Tests;

public sealed class AuthorizationHostTests
{
    [Fact]
    public async Task Planner_is_denied_schema_status_with_forbidden_problem_and_required_permission()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        }

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            TestAuthentication.CreateToken(subject: "planner-user", roles: ["planner"]));

        using var response = await client.GetAsync("/api/v1/system/schema");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("forbidden", json.RootElement.GetProperty("code").GetString());
        Assert.Equal("system.schema.read", json.RootElement.GetProperty("permission").GetString());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task Admin_with_schema_permission_can_read_schema_status()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        }

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            TestAuthentication.CreateToken(subject: "admin-user", roles: ["admin"]));

        using var response = await client.GetAsync("/api/v1/system/schema");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("compatible").GetBoolean());
    }

    [Fact]
    public async Task Scoped_grant_does_not_elevate_a_platform_permission_and_admin_session_lists_permissions()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        }

        // Provision the planner account and give it a patient-scoped grant for a permission its role lacks.
        using var adminClient = factory.CreateClient();
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            TestAuthentication.CreateToken(subject: "scoped-planner", roles: ["planner"]));
        using (var session = await adminClient.GetAsync("/api/v1/session"))
        {
            Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        }

        using (var scope = factory.Services.CreateScope())
        {
            var factoryDb = scope.ServiceProvider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();
            await using var db = await factoryDb.CreateDbContextAsync();
            var user = await db.Users.SingleAsync(item => item.Subject == "scoped-planner");
            db.UserScopes.Add(new UserScopeRecord
            {
                UserId = user.UserId,
                ScopeType = "patient",
                ScopeId = "patient-1",
                Permission = "system.schema.read",
                GrantedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        using var schemaResponse = await adminClient.GetAsync("/api/v1/system/schema");
        Assert.Equal(HttpStatusCode.Forbidden, schemaResponse.StatusCode);

        // Admin session exposes the role-derived global permissions consumed by the UI gate.
        using var adminSessionClient = factory.CreateClient();
        adminSessionClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            TestAuthentication.CreateToken(subject: "admin-session", roles: ["admin"]));
        using var adminSession = await adminSessionClient.GetAsync("/api/v1/session");
        Assert.Equal(HttpStatusCode.OK, adminSession.StatusCode);
        using var json = JsonDocument.Parse(await adminSession.Content.ReadAsStringAsync());
        var permissions = json.RootElement.GetProperty("permissions").EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray();
        Assert.Equal(new[] { "audit.read", "system.schema.read", "system.settings.manage", "user.manage" }, permissions);
    }
}
