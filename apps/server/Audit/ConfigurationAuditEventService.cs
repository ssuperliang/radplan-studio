using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RadPlan.Audit;
using RadPlan.Contracts.Audit;
using RadPlan.Contracts.Persistence;
using RadPlan.Persistence;
using RadPlan.Server.Configuration;

namespace RadPlan.Server.Audit;

/// <summary>
/// Records one <c>system.configuration_applied</c> audit event at host startup (T1.5.3): the
/// effective configuration is fingerprinted — environment, service version, expected schema
/// version — with no secret or connection values.
///
/// Deliberate scope of "fail closed": the audit schema is enforced by the readiness health check
/// (the <c>audit</c> readiness check reports unhealthy for a missing/incompatible schema, so
/// traffic is not served) and by <see cref="AuditTrail.AppendAsync"/> throwing on every append.
/// Contract-only hosts without persistence skip the startup event; a degraded audit store at
/// startup is logged as an error instead of crashing the host, keeping the readiness gate the
/// single traffic-control point.
/// </summary>
public sealed class ConfigurationAuditEventService(
    IServiceProvider services,
    IOptions<AuditTrailOptions> options,
    IOptions<ServerOptions> version,
    IOptions<PersistenceOptions> persistence,
    IHostEnvironment environment,
    ILogger<ConfigurationAuditEventService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        // Contract-only/dev hosts without persistence have no audit trail at all. Check the
        // configuration (not an instance): constructing the factory without a connection string
        // throws by design.
        if (!persistence.Value.IsConfigured)
        {
            return;
        }

        try
        {
            var auditTrail = services.GetRequiredService<IAuditTrail>();
            await auditTrail.AppendAsync(
                new AuditEventDraft
                {
                    Action = AuditActions.SystemConfigurationApplied,
                    ActorIdentity = "system",
                    Outcome = "ok",
                    Payload = new Dictionary<string, object?>
                    {
                        ["environment"] = environment.EnvironmentName,
                        ["service_version"] = version.Value.Version,
                        ["expected_schema_version"] = SchemaCatalog.CurrentVersion,
                    },
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (AuditTrailUnavailableException exception)
        {
            logger.LogError(
                exception,
                "Audit trail is enabled but the audit schema is unavailable at startup; the readiness check will " +
                "report unhealthy and traffic must not be served. Apply migrations or set Audit:Enabled=false for contract-only hosts.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
