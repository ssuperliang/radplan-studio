using System.Net;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Artifacts;
using RadPlan.Contracts.Artifacts;
using RadPlan.Persistence;
using Xunit;

namespace RadPlan.Server.Tests;

public sealed class ArtifactsHostTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "radplan-host-artifacts-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Configured_host_publishes_and_reads_verified_artifact_metadata()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Persistence:ConnectionString"] = database.ConnectionString,
                    ["Artifacts:Backend"] = "FileSystem",
                    ["Artifacts:RootDirectory"] = _root,
                })));

        using (var scope = factory.Services.CreateScope())
        {
            var schema = scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>();
            Assert.True((await schema.ApplyMigrationsAsync()).Compatible);
        }

        using var client = factory.CreateClient();
        var service = factory.Services.GetRequiredService<ArtifactService>();
        var content = Encoding.UTF8.GetBytes("host artifact");
        var document = await service.PublishAsync(new MemoryStream(content), "application/dicom");

        await using var stream = await service.OpenReadAsync(document.Sha256);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        Assert.Equal(content, copy.ToArray());

        var record = await factory.Services.GetRequiredService<ArtifactRepository>().GetAsync(document.Sha256);
        Assert.NotNull(record);
        Assert.Equal(ArtifactStates.Published, record!.State);
        using var response = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // best effort
        }
    }
}
