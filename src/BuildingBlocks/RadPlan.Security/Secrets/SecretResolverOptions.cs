namespace RadPlan.Security.Secrets;

/// <summary>Configuration for resolving secret references from mounted files and the environment.</summary>
public sealed class SecretResolverOptions
{
    public const string SectionName = "Secrets";

    /// <summary>Directory containing mounted secret files (for example <c>/run/secrets</c>).</summary>
    public string Directory { get; set; } = "/run/secrets";

    /// <summary>Prefix prepended to logical names when resolving environment variables.</summary>
    public string EnvironmentPrefix { get; set; } = "RADPLAN_";
}

/// <summary>Resolves secret references without exposing secret values in logs or errors.</summary>
public interface ISecretResolver
{
    /// <summary>Resolves an <c>env:</c>, <c>file:</c> or logical secret reference; throws <see cref="SecretResolutionException"/> when missing.</summary>
    SecretValue Resolve(string reference);
}
