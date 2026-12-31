using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace RadPlan.Persistence;

/// <summary>Readiness check: PostgreSQL must be reachable and its schema compatible with this server build.</summary>
public sealed class PostgresSchemaHealthCheck : IHealthCheck
{
    private readonly DatabaseSchemaService _schemaService;

    public PostgresSchemaHealthCheck(DatabaseSchemaService schemaService) => _schemaService = schemaService;

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var status = await _schemaService.GetStatusAsync(cancellationToken).ConfigureAwait(false);
        var data = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["configured"] = status.Configured,
            ["reachable"] = status.Reachable,
            ["compatible"] = status.Compatible,
            ["currentVersion"] = status.CurrentVersion,
            ["latestVersion"] = status.LatestVersion,
        };

        if (!status.Configured)
        {
            return HealthCheckResult.Healthy("Persistence is not configured; PostgreSQL schema check skipped.", data);
        }

        if (status.Compatible && status.Reachable)
        {
            return HealthCheckResult.Healthy($"PostgreSQL schema {status.CurrentVersion} is compatible.", data);
        }

        var description = status.Detail ?? "PostgreSQL schema is not compatible with this server build.";
        return HealthCheckResult.Unhealthy(description, data: data);
    }
}
