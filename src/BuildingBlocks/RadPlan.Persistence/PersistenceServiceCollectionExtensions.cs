using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using RadPlan.Persistence.Clinical;
using RadPlan.Persistence.Workspace;

namespace RadPlan.Persistence;

/// <summary>Registers the PostgreSQL persistence foundation. Persistence is optional at boot; when a connection string is configured the context factory and schema service are active.</summary>
public static class PersistenceServiceCollectionExtensions
{
    public static IServiceCollection AddPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<PersistenceOptions>()
            .Bind(configuration.GetSection(PersistenceOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<PersistenceOptions>, PersistenceOptionsValidator>());
        services.TryAddSingleton(TimeProvider.System);

        // The factory resolves options lazily from DI so test hosts and configuration providers that
        // are applied after service registration still configure the same context.
        services.AddDbContextFactory<RadPlanDbContext>((serviceProvider, builder) =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<PersistenceOptions>>().Value;
            if (!options.IsConfigured)
            {
                throw new InvalidOperationException(
                    "Persistence is not configured. Set Persistence:ConnectionString before using the database context.");
            }

            builder.UseNpgsql(
                options.ConnectionString,
                npgsql =>
                {
                    npgsql.MigrationsAssembly(typeof(RadPlanDbContext).Assembly.FullName);
                    npgsql.CommandTimeout(options.CommandTimeoutSeconds);
                });
        });

        services.TryAddSingleton<DatabaseSchemaService>();

        // Canonical clinical graph services (F2.1). Stateless over the context factory; one
        // instance per request would only add allocation, so they are singletons like
        // DatabaseSchemaService.
        services.TryAddSingleton<PatientIdentityService>();
        services.TryAddSingleton<ClinicalGraphService>();
        services.TryAddSingleton<ClinicalRevisionService>();
        services.TryAddSingleton<DependencyInvalidationService>();
        services.TryAddSingleton<ClinicalEditLeaseService>();
        services.TryAddSingleton<PlanCompatibilityService>();

        // Staged import pipeline (F2.2 T2.2.4): quarantine → parse → identity → references →
        // preview → atomic publish. Stateless over the context factory, same as the F2.1 services.
        services.TryAddSingleton<ImportStagingService>();
        services.TryAddSingleton<ImportPublishService>();

        // Interoperability contracts (F2.3): capability profile recording + pre-flight enforcement.
        services.TryAddSingleton<ConnectorCapabilityProfileService>();
        services.TryAddSingleton<OutboundTransferJournalService>();

        // Patient/course explorer read model (F2.4 T2.4.1): read-only projection of the graph.
        services.TryAddSingleton<PatientExplorerService>();

        // Versioned workspace navigation state (F2.4 T2.4.5, IF-15): presentation only.
        services.TryAddSingleton<WorkspaceSnapshotService>();

        // Durable clinical draft edit command journal (F2.5 T2.5.2).
        services.TryAddSingleton<WorkspaceCommandJournalService>();
        services.TryAddSingleton<WorkspaceRecoveryService>();
        services.TryAddSingleton<ClinicalRevisionFreshnessService>();
        return services;
    }
}
