using Microsoft.Extensions.Options;
using RadPlan.Contracts.Versioning;
using RadPlan.Server.Configuration;

namespace RadPlan.Server.Versioning;

/// <summary>
/// Version and compatibility read model used by the client before workspace entry. It contains
/// no clinical or user data.
/// </summary>
public static class VersionEndpoint
{
    public const string Route = "/api/v1/version";
    public const string ApiVersion = "v1";

    public static IEndpointRouteBuilder MapVersionEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Route, (IOptions<ServerOptions> options) =>
            {
                var server = options.Value;
                return Results.Ok(new ServiceVersion(
                    Product: "RadPlan Studio",
                    ServerVersion: server.Version,
                    ApiVersion: ApiVersion,
                    MinimumClientVersion: server.MinimumClientVersion,
                    MinimumServerVersion: server.MinimumServerVersion));
            })
            .AllowAnonymous()
            .WithName("GetVersion")
            .WithTags("Version")
            .Produces<ServiceVersion>(StatusCodes.Status200OK);

        return endpoints;
    }
}
