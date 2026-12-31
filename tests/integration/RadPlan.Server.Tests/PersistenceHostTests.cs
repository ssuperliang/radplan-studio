using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence;
using Xunit;

namespace RadPlan.Server.Tests;

public sealed class PersistenceHostTests
{
    [Fact]
    public async Task Schema_endpoint_without_database_reports_unconfigured()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/system/schema");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(json.RootElement.GetProperty("configured").GetBoolean());
        Assert.False(json.RootElement.GetProperty("compatible").GetBoolean());
        Assert.Equal("postgresql", json.RootElement.GetProperty("provider").GetString());
    }

    [Fact]
    public async Task Configured_database_migrates_and_reports_healthy_readiness()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Persistence:ConnectionString"] = database.ConnectionString,
                })));

        using (var scope = factory.Services.CreateScope())
        {
            var schemaService = scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>();
            var applied = await schemaService.ApplyMigrationsAsync();
            Assert.True(applied.Compatible, applied.Detail);
        }

        using var client = factory.CreateClient();
        using var schemaResponse = await client.GetAsync("/api/v1/system/schema");
        Assert.Equal(HttpStatusCode.OK, schemaResponse.StatusCode);
        using var schemaJson = JsonDocument.Parse(await schemaResponse.Content.ReadAsStringAsync());
        Assert.True(schemaJson.RootElement.GetProperty("configured").GetBoolean());
        Assert.True(schemaJson.RootElement.GetProperty("reachable").GetBoolean());
        Assert.True(schemaJson.RootElement.GetProperty("compatible").GetBoolean());
        Assert.Equal(SchemaCatalog.CurrentVersion, schemaJson.RootElement.GetProperty("currentVersion").GetString());

        using var readyResponse = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, readyResponse.StatusCode);
        using var readyJson = JsonDocument.Parse(await readyResponse.Content.ReadAsStringAsync());
        var checks = readyJson.RootElement.GetProperty("checks").EnumerateArray().ToArray();
        Assert.Contains(checks, check =>
            check.GetProperty("name").GetString() == "postgresql"
            && check.GetProperty("status").GetString() == "Healthy");
    }
}
