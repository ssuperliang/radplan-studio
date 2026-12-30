using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Capabilities;
using RadPlan.Capabilities.Http;
using RadPlan.Contracts.Capabilities;
using RadPlan.Contracts.Errors;
using Xunit;

namespace RadPlan.Server.Tests;

/// <summary>
/// Exercises the reusable <see cref="CapabilityEndpointFilterExtensions.RequireCapability"/> gate in a
/// real minimal API pipeline: an uncommissioned capability must be blocked with an actionable 403
/// before the handler runs, while a commissioned capability reaches the handler.
/// </summary>
public sealed class CapabilityGateTests
{
    [Fact]
    public async Task Commissioned_capability_reaches_the_handler()
    {
        await using var app = await StartHostAsync();
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/gated/modality.photon");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("photon", json.RootElement.GetProperty("modality").GetString());
    }

    [Fact]
    public async Task Uncommissioned_capability_is_blocked_with_capability_unavailable_problem()
    {
        await using var app = await StartHostAsync();
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/gated/modality.proton");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(RadPlanErrorCodes.CapabilityUnavailable, json.RootElement.GetProperty("code").GetString());
        Assert.Equal(CapabilityKeys.ModalityProton, json.RootElement.GetProperty("capability").GetString());
        Assert.Equal(403, json.RootElement.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("detail").GetString()));

        var blockers = json.RootElement.GetProperty("blockers").EnumerateArray().ToArray();
        Assert.NotEmpty(blockers);
        Assert.Contains(blockers, blocker =>
            blocker.GetProperty("code").GetString() == CapabilityBlockerCodes.NotCommissioned);
    }

    [Fact]
    public void Unknown_capability_key_is_rejected_at_mapping_time()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var app = builder.Build();

        var exception = Assert.Throws<ArgumentException>(() =>
            app.MapGet("/gated/typo", () => Results.Ok()).RequireCapability("modality.typo"));

        Assert.Contains("Unknown capability key 'modality.typo'", exception.Message, StringComparison.Ordinal);
        Assert.Equal("capabilityKey", exception.ParamName);
    }

    private static async Task<WebApplication> StartHostAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Capabilities:SiteId"] = "test-site",
            ["Capabilities:SiteName"] = "Test Site",
            ["Capabilities:Region"] = "TEST-REGION",
            ["Capabilities:Licenses:0:Id"] = "LIC-1",
            ["Capabilities:Licenses:0:Capabilities:0"] = CapabilityKeys.ModalityPhoton,
            ["Capabilities:Commissioning:0:Id"] = "COM-1",
            ["Capabilities:Commissioning:0:Capability"] = CapabilityKeys.ModalityPhoton,
            ["Capabilities:Commissioning:0:Reference"] = "LINAC-1 photon",
            ["Capabilities:Commissioning:0:CommissionedOn"] = "2026-01-15",
        });

        builder.Services.AddProblemDetails(options =>
        {
            options.CustomizeProblemDetails = context =>
            {
                if (!context.ProblemDetails.Extensions.ContainsKey("code"))
                {
                    var status = context.ProblemDetails.Status ?? context.HttpContext.Response.StatusCode;
                    context.ProblemDetails.Extensions["code"] = RadPlanErrorCodes.ForStatusCode(status);
                }
            };
        });
        builder.Services.AddCapabilityRegistry(builder.Configuration);

        var app = builder.Build();
        app.MapGet("/gated/modality.photon", () => Results.Ok(new { modality = "photon" }))
            .RequireCapability(CapabilityKeys.ModalityPhoton);
        app.MapGet("/gated/modality.proton", () => Results.Ok(new { modality = "proton" }))
            .RequireCapability(CapabilityKeys.ModalityProton);

        await app.StartAsync();
        return app;
    }
}
