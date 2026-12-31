using Xunit;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Artifacts.Storage;
using RadPlan.Contracts.Artifacts;
using RadPlan.Persistence;

namespace RadPlan.Artifacts.Tests;

public sealed class ArtifactServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "radplan-artifact-service-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Publish_persists_metadata_opens_verified_stream_and_quarantines_corruption()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        var schema = provider.GetRequiredService<DatabaseSchemaService>();
        Assert.True((await schema.ApplyMigrationsAsync()).Compatible);
        var service = provider.GetRequiredService<ArtifactService>();

        var content = Encoding.UTF8.GetBytes("patient image bytes");
        var document = await service.PublishAsync(new MemoryStream(content), "application/dicom");
        Assert.Equal(content.Length, document.ByteLength);

        var record = await provider.GetRequiredService<ArtifactRepository>().GetAsync(document.Sha256);
        Assert.NotNull(record);
        Assert.Equal(ArtifactStates.Published, record!.State);
        Assert.Equal($"sha256/{document.Sha256}/content", record.StorageKey);

        await using (var stream = await service.OpenReadAsync(document.Sha256))
        {
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            Assert.Equal(content, copy.ToArray());
        }

        var storedPath = Path.Combine(_root, "sha256", document.Sha256, "content");
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(storedPath, FileAttributes.Normal);
        }
        else
        {
            File.SetUnixFileMode(storedPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        await File.WriteAllBytesAsync(storedPath, Encoding.UTF8.GetBytes("corrupted"));

        await Assert.ThrowsAsync<ArtifactIntegrityException>(() => service.OpenReadAsync(document.Sha256));
        record = await provider.GetRequiredService<ArtifactRepository>().GetAsync(document.Sha256);
        Assert.Equal(ArtifactStates.Quarantined, record!.State);
        await Assert.ThrowsAsync<ArtifactIntegrityException>(() => service.OpenReadAsync(document.Sha256));

        var verification = await service.VerifyAsync(document.Sha256);
        Assert.False(verification.Valid);
    }

    private ServiceProvider BuildProvider(string connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Persistence:ConnectionString"] = connectionString,
                ["Artifacts:Backend"] = "FileSystem",
                ["Artifacts:RootDirectory"] = _root,
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPersistence(configuration);
        services.AddArtifacts(configuration);
        return services.BuildServiceProvider();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                if (!OperatingSystem.IsWindows())
                {
                    foreach (var file in Directory.GetFiles(_root, "*", SearchOption.AllDirectories))
                    {
                        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    }
                }

                Directory.Delete(_root, recursive: true);
            }
        }
        catch
        {
            // best effort test cleanup
        }
    }
}
