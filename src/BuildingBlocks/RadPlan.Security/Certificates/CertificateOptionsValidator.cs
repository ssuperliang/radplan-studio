using Microsoft.Extensions.Options;

namespace RadPlan.Security.Certificates;

/// <summary>
/// Validates certificate settings at startup so an out-of-range expiry warning window fails the
/// host with an actionable message instead of surfacing on first use of the certificate service.
/// </summary>
public sealed class CertificateOptionsValidator : IValidateOptions<CertificateOptions>
{
    public ValidateOptionsResult Validate(string? name, CertificateOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.ExpiryWarningDays is >= 0 and <= 365
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail("Certificates:ExpiryWarningDays must be between 0 and 365.");
    }
}
