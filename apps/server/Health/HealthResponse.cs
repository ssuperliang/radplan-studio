namespace RadPlan.Server.Health;

/// <summary>Health report payload returned by the liveness and readiness probes.</summary>
public sealed record HealthResponse(
    string Status,
    string Service,
    HealthCheckEntry[] Checks,
    double TotalDurationMilliseconds);

/// <summary>One health check result inside <see cref="HealthResponse"/>.</summary>
public sealed record HealthCheckEntry(
    string Name,
    string Status,
    string? Description,
    double DurationMilliseconds);
