using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using RadPlan.Server.Configuration;

namespace RadPlan.Server.Health;

/// <summary>
/// Baseline readiness check: the host is running and its validated configuration is available.
/// Infrastructure dependencies (PostgreSQL, object storage, workers) add their own checks in later tasks.
/// </summary>
public sealed class SelfHealthCheck(IOptions<ServerOptions> options) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var server = options.Value;

        return Task.FromResult(HealthCheckResult.Healthy(
            description: "Server host is running with validated configuration.",
            data: new Dictionary<string, object> { ["service"] = server.Name }));
    }
}
