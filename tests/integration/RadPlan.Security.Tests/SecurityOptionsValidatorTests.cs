using Microsoft.Extensions.Options;
using RadPlan.Security.Artifacts;
using RadPlan.Security.Certificates;
using Xunit;

namespace RadPlan.Security.Tests;

public sealed class SecurityOptionsValidatorTests
{
    [Fact]
    public void Artifact_access_validator_requires_reference_and_bounded_lifetime()
    {
        var validator = new ArtifactAccessOptionsValidator();

        Assert.True(validator.Validate(null, ValidArtifactAccess()).Succeeded);

        var missingReference = validator.Validate(null, new ArtifactAccessOptions
        {
            SigningKeyReference = " ",
            TokenLifetimeSeconds = 60,
        });
        Assert.True(missingReference.Failed);
        Assert.Contains("ArtifactAccess:SigningKeyReference", missingReference.FailureMessage, StringComparison.Ordinal);

        var badLifetime = validator.Validate(null, new ArtifactAccessOptions
        {
            SigningKeyReference = "env:RADPLAN_ARTIFACT_ACCESS_KEY",
            TokenLifetimeSeconds = 301,
        });
        Assert.True(badLifetime.Failed);
        Assert.Contains("ArtifactAccess:TokenLifetimeSeconds", badLifetime.FailureMessage, StringComparison.Ordinal);

        var both = validator.Validate(null, new ArtifactAccessOptions
        {
            SigningKeyReference = "",
            TokenLifetimeSeconds = 0,
        });
        Assert.True(both.Failed);
        Assert.Contains("ArtifactAccess:SigningKeyReference", both.FailureMessage, StringComparison.Ordinal);
        Assert.Contains("ArtifactAccess:TokenLifetimeSeconds", both.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Certificate_validator_bounds_expiry_warning_window()
    {
        var validator = new CertificateOptionsValidator();

        Assert.True(validator.Validate(null, new CertificateOptions { ExpiryWarningDays = 0 }).Succeeded);
        Assert.True(validator.Validate(null, new CertificateOptions { ExpiryWarningDays = 365 }).Succeeded);

        var negative = validator.Validate(null, new CertificateOptions { ExpiryWarningDays = -1 });
        Assert.True(negative.Failed);
        Assert.Contains("Certificates:ExpiryWarningDays", negative.FailureMessage, StringComparison.Ordinal);

        var tooLarge = validator.Validate(null, new CertificateOptions { ExpiryWarningDays = 366 });
        Assert.True(tooLarge.Failed);
        Assert.Contains("Certificates:ExpiryWarningDays", tooLarge.FailureMessage, StringComparison.Ordinal);
    }

    private static ArtifactAccessOptions ValidArtifactAccess() => new()
    {
        SigningKeyReference = "env:RADPLAN_ARTIFACT_ACCESS_KEY",
        TokenLifetimeSeconds = 60,
    };
}
