namespace RadPlan.Capabilities;

/// <summary>
/// Site capability configuration bound from the <c>Capabilities</c> configuration section.
/// Licences, commissioning records and regional authorizations are configuration at this stage;
/// a commissioned-site administration API replaces the source in later work items without
/// changing <c>ICapabilityRegistry</c> consumers.
/// </summary>
public sealed class CapabilityRegistryOptions
{
    public const string SectionName = "Capabilities";

    /// <summary>Stable site identifier (for example a hospital/site code).</summary>
    public string SiteId { get; set; } = string.Empty;

    /// <summary>Human-readable site name shown in administration views.</summary>
    public string SiteName { get; set; } = string.Empty;

    /// <summary>Regulatory region the site operates in.</summary>
    public string Region { get; set; } = string.Empty;

    /// <summary>
    /// Capability keys the configured <see cref="Region"/> is authorized to offer. Only consulted
    /// for catalog capabilities that require regional authorization.
    /// </summary>
    public string[] RegionAuthorizedCapabilities { get; set; } = [];

    /// <summary>Licence entitlements purchased for the site.</summary>
    public LicenseEntitlementOptions[] Licenses { get; set; } = [];

    /// <summary>Commissioning records proving machines, engines and interfaces were accepted.</summary>
    public CommissioningRecordOptions[] Commissioning { get; set; } = [];
}

/// <summary>A licence and the capability keys it entitles the site to use.</summary>
public sealed class LicenseEntitlementOptions
{
    public string Id { get; set; } = string.Empty;

    public string[] Capabilities { get; set; } = [];

    /// <summary>Last day the licence is valid (inclusive, UTC date); null means no expiry.</summary>
    public DateOnly? ExpiresOn { get; set; }
}

/// <summary>Commissioning evidence for one capability on a machine, engine or interface.</summary>
public sealed class CommissioningRecordOptions
{
    public string Id { get; set; } = string.Empty;

    public string Capability { get; set; } = string.Empty;

    /// <summary>Machine, engine model/version or interface the record applies to.</summary>
    public string Reference { get; set; } = string.Empty;

    /// <summary>Date commissioning was accepted (UTC); the capability is not usable before it.</summary>
    public DateOnly CommissionedOn { get; set; }

    /// <summary>Last day the commissioning is valid (inclusive, UTC date); null means no expiry.</summary>
    public DateOnly? ExpiresOn { get; set; }
}
