using RadPlan.Contracts.Persistence;
using RadPlan.Persistence;

namespace RadPlan.Server.Persistence;

/// <summary>
/// Reports the live database schema version and compatibility. Operational endpoint: protected by
/// authorization from T1.3.4 onward; returns <c>configured=false</c> when no database is configured.
/// </summary>
public static class SchemaEndpoint
{
    public const string Route = "/api/v1/system/schema";

    public static IEndpointRouteBuilder MapSchemaEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(
                Route,
                async (DatabaseSchemaService schemaService, CancellationToken cancellationToken) =>
                    Results.Ok(await schemaService.GetStatusAsync(cancellationToken).ConfigureAwait(false)))
            .WithName("GetSchemaStatus")
            .WithTags("System")
            .Produces<SchemaStatus>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return endpoints;
    }
}
