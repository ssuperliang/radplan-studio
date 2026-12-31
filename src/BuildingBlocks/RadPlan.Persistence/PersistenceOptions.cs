namespace RadPlan.Persistence;

/// <summary>Settings bound from the <c>Persistence</c> configuration section.</summary>
public sealed class PersistenceOptions
{
    public const string SectionName = "Persistence";

    /// <summary>
    /// PostgreSQL connection string. When empty the host runs without persistence (useful for
    /// contract-only hosts); deployments must set this value, for example
    /// <c>Host=postgres;Database=radplan;Username=radplan;Password=...</c>.
    /// </summary>
    public string? ConnectionString { get; set; }

    /// <summary>Apply pending migrations automatically during host startup. Off by default: schema changes are controlled operations.</summary>
    public bool ApplyMigrationsOnStartup { get; set; }

    /// <summary>Command timeout in seconds for migrations and queries.</summary>
    public int CommandTimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Default time-to-live in seconds for clinical edit leases (F2.1 T2.1.5). Requests may pass
    /// an explicit TTL; it is clamped into the same 30–3600 range. Expiry is evaluated lazily at
    /// acquire/renew/write time — no background sweeper.
    /// </summary>
    public int ClinicalEditLeaseDefaultTtlSeconds { get; set; } = 300;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ConnectionString);
}
