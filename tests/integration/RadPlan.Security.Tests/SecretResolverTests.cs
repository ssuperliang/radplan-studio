using Microsoft.Extensions.Options;
using RadPlan.Security.Secrets;
using Xunit;

namespace RadPlan.Security.Tests;

public sealed class SecretResolverTests
{
    [Fact]
    public void Resolves_explicit_environment_reference_and_redacts_value()
    {
        const string name = "RADPLAN_TEST_SECRET_ENV";
        const string value = "super-secret-environment-value";
        Environment.SetEnvironmentVariable(name, value);
        try
        {
            var resolver = new SecretResolver(Options.Create(new SecretResolverOptions()));
            var secret = resolver.Resolve($"env:{name}");

            Assert.Equal(value, secret.Reveal());
            Assert.Equal("[redacted]", secret.ToString());
            Assert.DoesNotContain(value, SecretRedactor.Redact($"failure using {value} twice {value}", [secret]), StringComparison.Ordinal);
            Assert.Equal("[redacted]", SecretRedactor.Redact(value, [secret]));
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Fact]
    public void Prefers_mounted_file_over_prefixed_environment_and_trims_newline()
    {
        var directory = Path.Combine(Path.GetTempPath(), "radplan-secrets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        Environment.SetEnvironmentVariable("RADPLAN_DB_PASSWORD", "env-password");
        try
        {
            File.WriteAllText(Path.Combine(directory, "db-password"), "file-password\n");
            var resolver = new SecretResolver(Options.Create(new SecretResolverOptions { Directory = directory }));

            Assert.Equal("file-password", resolver.Resolve("db-password").Reveal());
            Assert.Equal("file-password", resolver.Resolve("file:db-password").Reveal());

            File.Delete(Path.Combine(directory, "db-password"));
            Assert.Equal("env-password", resolver.Resolve("db-password").Reveal());
        }
        finally
        {
            Environment.SetEnvironmentVariable("RADPLAN_DB_PASSWORD", null);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Rejects_traversal_invalid_names_and_missing_secrets_without_leaking_values()
    {
        var directory = Path.Combine(Path.GetTempPath(), "radplan-secrets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var resolver = new SecretResolver(Options.Create(new SecretResolverOptions { Directory = directory }));

            var traversal = Assert.Throws<SecretResolutionException>(() => resolver.Resolve("file:../outside"));
            Assert.Equal("secret_reference_invalid", traversal.Code);
            Assert.Throws<SecretResolutionException>(() => resolver.Resolve("file:sub/dir"));
            var badEnv = Assert.Throws<SecretResolutionException>(() => resolver.Resolve("env:BAD-NAME"));
            Assert.Equal("secret_reference_invalid", badEnv.Code);

            var missing = Assert.Throws<SecretResolutionException>(() => resolver.Resolve("env:RADPLAN_TEST_MISSING_SECRET"));
            Assert.Equal("secret_not_found", missing.Code);
            Assert.Contains("RADPLAN_TEST_MISSING_SECRET", missing.Message, StringComparison.Ordinal);

            var missingFile = Assert.Throws<SecretResolutionException>(() => resolver.Resolve("file:absent"));
            Assert.Equal("secret_not_found", missingFile.Code);
            Assert.Throws<SecretResolutionException>(() => resolver.Resolve(" "));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
