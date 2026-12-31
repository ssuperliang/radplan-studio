using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RadPlan.Capabilities;
using RadPlan.Contracts.Capabilities;
using RadPlan.Server.Capabilities;
using RadPlan.Contracts.Errors;
using Xunit;

namespace RadPlan.Server.Tests;

public sealed class CapabilityEndpointTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public CapabilityEndpointTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public async Task Overview_reports_site_and_every_catalog_capability()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync(CapabilityEndpoints.OverviewRoute);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("sample-site", json.RootElement.GetProperty("siteId").GetString());
        Assert.Equal("RadPlan Sample Site", json.RootElement.GetProperty("siteName").GetString());
        Assert.Equal("SAMPLE", json.RootElement.GetProperty("region").GetString());
        Assert.True(DateOnly.TryParse(json.RootElement.GetProperty("asOf").GetString(), out _));

        var capabilities = json.RootElement.GetProperty("capabilities").EnumerateArray().ToArray();
        Assert.Equal(CapabilityCatalog.All.Count, capabilities.Length);
        Assert.Equal(
            CapabilityCatalog.All.Select(definition => definition.Key).ToArray(),
            capabilities.Select(capability => capability.GetProperty("key").GetString()).ToArray());

        var photon = capabilities.Single(capability => capability.GetProperty("key").GetString() == CapabilityKeys.ModalityPhoton);
        Assert.True(photon.GetProperty("enabled").GetBoolean());
        Assert.Empty(photon.GetProperty("blockers").EnumerateArray());

        var proton = capabilities.Single(capability => capability.GetProperty("key").GetString() == CapabilityKeys.ModalityProton);
        Assert.False(proton.GetProperty("enabled").GetBoolean());
        var codes = proton.GetProperty("blockers").EnumerateArray()
            .Select(blocker => blocker.GetProperty("code").GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Equal(
            new HashSet<string>(StringComparer.Ordinal)
            {
                CapabilityBlockerCodes.RegionNotAuthorized,
                CapabilityBlockerCodes.NotLicensed,
                CapabilityBlockerCodes.NotCommissioned,
            },
            codes);
    }

    [Fact]
    public async Task Blocked_capability_detail_lists_actionable_blockers()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync($"{CapabilityEndpoints.OverviewRoute}/{CapabilityKeys.ModalityCarbon}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(CapabilityKeys.ModalityCarbon, json.RootElement.GetProperty("key").GetString());
        Assert.False(json.RootElement.GetProperty("enabled").GetBoolean());

        var blockers = json.RootElement.GetProperty("blockers").EnumerateArray().ToArray();
        Assert.NotEmpty(blockers);
        Assert.All(blockers, blocker =>
        {
            Assert.False(string.IsNullOrWhiteSpace(blocker.GetProperty("code").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(blocker.GetProperty("message").GetString()));
        });
    }

    [Fact]
    public async Task Unknown_capability_returns_not_found_problem()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync($"{CapabilityEndpoints.OverviewRoute}/modality.made-up");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(RadPlanErrorCodes.NotFound, json.RootElement.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task Regional_authorization_and_licence_flip_a_blocked_capability_to_enabled()
    {
        using var factory = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) =>
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Capabilities:RegionAuthorizedCapabilities:0"] = CapabilityKeys.ModalityProton,
                    ["Capabilities:Licenses:1:Id"] = "LIC-PROTON-1",
                    ["Capabilities:Licenses:1:Capabilities:0"] = CapabilityKeys.ModalityProton,
                    ["Capabilities:Commissioning:8:Id"] = "COM-PROTON-1",
                    ["Capabilities:Commissioning:8:Capability"] = CapabilityKeys.ModalityProton,
                    ["Capabilities:Commissioning:8:Reference"] = "PROTON-UNIT-01",
                    ["Capabilities:Commissioning:8:CommissionedOn"] = "2026-03-01",
                })));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"{CapabilityEndpoints.OverviewRoute}/{CapabilityKeys.ModalityProton}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("enabled").GetBoolean());
        Assert.Empty(json.RootElement.GetProperty("blockers").EnumerateArray());
    }

    [Fact]
    public async Task Invalid_capability_configuration_fails_startup_with_actionable_diagnostics()
    {
        // ValidateOnStart surfaces option validation failures through IStartupValidator while the
        // host is starting. Exercising the validator directly is deterministic: driving the failure
        // through WebApplicationFactory.CreateClient() races with host disposal and can observe an
        // ObjectDisposedException instead of the actionable validation messages.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Capabilities:SiteId"] = "",
                ["Capabilities:Licenses:0:Capabilities:0"] = "modality.unknown",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCapabilityRegistry(configuration);

        using var provider = services.BuildServiceProvider();
        var validator = provider.GetRequiredService<IStartupValidator>();

        var exception = await Record.ExceptionAsync(() =>
        {
            validator.Validate();
            return Task.CompletedTask;
        });

        Assert.NotNull(exception);
        var message = FlattenMessages(exception!);
        Assert.Contains("Capabilities:SiteId is required", message, StringComparison.Ordinal);
        Assert.Contains("modality.unknown", message, StringComparison.Ordinal);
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
