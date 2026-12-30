namespace RadPlan.Server.Health;

/// <summary>Tags used to select health checks for the liveness and readiness endpoints.</summary>
public static class HealthCheckTags
{
    /// <summary>Checks that must pass before the server reports itself ready to receive traffic.</summary>
    public const string Ready = "ready";
}
