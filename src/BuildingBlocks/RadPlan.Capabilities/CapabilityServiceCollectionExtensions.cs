using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using RadPlan.Contracts.Capabilities;

namespace RadPlan.Capabilities;

/// <summary>Composition helpers for the site capability registry.</summary>
public static class CapabilityServiceCollectionExtensions
{
    /// <summary>
    /// Registers the site capability registry from the <c>Capabilities</c> configuration section.
    /// Options are validated at startup so an invalid site configuration fails fast.
    /// </summary>
    public static IServiceCollection AddCapabilityRegistry(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<CapabilityRegistryOptions>()
            .Bind(configuration.GetSection(CapabilityRegistryOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<CapabilityRegistryOptions>, CapabilityRegistryOptionsValidator>());
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ICapabilityRegistry, CapabilityRegistry>();
        return services;
    }
}
