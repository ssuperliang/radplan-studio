using RadPlan.Contracts.Persistence;
using RadPlan.Contracts.Security;
using RadPlan.Persistence;
using RadPlan.Security.Authorization;
using RadPlan.Server.Telemetry;

namespace RadPlan.Server.Persistence;

/// <summary>
/// Reports the live database schema version and compatibility. Operational endpoint: requires an
/// authenticated user with the <c>system.schema.read</c> permission (admin role); returns
/// <c>configured=false</c> when no database is configured.
/// </summary>
public static class SchemaEndpoint
{
    public const string Route = "/api/v1/system/schema";

    public static IEndpointRouteBuilder MapSchemaEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(
                Route,
                async (DatabaseSchemaService schemaService, CancellationToken cancellationToken) =>
                    Results.Ok(
                        await RadPlanTelemetry
                            .TrackAsync(
                                "schema_status",
                                () => schemaService.GetStatusAsync(cancellationToken),
                                cancellationToken)
                            .ConfigureAwait(false)))
            .RequirePermission(PermissionKeys.SystemSchemaRead)
            .WithName("GetSchemaStatus")
            .WithTags("System")
            .Produces<SchemaStatus>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        return endpoints;
    }
}
