using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using RadPlan.Artifacts.Storage;

namespace RadPlan.Artifacts;

/// <summary>Registers the immutable artifact store and service. Backend selected by <c>Artifacts:Backend</c>.</summary>
public static class ArtifactServiceCollectionExtensions
{
    public static IServiceCollection AddArtifacts(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<ArtifactStoreOptions>()
            .Bind(configuration.GetSection(ArtifactStoreOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<ArtifactStoreOptions>, ArtifactStoreOptionsValidator>());
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ArtifactRepository>();
        services.TryAddSingleton(sp => new ArtifactService(
            sp.GetRequiredService<IArtifactStore>(),
            sp.GetRequiredService<ArtifactRepository>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<ArtifactService>>(),
            sp));

        var backend = configuration.GetSection(ArtifactStoreOptions.SectionName)["Backend"] ?? "FileSystem";
        if (string.Equals(backend, "S3", StringComparison.OrdinalIgnoreCase))
        {
            services.TryAddSingleton<IS3BlobClient, AwsS3BlobClient>();
            services.TryAddSingleton<IArtifactStore, S3CompatibleArtifactStore>();
        }
        else
        {
            services.TryAddSingleton<IArtifactStore, FileSystemArtifactStore>();
        }

        return services;
    }
}
