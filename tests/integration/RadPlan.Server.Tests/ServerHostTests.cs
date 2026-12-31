using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RadPlan.Server.Configuration;
using RadPlan.Contracts.Errors;
using Xunit;

namespace RadPlan.Server.Tests;

public sealed class ServerHostTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public ServerHostTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public async Task Liveness_endpoint_reports_healthy()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await ReadJsonAsync(response);
        Assert.Equal("Healthy", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("RadPlan.Server", json.RootElement.GetProperty("service").GetString());
        Assert.Empty(json.RootElement.GetProperty("checks").EnumerateArray());
    }

    [Fact]
    public async Task Readiness_endpoint_reports_self_check_healthy()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await ReadJsonAsync(response);
        Assert.Equal("Healthy", json.RootElement.GetProperty("status").GetString());

        var checks = json.RootElement.GetProperty("checks").EnumerateArray().ToArray();
        Assert.Contains(checks, check =>
            check.GetProperty("name").GetString() == "self"
            && check.GetProperty("status").GetString() == "Healthy");
        Assert.Contains(checks, check =>
            check.GetProperty("name").GetString() == "postgresql"
            && check.GetProperty("status").GetString() == "Healthy");
    }

    [Fact]
    public async Task Version_endpoint_reports_server_and_compatibility_contract()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/version");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await ReadJsonAsync(response);
        Assert.Equal("RadPlan Studio", json.RootElement.GetProperty("product").GetString());
        Assert.Equal("0.1.0", json.RootElement.GetProperty("serverVersion").GetString());
        Assert.Equal("v1", json.RootElement.GetProperty("apiVersion").GetString());
        Assert.Equal("0.1.0", json.RootElement.GetProperty("minimumClientVersion").GetString());
        Assert.Equal("0.1.0", json.RootElement.GetProperty("minimumServerVersion").GetString());
    }

    [Fact]
    public async Task Invalid_server_version_configuration_fails_startup()
    {
        // ValidateOnStart surfaces option validation failures through IStartupValidator while the
        // host is starting. Exercising the validator directly is deterministic: driving the failure
        // through WebApplicationFactory.CreateClient() races with host disposal and can observe an
        // ObjectDisposedException instead of the actionable validation message.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Server:Version"] = "not-a-version",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services
            .AddOptions<ServerOptions>()
            .Bind(configuration.GetSection(ServerOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        using var provider = services.BuildServiceProvider();
        var validator = provider.GetRequiredService<IStartupValidator>();

        var exception = await Record.ExceptionAsync(() =>
        {
            validator.Validate();
            return Task.CompletedTask;
        });

        Assert.NotNull(exception);
        Assert.Contains("Version", FlattenMessages(exception!), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unknown_route_returns_problem_details_with_trace_id()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync("/does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var json = await ReadJsonAsync(response);
        Assert.Equal(404, json.RootElement.GetProperty("status").GetInt32());
        // Both contract-required extensions must be present on framework-generated problems.
        Assert.Equal(RadPlanErrorCodes.NotFound, json.RootElement.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task Server_name_is_bound_from_configuration()
    {
        using var factory = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) =>
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Server:Name"] = "RadPlan.Server.Custom",
                })));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/live");

        using var json = await ReadJsonAsync(response);
        Assert.Equal("RadPlan.Server.Custom", json.RootElement.GetProperty("service").GetString());
    }

    [Fact]
    public async Task Invalid_server_configuration_fails_startup_with_actionable_diagnostics()
    {
        // ValidateOnStart surfaces option validation failures through IStartupValidator while the
        // host is starting. Exercising the validator directly is deterministic: driving the failure
        // through WebApplicationFactory.CreateClient() races with host disposal and can observe an
        // ObjectDisposedException instead of the actionable validation message.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Server:Name"] = "",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services
            .AddOptions<ServerOptions>()
            .Bind(configuration.GetSection(ServerOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        using var provider = services.BuildServiceProvider();
        var validator = provider.GetRequiredService<IStartupValidator>();

        var exception = await Record.ExceptionAsync(() =>
        {
            validator.Validate();
            return Task.CompletedTask;
        });

        Assert.NotNull(exception);
        Assert.Contains("Name", FlattenMessages(exception!), StringComparison.Ordinal);
        Assert.Contains("required", FlattenMessages(exception!), StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response)
    {
        var payload = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(payload);
    }

    private static string FlattenMessages(Exception exception)
    {
        var messages = new List<string>();
        for (var current = exception; current is not null; current = current.InnerException)
        {
            messages.Add(current.Message);
            if (current is AggregateException aggregate)
            {
                messages.AddRange(aggregate.InnerExceptions.Select(inner => inner.Message));
            }
        }

        return string.Join(" | ", messages);
    }
}
