using Microsoft.AspNetCore.Mvc.Testing;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using RadPlan.Artifacts;
using RadPlan.Contracts.Artifacts;
using RadPlan.Persistence;
using RadPlan.Security.Authentication;
using Xunit;

namespace RadPlan.Server.Tests;

public sealed class SecretAndArtifactHostTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "radplan-host-artifacts-" + Guid.NewGuid().ToString("N"));
    private readonly string _secrets = Path.Combine(Path.GetTempPath(), "radplan-host-secrets-" + Guid.NewGuid().ToString("N"));

    public SecretAndArtifactHostTests()
    {
        Directory.CreateDirectory(_secrets);
        File.WriteAllText(Path.Combine(_secrets, "artifact-access.key"), "host-artifact-access-signing-key-0123456789abcdef");
    }

    [Fact]
    public async Task Api_responses_are_marked_no_store_and_nosniff()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = CreateFactory(database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        using var client = factory.CreateClient();

        using var anonymous = await client.GetAsync("/api/v1/session");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Contains("no-store", anonymous.Headers.CacheControl?.ToString(), StringComparison.Ordinal);
        Assert.Equal("nosniff", anonymous.Headers.GetValues("X-Content-Type-Options").Single());

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TestAuthentication.CreateToken(subject: "header-user", roles: ["admin"]));
        using var session = await client.GetAsync("/api/v1/session");
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        Assert.Contains("no-store", session.Headers.CacheControl?.ToString(), StringComparison.Ordinal);
        Assert.Contains("no-cache", session.Headers.Pragma?.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Planner_issues_short_lived_token_and_downloads_artifact_with_no_store_headers()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = CreateFactory(database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        var content = Encoding.UTF8.GetBytes("DICOM-like artifact bytes");
        var document = await factory.Services.GetRequiredService<ArtifactService>()
            .PublishAsync(new MemoryStream(content), "application/dicom");

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TestAuthentication.CreateToken(subject: "artifact-planner", roles: ["planner"]));

        using var issue = await client.PostAsync($"/api/v1/artifacts/{document.Sha256}/access-tokens", content: null);
        var issueBody = await issue.Content.ReadAsStringAsync();
        Assert.True(issue.StatusCode == HttpStatusCode.OK, issueBody);
        var grant = JsonSerializer.Deserialize<ArtifactAccessGrant>(issueBody, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(grant);
        Assert.Equal(document.Sha256, grant!.Sha256);
        Assert.False(string.IsNullOrWhiteSpace(grant.Token));
        Assert.InRange(grant.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(20), DateTimeOffset.UtcNow.AddSeconds(90));

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/artifacts/{document.Sha256}");
        request.Headers.Add("X-RadPlan-Artifact-Token", grant.Token);
        using var download = await client.SendAsync(request);
        var downloaded = await download.Content.ReadAsByteArrayAsync();
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(content, downloaded);
        Assert.Equal("application/octet-stream", download.Content.Headers.ContentType?.MediaType);
        Assert.Contains("no-store", download.Headers.CacheControl?.ToString(), StringComparison.Ordinal);
        Assert.Equal("nosniff", download.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task Admin_without_clinical_artifact_permission_is_denied_issuance_and_download()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = CreateFactory(database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TestAuthentication.CreateToken(subject: "artifact-admin", roles: ["admin"]));
        var hash = new string('a', 64);

        using var issue = await client.PostAsync($"/api/v1/artifacts/{hash}/access-tokens", content: null);
        Assert.Equal(HttpStatusCode.Forbidden, issue.StatusCode);
        using var issueJson = JsonDocument.Parse(await issue.Content.ReadAsStringAsync());
        Assert.Equal("forbidden", issueJson.RootElement.GetProperty("code").GetString());
        Assert.Equal("artifact.read", issueJson.RootElement.GetProperty("permission").GetString());

        using var download = await client.GetAsync($"/api/v1/artifacts/{hash}");
        Assert.Equal(HttpStatusCode.Forbidden, download.StatusCode);
    }

    [Fact]
    public async Task Download_denies_missing_tampered_mismatched_tokens_and_unknown_artifacts()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = CreateFactory(database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        var artifacts = factory.Services.GetRequiredService<ArtifactService>();
        var first = await artifacts.PublishAsync(new MemoryStream(Encoding.UTF8.GetBytes("first")), "application/dicom");
        var second = await artifacts.PublishAsync(new MemoryStream(Encoding.UTF8.GetBytes("second")), "application/dicom");

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TestAuthentication.CreateToken(subject: "artifact-alice", roles: ["planner"]));
        using var issue = await client.PostAsync($"/api/v1/artifacts/{first.Sha256}/access-tokens", content: null);
        var grant = JsonSerializer.Deserialize<ArtifactAccessGrant>(
            await issue.Content.ReadAsStringAsync(),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        using var missingHeader = await client.GetAsync($"/api/v1/artifacts/{first.Sha256}");
        Assert.Equal(HttpStatusCode.Unauthorized, missingHeader.StatusCode);
        using var missingJson = JsonDocument.Parse(await missingHeader.Content.ReadAsStringAsync());
        Assert.Equal("unauthorized", missingJson.RootElement.GetProperty("code").GetString());

        using var tamperedRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/artifacts/{first.Sha256}");
        tamperedRequest.Headers.Add("X-RadPlan-Artifact-Token", grant.Token + "x");
        using var tampered = await client.SendAsync(tamperedRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, tampered.StatusCode);

        using var wrongArtifactRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/artifacts/{second.Sha256}");
        wrongArtifactRequest.Headers.Add("X-RadPlan-Artifact-Token", grant.Token);
        using var wrongArtifact = await client.SendAsync(wrongArtifactRequest);
        Assert.Equal(HttpStatusCode.Forbidden, wrongArtifact.StatusCode);
        using var wrongArtifactJson = JsonDocument.Parse(await wrongArtifact.Content.ReadAsStringAsync());
        Assert.Equal("forbidden", wrongArtifactJson.RootElement.GetProperty("code").GetString());

        // A token issued to one user cannot be used with another user's session.
        using var bobClient = factory.CreateClient();
        bobClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TestAuthentication.CreateToken(subject: "artifact-bob", roles: ["planner"]));
        using var wrongUserRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/artifacts/{first.Sha256}");
        wrongUserRequest.Headers.Add("X-RadPlan-Artifact-Token", grant.Token);
        using var wrongUser = await bobClient.SendAsync(wrongUserRequest);
        Assert.Equal(HttpStatusCode.Forbidden, wrongUser.StatusCode);

        // Valid signature for an unknown hash reaches the store check and returns artifact_not_found.
        var unknownHash = new string('c', 64);
        using var unknownIssue = await client.PostAsync($"/api/v1/artifacts/{unknownHash}/access-tokens", content: null);
        var unknownGrant = JsonSerializer.Deserialize<ArtifactAccessGrant>(
            await unknownIssue.Content.ReadAsStringAsync(),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        using var unknownRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/artifacts/{unknownHash}");
        unknownRequest.Headers.Add("X-RadPlan-Artifact-Token", unknownGrant.Token);
        using var unknown = await client.SendAsync(unknownRequest);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        using var unknownJson = JsonDocument.Parse(await unknown.Content.ReadAsStringAsync());
        Assert.Equal("artifact_not_found", unknownJson.RootElement.GetProperty("code").GetString());

        using var invalidHash = await client.PostAsync("/api/v1/artifacts/not-a-hash/access-tokens", content: null);
        Assert.Equal(HttpStatusCode.BadRequest, invalidHash.StatusCode);
    }

    [Fact]
    public async Task Missing_artifact_access_signing_key_fails_closed_with_service_unavailable()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TestAuthentication.CreateToken(subject: "artifact-nokey", roles: ["planner"]));

        using var issue = await client.PostAsync($"/api/v1/artifacts/{new string('d', 64)}/access-tokens", content: null);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, issue.StatusCode);
        using var json = JsonDocument.Parse(await issue.Content.ReadAsStringAsync());
        Assert.Equal("service_unavailable", json.RootElement.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("ArtifactAccess:TokenLifetimeSeconds", "0", "ArtifactAccess:TokenLifetimeSeconds")]
    [InlineData("ArtifactAccess:SigningKeyReference", " ", "ArtifactAccess:SigningKeyReference")]
    [InlineData("Certificates:ExpiryWarningDays", "366", "Certificates:ExpiryWarningDays")]
    public void Startup_rejects_invalid_security_options_with_actionable_message(string key, string value, string expectedMessage)
    {
        // ValidateOnStart surfaces option validation failures through IStartupValidator while the
        // host is starting. Driving the failure through WebApplicationFactory.CreateClient() races
        // with host disposal and can observe an ObjectDisposedException instead of the actionable
        // validation message. Exercise the production security registration and startup validator
        // directly (same approach as ServerHostTests.Invalid_server_version_configuration_fails_startup).
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Authentication:Mode"] = "Development",
                ["Authentication:SigningKey"] = TestAuthentication.SigningKey,
                ["Authentication:DevelopmentIssuer"] = TestAuthentication.Issuer,
                ["Authentication:Audience"] = TestAuthentication.Audience,
                ["Authentication:RoleClaimType"] = "role",
                [key] = value,
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRadPlanSecurity(configuration, new TestHostEnvironment());

        using var provider = services.BuildServiceProvider();
        var validator = provider.GetRequiredService<IStartupValidator>();

        var exception = Record.Exception(validator.Validate);

        Assert.NotNull(exception);
        Assert.Contains(expectedMessage, exception!.ToString(), StringComparison.Ordinal);
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;

        public string ApplicationName { get; set; } = "RadPlan.Server.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private WebApplicationFactory<Program> CreateFactory(string connectionString) =>
        TestAuthentication.CreateFactory(
            connectionString: connectionString,
            artifactsRoot: _root,
            extraConfiguration: new Dictionary<string, string?>
            {
                ["Secrets:Directory"] = _secrets,
                ["ArtifactAccess:SigningKeyReference"] = "file:artifact-access.key",
            });

    private static async Task ApplyMigrationsAsync(WebApplicationFactory<Program> factory)
    {
        using var scope = factory.Services.CreateScope();
        Assert.True((await scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync()).Compatible);
    }

    public void Dispose()
    {
        foreach (var directory in new[] { _root, _secrets })
        {
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            }
            catch
            {
                // best effort cleanup
            }
        }
    }
}
