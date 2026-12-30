using System.Globalization;
using Microsoft.Extensions.Options;
using RadPlan.Contracts.Capabilities;

namespace RadPlan.Capabilities;

/// <summary>
/// Validates the <c>Capabilities</c> section at startup. Configuration mistakes (unknown keys,
/// malformed records) fail the host fast with a list of actionable messages instead of silently
/// disabling or enabling clinical functionality.
/// </summary>
public sealed class CapabilityRegistryOptionsValidator : IValidateOptions<CapabilityRegistryOptions>
{
    public ValidateOptionsResult Validate(string? name, CapabilityRegistryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.SiteId))
        {
            failures.Add("Capabilities:SiteId is required and must identify the commissioned site.");
        }

        if (string.IsNullOrWhiteSpace(options.SiteName))
        {
            failures.Add("Capabilities:SiteName is required.");
        }

        if (string.IsNullOrWhiteSpace(options.Region))
        {
            failures.Add("Capabilities:Region is required (regulatory region used for capability authorization).");
        }

        var regionAuthorized = options.RegionAuthorizedCapabilities ?? [];
        for (var i = 0; i < regionAuthorized.Length; i++)
        {
            if (!CapabilityCatalog.TryGet(regionAuthorized[i], out _))
            {
                failures.Add(
                    $"Capabilities:RegionAuthorizedCapabilities[{i}] = '{regionAuthorized[i]}' is not a known capability key. Use a key from {nameof(CapabilityKeys)}.");
            }
        }

        var licenses = options.Licenses ?? [];
        var licenseIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < licenses.Length; i++)
        {
            var license = licenses[i];
            var prefix = $"Capabilities:Licenses[{i}]";
            if (string.IsNullOrWhiteSpace(license.Id))
            {
                failures.Add($"{prefix}:Id is required.");
            }
            else if (!licenseIds.Add(license.Id))
            {
                failures.Add($"{prefix}:Id '{license.Id}' is duplicated; each licence needs a unique id.");
            }

            var capabilities = license.Capabilities ?? [];
            if (capabilities.Length == 0)
            {
                failures.Add($"{prefix}:Capabilities must list at least one capability key.");
            }

            for (var c = 0; c < capabilities.Length; c++)
            {
                if (!CapabilityCatalog.TryGet(capabilities[c], out _))
                {
                    failures.Add($"{prefix}:Capabilities[{c}] = '{capabilities[c]}' is not a known capability key.");
                }
            }
        }

        var commissioning = options.Commissioning ?? [];
        var commissioningIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < commissioning.Length; i++)
        {
            var record = commissioning[i];
            var prefix = $"Capabilities:Commissioning[{i}]";
            if (string.IsNullOrWhiteSpace(record.Id))
            {
                failures.Add($"{prefix}:Id is required.");
            }
            else if (!commissioningIds.Add(record.Id))
            {
                failures.Add($"{prefix}:Id '{record.Id}' is duplicated; each commissioning record needs a unique id.");
            }

            if (!CapabilityCatalog.TryGet(record.Capability, out _))
            {
                failures.Add($"{prefix}:Capability = '{record.Capability}' is not a known capability key.");
            }

            if (string.IsNullOrWhiteSpace(record.Reference))
            {
                failures.Add($"{prefix}:Reference is required (machine, engine model/version or interface the record covers).");
            }

            if (record.CommissionedOn == default)
            {
                failures.Add($"{prefix}:CommissionedOn is required (yyyy-MM-dd).");
            }
            else if (record.ExpiresOn is { } expiresOn && expiresOn < record.CommissionedOn)
            {
                failures.Add(
                    $"{prefix}:ExpiresOn {expiresOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} is before CommissionedOn {record.CommissionedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.");
            }
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }
}
