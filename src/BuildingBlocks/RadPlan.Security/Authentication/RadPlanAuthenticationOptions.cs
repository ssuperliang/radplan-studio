using System.ComponentModel.DataAnnotations;

namespace RadPlan.Security.Authentication;

/// <summary>
/// Settings bound from the <c>Authentication</c> section. Production uses <c>Oidc</c> with an
/// HTTPS authority; <c>Development</c> is a symmetric-key test mode that startup validation
/// rejects outside non-production environments.
/// </summary>
public sealed class RadPlanAuthenticationOptions
{
    public const string SectionName = "Authentication";

    /// <summary><c>Oidc</c> (default) or <c>Development</c> (non-production tests only).</summary>
    [Required]
    public string Mode { get; set; } = "Oidc";

    /// <summary>OIDC authority (issuer) URL; required in Oidc mode and must be HTTPS.</summary>
    public string? Authority { get; set; }

    /// <summary>Expected access-token audience; required.</summary>
    [Required(AllowEmptyStrings = false)]
    public string Audience { get; set; } = "radplan-api";

    /// <summary>Require HTTPS for OIDC metadata retrieval in Oidc mode.</summary>
    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>Allowed clock skew for token lifetime validation (0–300 seconds).</summary>
    [Range(0, 300)]
    public int ClockSkewSeconds { get; set; } = 30;

    /// <summary>Claim type carrying role values; multiple claims may be present.</summary>
    [Required(AllowEmptyStrings = false)]
    public string RoleClaimType { get; set; } = "role";

    /// <summary>Development-mode symmetric signing key (minimum 32 characters); never allowed in Production.</summary>
    public string? SigningKey { get; set; }

    /// <summary>Development-mode token issuer.</summary>
    public string? DevelopmentIssuer { get; set; } = "https://radplan.local/dev";

    public bool IsDevelopmentMode => string.Equals(Mode, "Development", StringComparison.OrdinalIgnoreCase);

    public bool IsOidcMode => string.Equals(Mode, "Oidc", StringComparison.OrdinalIgnoreCase);
}
