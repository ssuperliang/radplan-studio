using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace RadPlan.Security.Authentication;

/// <summary>Environment-aware startup validation: production cannot fall back to the test-key mode.</summary>
public sealed class RadPlanAuthenticationOptionsValidator : IValidateOptions<RadPlanAuthenticationOptions>
{
    private readonly IHostEnvironment _environment;

    public RadPlanAuthenticationOptionsValidator(IHostEnvironment environment) => _environment = environment;

    public ValidateOptionsResult Validate(string? name, RadPlanAuthenticationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (!options.IsOidcMode && !options.IsDevelopmentMode)
        {
            failures.Add("Authentication:Mode must be 'Oidc' or 'Development'.");
        }

        if (string.IsNullOrWhiteSpace(options.Audience))
        {
            failures.Add("Authentication:Audience is required.");
        }

        if (string.IsNullOrWhiteSpace(options.RoleClaimType))
        {
            failures.Add("Authentication:RoleClaimType is required.");
        }

        if (options.ClockSkewSeconds is < 0 or > 300)
        {
            failures.Add("Authentication:ClockSkewSeconds must be between 0 and 300.");
        }

        if (options.IsOidcMode)
        {
            if (!Uri.TryCreate(options.Authority, UriKind.Absolute, out var authority)
                || !string.Equals(authority.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                failures.Add("Authentication:Authority must be an absolute HTTPS URL in Oidc mode.");
            }
        }

        if (options.IsDevelopmentMode)
        {
            if (_environment.IsProduction())
            {
                failures.Add("Authentication:Mode=Development is not allowed in Production; configure Oidc with an HTTPS Authority.");
            }

            if (string.IsNullOrWhiteSpace(options.SigningKey) || options.SigningKey.Length < 32)
            {
                failures.Add("Authentication:SigningKey must be at least 32 characters in Development mode.");
            }

            if (!Uri.TryCreate(options.DevelopmentIssuer, UriKind.Absolute, out _))
            {
                failures.Add("Authentication:DevelopmentIssuer must be an absolute URL in Development mode.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
