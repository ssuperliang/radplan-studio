using Microsoft.Extensions.Options;

namespace RadPlan.Security.Artifacts;

/// <summary>
/// Validates artifact access token settings at startup so a bad lifetime or empty signing-key
/// reference fails the host with an actionable message instead of surfacing as a runtime error on
/// the first token issuance or download.
/// </summary>
public sealed class ArtifactAccessOptionsValidator : IValidateOptions<ArtifactAccessOptions>
{
    public ValidateOptionsResult Validate(string? name, ArtifactAccessOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.SigningKeyReference))
        {
            failures.Add("ArtifactAccess:SigningKeyReference is required (for example env:RADPLAN_ARTIFACT_ACCESS_KEY).");
        }

        if (options.TokenLifetimeSeconds is < 1 or > 300)
        {
            failures.Add("ArtifactAccess:TokenLifetimeSeconds must be between 1 and 300 seconds.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
