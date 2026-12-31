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

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ConnectionString);
}
