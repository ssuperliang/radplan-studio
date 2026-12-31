using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Options;
using RadPlan.Security.Authentication;
using Xunit;

namespace RadPlan.Security.Tests;

public sealed class AuthenticationOptionsValidatorTests
{
    [Fact]
    public void Production_rejects_development_signing_key_mode()
    {
        var validator = new RadPlanAuthenticationOptionsValidator(Environment(Environments.Production));
        var result = validator.Validate(null, new RadPlanAuthenticationOptions
        {
            Mode = "Development",
            SigningKey = "0123456789012345678901234567890123456789",
            Audience = "radplan-api",
        });

        Assert.True(result.Failed);
        Assert.Contains("not allowed in Production", result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Oidc_mode_requires_https_authority()
    {
        var validator = new RadPlanAuthenticationOptionsValidator(Environment(Environments.Production));
        var result = validator.Validate(null, new RadPlanAuthenticationOptions
        {
            Mode = "Oidc",
            Authority = "http://identity.example.com",
            Audience = "radplan-api",
        });

        Assert.True(result.Failed);
        Assert.Contains("Authority", result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Development_mode_requires_long_signing_key()
    {
        var validator = new RadPlanAuthenticationOptionsValidator(Environment(Environments.Development));
        var result = validator.Validate(null, new RadPlanAuthenticationOptions
        {
            Mode = "Development",
            SigningKey = "too-short",
            Audience = "radplan-api",
        });

        Assert.True(result.Failed);
        Assert.Contains("SigningKey", result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Valid_configurations_pass()
    {
        var production = new RadPlanAuthenticationOptionsValidator(Environment(Environments.Production));
        Assert.True(production.Validate(null, new RadPlanAuthenticationOptions
        {
            Mode = "Oidc",
            Authority = "https://identity.example.com/realms/radplan",
            Audience = "radplan-api",
        }).Succeeded);

        var development = new RadPlanAuthenticationOptionsValidator(Environment(Environments.Development));
        Assert.True(development.Validate(null, new RadPlanAuthenticationOptions
        {
            Mode = "Development",
            SigningKey = "0123456789012345678901234567890123456789",
            Audience = "radplan-api",
        }).Succeeded);
    }

    [Fact]
    public void Role_catalog_normalizes_known_roles_and_ignores_unknown_roles()
    {
        var options = new RadPlanAuthenticationOptions
        {
            Mode = "Development",
            SigningKey = "0123456789012345678901234567890123456789",
            Audience = "radplan-api",
        };
        var validator = new RadPlanAuthenticationOptionsValidator(Environment(Environments.Development));
        var result = validator.Validate(null, options);

        Assert.True(result.Succeeded);
        Assert.Equal(new[] { "admin", "physician", "physicist", "planner" }.OrderBy(role => role).ToArray(), RadPlan.Contracts.Security.RadPlanRoleKeys.All.OrderBy(role => role).ToArray());
        Assert.False(RadPlan.Contracts.Security.RadPlanRoleKeys.TryNormalize("superuser", out _));
    }

    private static IHostEnvironment Environment(string name) => new HostingEnvironment
    {
        EnvironmentName = name,
        ApplicationName = "RadPlan.Security.Tests",
    };
}
