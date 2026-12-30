using System.Globalization;
using Microsoft.Extensions.Options;
using RadPlan.Contracts.Capabilities;

namespace RadPlan.Capabilities;

/// <summary>
/// Evaluates site capabilities against the catalog and the configured licences, commissioning
/// records and regional authorization. Evaluation is pure and date-based: a capability is enabled
/// only when every prerequisite holds on the UTC date supplied by <see cref="TimeProvider"/>.
/// </summary>
public sealed class CapabilityRegistry : ICapabilityRegistry
{
    private readonly CapabilityRegistryOptions _options;
    private readonly TimeProvider _timeProvider;

    public CapabilityRegistry(IOptions<CapabilityRegistryOptions> options, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _options = options.Value;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public IReadOnlyList<CapabilityStatus> EvaluateAll() =>
        CapabilityCatalog.All.Select(definition => Evaluate(definition.Key)).ToArray();

    /// <inheritdoc />
    public CapabilityStatus Evaluate(string capabilityKey)
    {
        if (!CapabilityCatalog.TryGet(capabilityKey, out var definition))
        {
            return new CapabilityStatus(
                capabilityKey ?? string.Empty,
                Enabled: false,
                [
                    new CapabilityBlocker(
                        CapabilityBlockerCodes.UnknownCapability,
                        $"Capability '{capabilityKey}' is not defined in the capability catalog. Use a key from CapabilityKeys."),
                ]);
        }

        var asOf = AsOf();
        var blockers = new List<CapabilityBlocker>();

        if (definition.RequiresRegionalAuthorization
            && !(_options.RegionAuthorizedCapabilities ?? []).Contains(definition.Key, StringComparer.Ordinal))
        {
            blockers.Add(new CapabilityBlocker(
                CapabilityBlockerCodes.RegionNotAuthorized,
                $"Region '{_options.Region}' is not authorized for '{definition.Key}'. Add the key to Capabilities:RegionAuthorizedCapabilities only when the site's regulatory authorization covers it."));
        }

        EvaluateLicense(definition.Key, asOf, blockers);
        EvaluateCommissioning(definition.Key, asOf, blockers);

        return new CapabilityStatus(definition.Key, blockers.Count == 0, blockers);
    }

    private void EvaluateLicense(string capabilityKey, DateOnly asOf, List<CapabilityBlocker> blockers)
    {
        var entitlements = (_options.Licenses ?? [])
            .Where(license => (license.Capabilities ?? []).Contains(capabilityKey, StringComparer.Ordinal))
            .ToArray();

        if (entitlements.Length == 0)
        {
            blockers.Add(new CapabilityBlocker(
                CapabilityBlockerCodes.NotLicensed,
                $"No licence entitlement covers '{capabilityKey}'. Add the capability to a licence under Capabilities:Licenses."));
            return;
        }

        if (entitlements.Any(license => license.ExpiresOn is null || license.ExpiresOn >= asOf))
        {
            return;
        }

        var expired = string.Join(", ", entitlements.Select(license =>
            $"{license.Id} expired {FormatDate(license.ExpiresOn!.Value)}"));
        blockers.Add(new CapabilityBlocker(
            CapabilityBlockerCodes.LicenseExpired,
            $"The licence entitlement for '{capabilityKey}' is not valid on {FormatDate(asOf)} ({expired}). Renew the licence and update Capabilities:Licenses."));
    }

    private void EvaluateCommissioning(string capabilityKey, DateOnly asOf, List<CapabilityBlocker> blockers)
    {
        var records = (_options.Commissioning ?? [])
            .Where(record => string.Equals(record.Capability, capabilityKey, StringComparison.Ordinal))
            .ToArray();

        if (records.Length == 0)
        {
            blockers.Add(new CapabilityBlocker(
                CapabilityBlockerCodes.NotCommissioned,
                $"No commissioning record exists for '{capabilityKey}'. Commission the machine, engine or interface and add a record under Capabilities:Commissioning."));
            return;
        }

        if (records.Any(record => record.CommissionedOn <= asOf && (record.ExpiresOn is null || record.ExpiresOn >= asOf)))
        {
            return;
        }

        if (records.All(record => record.ExpiresOn is not null && record.ExpiresOn < asOf))
        {
            var expired = string.Join(", ", records.Select(record =>
                $"{record.Id} expired {FormatDate(record.ExpiresOn!.Value)}"));
            blockers.Add(new CapabilityBlocker(
                CapabilityBlockerCodes.CommissioningExpired,
                $"Commissioning for '{capabilityKey}' is not valid on {FormatDate(asOf)} ({expired}). Re-commission and update Capabilities:Commissioning."));
            return;
        }

        var scheduled = string.Join(", ", records.Select(record => $"{record.Id} effective {FormatDate(record.CommissionedOn)}"));
        blockers.Add(new CapabilityBlocker(
            CapabilityBlockerCodes.NotCommissioned,
            $"Commissioning for '{capabilityKey}' is not yet effective on {FormatDate(asOf)} ({scheduled}). The capability becomes usable from the commissioning date."));
    }

    private DateOnly AsOf() => DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);

    private static string FormatDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
