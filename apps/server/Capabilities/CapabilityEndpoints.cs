using Microsoft.Extensions.Options;
using RadPlan.Capabilities;
using RadPlan.Contracts.Capabilities;
using RadPlan.Contracts.Errors;

namespace RadPlan.Server.Capabilities;

/// <summary>
/// Read model for site capability availability. The UI hides or disables uncommissioned
/// workflows from this endpoint while server handlers enforce the same registry through
/// <c>RequireCapability</c>, so both layers evaluate the same rules (TPS-FR-164).
/// </summary>
public static class CapabilityEndpoints
{
    public const string OverviewRoute = "/api/v1/capabilities";
    public const string DetailRoute = "/api/v1/capabilities/{capabilityKey}";

    public static IEndpointRouteBuilder MapCapabilityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(
                OverviewRoute,
                (ICapabilityRegistry registry, IOptions<CapabilityRegistryOptions> options, TimeProvider timeProvider) =>
                    Results.Ok(BuildOverview(registry, options.Value, timeProvider)))
            .AllowAnonymous()
            .WithName("ListCapabilities")
            .WithTags("Capabilities")
            .Produces<CapabilityOverview>(StatusCodes.Status200OK);

        endpoints.MapGet(
                DetailRoute,
                (string capabilityKey, ICapabilityRegistry registry) => GetCapability(capabilityKey, registry))
            .AllowAnonymous()
            .WithName("GetCapability")
            .WithTags("Capabilities")
            .Produces<CapabilityAvailability>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }

    private static CapabilityOverview BuildOverview(
        ICapabilityRegistry registry,
        CapabilityRegistryOptions options,
        TimeProvider timeProvider)
    {
        var statuses = registry.EvaluateAll().ToDictionary(status => status.Key, StringComparer.Ordinal);
        var capabilities = CapabilityCatalog.All
            .Select(definition => ToAvailability(definition, statuses[definition.Key]))
            .ToArray();

        var asOf = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        return new CapabilityOverview(options.SiteId, options.SiteName, options.Region, asOf, capabilities);
    }

    private static IResult GetCapability(string capabilityKey, ICapabilityRegistry registry)
    {
        if (!CapabilityCatalog.TryGet(capabilityKey, out var definition))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "Capability not found",
                detail: $"Capability '{capabilityKey}' is not defined in the capability catalog. Request {OverviewRoute} for the supported keys.");
        }

        return Results.Ok(ToAvailability(definition, registry.Evaluate(definition.Key)));
    }

    private static CapabilityAvailability ToAvailability(CapabilityDefinition definition, CapabilityStatus status) =>
        new(
            definition.Key,
            definition.DisplayName,
            definition.Category,
            definition.Summary,
            status.Enabled,
            status.Blockers);
}
