using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace RadPlan.Security.Secrets;

/// <summary>
/// Resolves secret references from the process environment or a mounted secret directory. Secrets
/// are never expected in appsettings/source; reference syntax:
/// <list type="bullet">
/// <item><c>env:NAME</c> — environment variable <c>NAME</c>.</item>
/// <item><c>file:NAME</c> — simple file name under <see cref="SecretResolverOptions.Directory"/> (no path traversal).</item>
/// <item><c>NAME</c> — mounted file <c>Directory/NAME</c> first, then environment variable <c>EnvironmentPrefix + NAME</c>.</item>
/// </list>
/// Missing or malformed references fail with an actionable <see cref="SecretResolutionException"/>
/// naming the reference, never a secret value.
/// </summary>
public sealed partial class SecretResolver : ISecretResolver
{
    private readonly SecretResolverOptions _options;

    public SecretResolver(IOptions<SecretResolverOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
    }

    public SecretValue Resolve(string reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            throw new SecretResolutionException("secret_reference_invalid", "A secret reference is required.");
        }

        var trimmed = reference.Trim();
        if (trimmed.StartsWith("env:", StringComparison.Ordinal))
        {
            return FromEnvironment(trimmed["env:".Length..], trimmed);
        }

        if (trimmed.StartsWith("file:", StringComparison.Ordinal))
        {
            return FromFile(trimmed["file:".Length..], trimmed);
        }

        // Logical name: mounted file takes precedence over the prefixed environment variable.
        EnsureSimpleName(trimmed);
        var fileName = trimmed;
        if (string.IsNullOrWhiteSpace(_options.Directory))
        {
            return FromEnvironment(NormalizeEnvironmentName(_options.EnvironmentPrefix, fileName), trimmed);
        }

        var path = Path.Combine(_options.Directory, fileName);
        if (File.Exists(path))
        {
            return ReadFile(path, trimmed);
        }

        return FromEnvironment(NormalizeEnvironmentName(_options.EnvironmentPrefix, fileName), trimmed);
    }

    private SecretValue FromEnvironment(string name, string reference)
    {
        if (!EnvironmentNamePattern().IsMatch(name))
        {
            throw new SecretResolutionException(
                "secret_reference_invalid",
                $"Secret reference '{reference}' has an invalid environment variable name.");
        }

        var value = Environment.GetEnvironmentVariable(name);
        if (value is null)
        {
            throw new SecretResolutionException(
                "secret_not_found",
                $"Secret '{reference}' is not set in environment variable '{name}'.");
        }

        if (value.Length == 0)
        {
            throw new SecretResolutionException(
                "secret_not_found",
                $"Secret '{reference}' resolves to an empty value in environment variable '{name}'.");
        }

        return new SecretValue(value);
    }

    private SecretValue FromFile(string name, string reference)
    {
        EnsureSimpleName(name, reference);
        if (string.IsNullOrWhiteSpace(_options.Directory))
        {
            throw new SecretResolutionException(
                "secret_not_found",
                $"Secret '{reference}' cannot be read because Secrets:Directory is not configured.");
        }

        var root = Path.GetFullPath(_options.Directory);
        var path = Path.GetFullPath(Path.Combine(root, name));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !string.Equals(path, root, StringComparison.Ordinal))
        {
            throw new SecretResolutionException(
                "secret_reference_invalid",
                $"Secret reference '{reference}' escapes the configured secret directory.");
        }

        if (!File.Exists(path))
        {
            throw new SecretResolutionException(
                "secret_not_found",
                $"Secret '{reference}' was not found as a mounted file in the configured secret directory.");
        }

        return ReadFile(path, reference);
    }

    private static SecretValue ReadFile(string path, string reference)
    {
        try
        {
            var value = File.ReadAllText(path).TrimEnd('\r', '\n');
            if (value.Length == 0)
            {
                throw new SecretResolutionException(
                    "secret_not_found",
                    $"Secret '{reference}' resolves to an empty mounted file.");
            }

            return new SecretValue(value);
        }
        catch (SecretResolutionException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new SecretResolutionException(
                "secret_unreadable",
                $"Secret '{reference}' could not be read from its mounted file.");
        }
    }

    private static void EnsureSimpleName(string name, string? reference = null)
    {
        var label = reference ?? name;
        if (string.IsNullOrWhiteSpace(name)
            || name is "." or ".."
            || name.Contains("..", StringComparison.Ordinal)
            || !SimpleNamePattern().IsMatch(name))
        {
            throw new SecretResolutionException(
                "secret_reference_invalid",
                $"Secret reference '{label}' must be a simple file or environment name without path separators.");
        }
    }

    private static string NormalizeEnvironmentName(string prefix, string name)
    {
        var normalized = name.ToUpperInvariant()
            .Select(character => char.IsLetterOrDigit(character) ? character : '_')
            .ToArray();
        return (prefix ?? string.Empty) + new string(normalized);
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex EnvironmentNamePattern();

    [GeneratedRegex("^[A-Za-z0-9._-]+$")]
    private static partial Regex SimpleNamePattern();
}
