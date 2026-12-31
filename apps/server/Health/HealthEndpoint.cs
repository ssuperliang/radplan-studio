using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using RadPlan.Server.Configuration;

namespace RadPlan.Server.Health;

/// <summary>
/// Liveness and readiness endpoints mapped as typed minimal APIs so they appear in the versioned
/// OpenAPI contract. Liveness ignores individual checks; readiness runs every check tagged
/// <see cref="HealthCheckTags.Ready"/>. Unhealthy reports return 503.
/// </summary>
public static class HealthEndpoint
{
    public const string LiveRoute = "/health/live";
    public const string ReadyRoute = "/health/ready";

    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(LiveRoute, (
                HealthCheckService healthChecks,
                IOptions<ServerOptions> options,
                CancellationToken cancellationToken) =>
                WriteReportAsync(healthChecks, static _ => false, options.Value, cancellationToken))
            .AllowAnonymous()
            .WithName("GetLiveness")
            .WithTags("Health")
            .Produces<HealthResponse>(StatusCodes.Status200OK)
            .Produces<HealthResponse>(StatusCodes.Status503ServiceUnavailable);

        endpoints.MapGet(ReadyRoute, (
                HealthCheckService healthChecks,
                IOptions<ServerOptions> options,
                CancellationToken cancellationToken) =>
                WriteReportAsync(
                    healthChecks,
                    registration => registration.Tags.Contains(HealthCheckTags.Ready),
                    options.Value,
                    cancellationToken))
            .AllowAnonymous()
            .WithName("GetReadiness")
            .WithTags("Health")
            .Produces<HealthResponse>(StatusCodes.Status200OK)
            .Produces<HealthResponse>(StatusCodes.Status503ServiceUnavailable);

        return endpoints;
    }

    private static async Task<IResult> WriteReportAsync(
        HealthCheckService healthChecks,
        Func<HealthCheckRegistration, bool> predicate,
        ServerOptions options,
        CancellationToken cancellationToken)
    {
        var report = await healthChecks.CheckHealthAsync(predicate, cancellationToken);

        var payload = new HealthResponse(
            Status: report.Status.ToString(),
            Service: options.Name,
            Checks: report.Entries.Select(entry => new HealthCheckEntry(
                Name: entry.Key,
                Status: entry.Value.Status.ToString(),
                Description: entry.Value.Description,
                DurationMilliseconds: Math.Round(entry.Value.Duration.TotalMilliseconds, 2))).ToArray(),
            TotalDurationMilliseconds: Math.Round(report.TotalDuration.TotalMilliseconds, 2));

        var statusCode = report.Status == HealthStatus.Unhealthy
            ? StatusCodes.Status503ServiceUnavailable
            : StatusCodes.Status200OK;

        return Results.Json(payload, statusCode: statusCode);
    }
}
