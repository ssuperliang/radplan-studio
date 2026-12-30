using Microsoft.Extensions.Options;
using RadPlan.Contracts.Capabilities;
using Xunit;

namespace RadPlan.Capabilities.Tests;

public sealed class CapabilityRegistryTests
{
    private static readonly DateTimeOffset Today = new(2026, 6, 15, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Enabled_when_licence_and_commissioning_are_valid()
    {
        var registry = CreateRegistry(CreateOptions());

        var status = registry.Evaluate(CapabilityKeys.ModalityPhoton);

        Assert.True(status.Enabled);
        Assert.Empty(status.Blockers);
    }

    [Fact]
    public void Unknown_capability_fails_closed()
    {
        var registry = CreateRegistry(CreateOptions());

        var status = registry.Evaluate("modality.made-up");

        Assert.False(status.Enabled);
        var blocker = Assert.Single(status.Blockers);
        Assert.Equal(CapabilityBlockerCodes.UnknownCapability, blocker.Code);
        Assert.Contains("modality.made-up", blocker.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Blocked_when_not_licensed()
    {
        var options = CreateOptions();
        options.Licenses = [];
        var registry = CreateRegistry(options);

        var status = registry.Evaluate(CapabilityKeys.ModalityPhoton);

        Assert.False(status.Enabled);
        var blocker = Assert.Single(status.Blockers);
        Assert.Equal(CapabilityBlockerCodes.NotLicensed, blocker.Code);
        Assert.Contains(CapabilityKeys.ModalityPhoton, blocker.Message, StringComparison.Ordinal);
        Assert.Contains("Capabilities:Licenses", blocker.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Blocked_when_all_licence_entitlements_are_expired()
    {
        var options = CreateOptions();
        options.Licenses =
        [
            new LicenseEntitlementOptions
            {
                Id = "LIC-EXPIRED",
                Capabilities = [CapabilityKeys.ModalityPhoton],
                ExpiresOn = new DateOnly(2026, 6, 14),
            },
        ];
        var registry = CreateRegistry(options);

        var status = registry.Evaluate(CapabilityKeys.ModalityPhoton);

        Assert.False(status.Enabled);
        var blocker = Assert.Single(status.Blockers);
        Assert.Equal(CapabilityBlockerCodes.LicenseExpired, blocker.Code);
        Assert.Contains("LIC-EXPIRED", blocker.Message, StringComparison.Ordinal);
        Assert.Contains("2026-06-14", blocker.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Licence_is_valid_through_its_expiry_date()
    {
        var options = CreateOptions();
        options.Licenses[0].ExpiresOn = new DateOnly(2026, 6, 15);
        var registry = CreateRegistry(options);

        Assert.True(registry.Evaluate(CapabilityKeys.ModalityPhoton).Enabled);
    }

    [Fact]
    public void Blocked_when_not_commissioned()
    {
        var options = CreateOptions();
        options.Commissioning = [];
        var registry = CreateRegistry(options);

        var status = registry.Evaluate(CapabilityKeys.ModalityPhoton);

        Assert.False(status.Enabled);
        var blocker = Assert.Single(status.Blockers);
        Assert.Equal(CapabilityBlockerCodes.NotCommissioned, blocker.Code);
        Assert.Contains("Capabilities:Commissioning", blocker.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Blocked_when_commissioning_is_expired()
    {
        var options = CreateOptions();
        options.Commissioning[0].ExpiresOn = new DateOnly(2026, 6, 14);
        var registry = CreateRegistry(options);

        var status = registry.Evaluate(CapabilityKeys.ModalityPhoton);

        Assert.False(status.Enabled);
        var blocker = Assert.Single(status.Blockers);
        Assert.Equal(CapabilityBlockerCodes.CommissioningExpired, blocker.Code);
        Assert.Contains("2026-06-14", blocker.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Blocked_when_commissioning_starts_in_the_future()
    {
        var options = CreateOptions();
        options.Commissioning[0].CommissionedOn = new DateOnly(2026, 6, 16);
        var registry = CreateRegistry(options);

        var status = registry.Evaluate(CapabilityKeys.ModalityPhoton);

        Assert.False(status.Enabled);
        var blocker = Assert.Single(status.Blockers);
        Assert.Equal(CapabilityBlockerCodes.NotCommissioned, blocker.Code);
        Assert.Contains("not yet effective", blocker.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("2026-06-16", blocker.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Commissioning_is_valid_through_its_expiry_date()
    {
        var options = CreateOptions();
        options.Commissioning[0].ExpiresOn = new DateOnly(2026, 6, 15);
        var registry = CreateRegistry(options);

        Assert.True(registry.Evaluate(CapabilityKeys.ModalityPhoton).Enabled);
    }

    [Fact]
    public void Reports_every_blocker_at_once()
    {
        var registry = CreateRegistry(CreateOptions());

        var status = registry.Evaluate(CapabilityKeys.ModalityProton);

        Assert.False(status.Enabled);
        var codes = status.Blockers.Select(blocker => blocker.Code).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(
            new HashSet<string>(StringComparer.Ordinal)
            {
                CapabilityBlockerCodes.RegionNotAuthorized,
                CapabilityBlockerCodes.NotLicensed,
                CapabilityBlockerCodes.NotCommissioned,
            },
            codes);
    }

    [Fact]
    public void Regional_authorization_is_required_for_proton_and_carbon()
    {
        var options = CreateOptions();
        options.Licenses[0].Capabilities = [CapabilityKeys.ModalityProton];
        options.Commissioning[0].Capability = CapabilityKeys.ModalityProton;

        var withoutAuthorization = CreateRegistry(options).Evaluate(CapabilityKeys.ModalityProton);
        Assert.False(withoutAuthorization.Enabled);
        Assert.Equal(CapabilityBlockerCodes.RegionNotAuthorized, Assert.Single(withoutAuthorization.Blockers).Code);

        options.RegionAuthorizedCapabilities = [CapabilityKeys.ModalityProton];
        var withAuthorization = CreateRegistry(options).Evaluate(CapabilityKeys.ModalityProton);
        Assert.True(withAuthorization.Enabled);
        Assert.Empty(withAuthorization.Blockers);
    }

    [Fact]
    public void Multiple_valid_records_are_sufficient_even_if_an_alternative_expired()
    {
        var options = CreateOptions();
        options.Licenses =
        [
            new LicenseEntitlementOptions
            {
                Id = "LIC-EXPIRED",
                Capabilities = [CapabilityKeys.ModalityPhoton],
                ExpiresOn = new DateOnly(2026, 1, 1),
            },
            new LicenseEntitlementOptions
            {
                Id = "LIC-ACTIVE",
                Capabilities = [CapabilityKeys.ModalityPhoton],
            },
        ];
        options.Commissioning =
        [
            new CommissioningRecordOptions
            {
                Id = "COM-EXPIRED",
                Capability = CapabilityKeys.ModalityPhoton,
                Reference = "LINAC-1",
                CommissionedOn = new DateOnly(2025, 1, 1),
                ExpiresOn = new DateOnly(2026, 1, 1),
            },
            options.Commissioning[0],
        ];
        var registry = CreateRegistry(options);

        Assert.True(registry.Evaluate(CapabilityKeys.ModalityPhoton).Enabled);
    }

    [Fact]
    public void Evaluate_all_returns_every_catalog_capability_in_catalog_order()
    {
        var registry = CreateRegistry(CreateOptions());

        var statuses = registry.EvaluateAll();

        Assert.Equal(
            CapabilityCatalog.All.Select(definition => definition.Key).ToArray(),
            statuses.Select(status => status.Key).ToArray());
        Assert.All(statuses, status =>
        {
            Assert.Equal(status.Enabled, status.Blockers.Count == 0);
        });
    }

    [Fact]
    public void Catalog_keys_are_unique_and_lowercase_dotted()
    {
        var keys = CapabilityCatalog.All.Select(definition => definition.Key).ToList();

        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.All(keys, key => Assert.Matches("^[a-z][a-z0-9]*(\\.[a-z][a-z0-9-]*)+$", key));
        Assert.All(CapabilityCatalog.All, definition =>
        {
            Assert.False(string.IsNullOrWhiteSpace(definition.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(definition.Category));
            Assert.False(string.IsNullOrWhiteSpace(definition.Summary));
        });
    }

    private static CapabilityRegistry CreateRegistry(CapabilityRegistryOptions options) =>
        new(Options.Create(options), new FixedTimeProvider(Today));

    private static CapabilityRegistryOptions CreateOptions() => new()
    {
        SiteId = "site-1",
        SiteName = "Site One",
        Region = "TEST-REGION",
        RegionAuthorizedCapabilities = [],
        Licenses =
        [
            new LicenseEntitlementOptions
            {
                Id = "LIC-1",
                Capabilities = [CapabilityKeys.ModalityPhoton],
            },
        ],
        Commissioning =
        [
            new CommissioningRecordOptions
            {
                Id = "COM-1",
                Capability = CapabilityKeys.ModalityPhoton,
                Reference = "LINAC-1 photon",
                CommissionedOn = new DateOnly(2026, 1, 15),
            },
        ],
    };

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
