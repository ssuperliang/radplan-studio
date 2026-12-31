using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence;
using Xunit;

namespace RadPlan.Server.Tests;

public sealed class AuthenticationHostTests
{
    [Fact]
    public async Task Unauthorized_session_request_returns_problem_without_token()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        }

        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/api/v1/session");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("unauthorized", json.RootElement.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task Valid_token_provisions_user_once_and_returns_session()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        }

        using var client = factory.CreateClient();
        var expires = DateTimeOffset.UtcNow.AddMinutes(20);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            TestAuthentication.CreateToken(subject: "alice", name: "Alice Planner", roles: ["planner", "unknown-role"], expires: expires));

        using var response = await client.GetAsync("/api/v1/session");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        using var json = JsonDocument.Parse(body);
        Assert.True(Guid.TryParse(json.RootElement.GetProperty("userId").GetString(), out _));
        Assert.Equal(TestAuthentication.Issuer, json.RootElement.GetProperty("issuer").GetString());
        Assert.Equal("alice", json.RootElement.GetProperty("subject").GetString());
        Assert.Equal("Alice Planner", json.RootElement.GetProperty("displayName").GetString());
        var roles = json.RootElement.GetProperty("roles").EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray();
        Assert.Equal(new[] { "planner" }, roles);
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("expiresAt").GetString()));
        var permissions = json.RootElement.GetProperty("permissions").EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray();
        Assert.Equal(new[] { "artifact.read", "patient.read", "plan.edit", "plan.import", "plan.read", "structure.edit", "structure.read" }, permissions);

        // A second login updates identity/roles in place instead of creating a second user.
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            TestAuthentication.CreateToken(subject: "alice", name: "Alice Physicist", roles: ["physicist"]));
        using var second = await client.GetAsync("/api/v1/session");
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);

        using var scope2 = factory.Services.CreateScope();
        var dbFactory = scope2.ServiceProvider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        var user = await db.Users.Include(item => item.Roles).SingleAsync(item => item.Subject == "alice");
        Assert.Equal("Alice Physicist", user.DisplayName);
        Assert.Equal(new[] { "physicist" }, user.Roles.Select(role => role.Role).ToArray());
    }

    [Fact]
    public async Task Expired_token_returns_session_expired_problem()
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
            TestAuthentication.CreateToken(expires: DateTimeOffset.UtcNow.AddMinutes(-10), notBefore: DateTimeOffset.UtcNow.AddMinutes(-20)));

        using var response = await client.GetAsync("/api/v1/session");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("session_expired", json.RootElement.GetProperty("code").GetString());
        Assert.Contains("invalid_token", response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        using var scope2 = factory.Services.CreateScope();
        var dbFactory = scope2.ServiceProvider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        Assert.Equal(0, await db.Users.CountAsync());
    }

    [Fact]
    public async Task Disabled_user_and_invalid_signature_are_denied()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        using (var scope = factory.Services.CreateScope())
        {
            var schema = scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>();
            await schema.ApplyMigrationsAsync();
            var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();
            await using var db = await dbFactory.CreateDbContextAsync();
            db.Users.Add(new UserRecord
            {
                UserId = Guid.NewGuid(),
                Issuer = TestAuthentication.Issuer,
                Subject = "disabled-user",
                DisplayName = "Disabled",
                IsActive = false,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
                LastSeenAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            TestAuthentication.CreateToken(subject: "disabled-user", roles: ["admin"]));

        using var disabledResponse = await client.GetAsync("/api/v1/session");
        Assert.Equal(HttpStatusCode.Unauthorized, disabledResponse.StatusCode);
        using var disabledJson = JsonDocument.Parse(await disabledResponse.Content.ReadAsStringAsync());
        Assert.Equal("unauthorized", disabledJson.RootElement.GetProperty("code").GetString());
        Assert.Contains("disabled", disabledJson.RootElement.GetProperty("detail").GetString(), StringComparison.OrdinalIgnoreCase);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            TestAuthentication.CreateToken(subject: "alice", roles: ["planner"], key: "wrong-signing-key-0123456789abcdef"));

        using var badSignature = await client.GetAsync("/api/v1/session");
        Assert.Equal(HttpStatusCode.Unauthorized, badSignature.StatusCode);
    }

    [Fact]
    public async Task Bootstrap_endpoints_remain_anonymous_while_schema_endpoint_requires_auth()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/version")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/capabilities")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/system/schema")).StatusCode);
    }
}
