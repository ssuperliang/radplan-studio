namespace RadPlan.Contracts.Capabilities;

/// <summary>Stable machine-readable reasons a capability is unavailable.</summary>
public static class CapabilityBlockerCodes
{
    public const string NotLicensed = "not_licensed";
    public const string LicenseExpired = "license_expired";
    public const string NotCommissioned = "not_commissioned";
    public const string CommissioningExpired = "commissioning_expired";
    public const string RegionNotAuthorized = "region_not_authorized";
    public const string UnknownCapability = "unknown_capability";
}

/// <summary>One prerequisite that currently prevents a capability from being used.</summary>
/// <param name="Code">Stable code from <see cref="CapabilityBlockerCodes"/>; clients branch on this.</param>
/// <param name="Message">Actionable explanation naming the missing or expired record and what to do.</param>
public sealed record CapabilityBlocker(string Code, string Message);

/// <summary>
/// Evaluated availability of one capability for the configured site. All missing prerequisites
/// are reported together so an administrator can fix a site configuration in one pass.
/// </summary>
/// <param name="Key">Capability key.</param>
/// <param name="Enabled">True only when no blocker applies.</param>
/// <param name="Blockers">Every prerequisite that is unmet; empty when enabled.</param>
public sealed record CapabilityStatus(string Key, bool Enabled, IReadOnlyList<CapabilityBlocker> Blockers);

/// <summary>
/// Read model consumed by both the HTTP API and UI to decide whether a workflow may be shown or
/// launched. The same registry is used by server-side endpoint gates, so API and UI cannot drift.
/// </summary>
/// <param name="Key">Capability key.</param>
/// <param name="DisplayName">Short human-readable name.</param>
/// <param name="Category">Grouping used by navigation.</param>
/// <param name="Summary">One-line statement of what the capability unlocks.</param>
/// <param name="Enabled">True when the capability may be used for this site.</param>
/// <param name="Blockers">Missing or expired prerequisites; empty when enabled.</param>
public sealed record CapabilityAvailability(
    string Key,
    string DisplayName,
    string Category,
    string Summary,
    bool Enabled,
    IReadOnlyList<CapabilityBlocker> Blockers);

/// <summary>Site capability read model returned by the API for UI gating.</summary>
/// <param name="SiteId">Configured site identifier.</param>
/// <param name="SiteName">Human-readable site name.</param>
/// <param name="Region">Regulatory region the site is configured for.</param>
/// <param name="AsOf">UTC date the decisions were evaluated for (licence/commissioning validity is date-based).</param>
/// <param name="Capabilities">Every catalog capability with its evaluated availability.</param>
public sealed record CapabilityOverview(
    string SiteId,
    string SiteName,
    string Region,
    DateOnly AsOf,
    IReadOnlyList<CapabilityAvailability> Capabilities);
