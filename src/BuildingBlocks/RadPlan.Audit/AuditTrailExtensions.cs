using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace RadPlan.Audit;

/// <summary>
/// Registration for the audit trail (T1.5.3). Binds and validates the <c>Audit</c> configuration
/// section, registers <see cref="IAuditTrail"/> (fail closed: append/verify/list throw
/// <see cref="AuditTrailUnavailableException"/> when the schema is missing) and adds a
/// readiness health check for the audit schema.
/// </summary>
public static class AuditTrailExtensions
{
    public static IServiceCollection AddAuditTrail(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services
            .AddOptions<AuditTrailOptions>()
            .Bind(configuration.GetSection(AuditTrailOptions.SectionName))
            .ValidateOnStart();

        services.AddSingleton<IValidateOptions<AuditTrailOptions>, AuditTrailOptionsValidator>();

        services.AddSingleton<IAuditTrail, AuditTrail>();

        services.AddHealthChecks()
            .AddCheck<AuditSchemaHealthCheck>("audit", tags: ["ready"]);

        return services;
    }
}

/// <summary>
/// Readiness check for the audit trail: when audit is enabled and persistence is configured, the
/// <c>audit.audit_events</c> and <c>audit.audit_chain_state</c> tables must exist; a missing or
/// incompatible schema fails readiness instead of silently disabling the trail. Contract-only
/// hosts without persistence report healthy with the schema check skipped (matching the
/// PostgreSQL readiness check).
/// </summary>
public sealed class AuditSchemaHealthCheck(IServiceProvider services, IOptions<AuditTrailOptions> options)
    : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        if (!options.Value.Enabled)
        {
            return HealthCheckResult.Healthy("Audit trail is disabled by configuration.");
        }

        // Contract-only/dev hosts without persistence have no audit trail; skip like the
        // PostgreSQL readiness check does. The factory is resolved lazily because constructing it
        // without a connection string throws by design.
        var configured = services.GetRequiredService<IOptions<RadPlan.Persistence.PersistenceOptions>>().Value.IsConfigured;
        if (!configured)
        {
            return HealthCheckResult.Healthy("Persistence is not configured; audit schema check skipped.");
        }

        try
        {
            var contextFactory = services.GetRequiredService<IDbContextFactory<RadPlan.Persistence.RadPlanDbContext>>();
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            const string existsSql =
                "SELECT COUNT(*) = 2 AS \"Value\" FROM information_schema.tables " +
                "WHERE table_schema = 'audit' AND table_name IN ('audit_events', 'audit_chain_state')";
            var exists = await db.Database
                .SqlQueryRaw<bool>(existsSql)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

            return exists
                ? HealthCheckResult.Healthy("Audit schema present.")
                : HealthCheckResult.Unhealthy("Audit schema is missing or incompatible; apply migrations (audit.audit_events / audit.audit_chain_state).");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("Audit schema check could not reach the database.", exception);
        }
    }
}
