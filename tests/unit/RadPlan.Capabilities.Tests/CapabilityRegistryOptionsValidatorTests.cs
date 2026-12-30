using Microsoft.Extensions.Options;
using RadPlan.Contracts.Capabilities;
using Xunit;

namespace RadPlan.Capabilities.Tests;

public sealed class CapabilityRegistryOptionsValidatorTests
{
    private readonly CapabilityRegistryOptionsValidator _validator = new();

    [Fact]
    public void Accepts_a_complete_configuration()
    {
        var result = _validator.Validate(Options.DefaultName, CreateOptions());

        Assert.True(result.Succeeded);
        Assert.Empty(result.Failures ?? []);
    }

    [Fact]
    public void Rejects_missing_site_identity_and_region()
    {
        var options = CreateOptions();
        options.SiteId = "";
        options.SiteName = " ";
        options.Region = "";

        var result = _validator.Validate(Options.DefaultName, options);

        Assert.True(result.Failed);
        var text = string.Join(" | ", result.Failures!);
        Assert.Contains("Capabilities:SiteId is required", text, StringComparison.Ordinal);
        Assert.Contains("Capabilities:SiteName is required", text, StringComparison.Ordinal);
        Assert.Contains("Capabilities:Region is required", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_unknown_capability_keys_everywhere()
    {
        var options = CreateOptions();
        options.RegionAuthorizedCapabilities = ["modality.teleport"];
        options.Licenses[0].Capabilities = ["modality.unknown"];
        options.Commissioning[0].Capability = "engine.unknown";

        var result = _validator.Validate(Options.DefaultName, options);

        Assert.True(result.Failed);
        var text = string.Join(" | ", result.Failures!);
        Assert.Contains("RegionAuthorizedCapabilities[0] = 'modality.teleport'", text, StringComparison.Ordinal);
        Assert.Contains("Licenses[0]:Capabilities[0] = 'modality.unknown'", text, StringComparison.Ordinal);
        Assert.Contains("Commissioning[0]:Capability = 'engine.unknown'", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_commissioning_that_expires_before_it_is_commissioned()
    {
        var options = CreateOptions();
        options.Commissioning[0].CommissionedOn = new DateOnly(2026, 6, 15);
        options.Commissioning[0].ExpiresOn = new DateOnly(2026, 6, 14);

        var result = _validator.Validate(Options.DefaultName, options);

        Assert.True(result.Failed);
        Assert.Contains(
            result.Failures!,
            failure => failure.Contains("before CommissionedOn", StringComparison.Ordinal));
    }

    [Fact]
    public void Rejects_duplicate_licence_and_commissioning_ids()
    {
        var options = CreateOptions();
        options.Licenses =
        [
            new LicenseEntitlementOptions { Id = "LIC-1", Capabilities = [CapabilityKeys.ModalityPhoton] },
            new LicenseEntitlementOptions { Id = "LIC-1", Capabilities = [CapabilityKeys.ModalityElectron] },
        ];
        options.Commissioning =
        [
            new CommissioningRecordOptions
            {
                Id = "COM-1",
                Capability = CapabilityKeys.ModalityPhoton,
                Reference = "LINAC-1",
                CommissionedOn = new DateOnly(2026, 1, 15),
            },
            new CommissioningRecordOptions
            {
                Id = "COM-1",
                Capability = CapabilityKeys.ModalityElectron,
                Reference = "LINAC-1",
                CommissionedOn = new DateOnly(2026, 1, 15),
            },
        ];

        var result = _validator.Validate(Options.DefaultName, options);

        Assert.True(result.Failed);
        var text = string.Join(" | ", result.Failures!);
        Assert.Contains("Licenses[1]:Id 'LIC-1' is duplicated", text, StringComparison.Ordinal);
        Assert.Contains("Commissioning[1]:Id 'COM-1' is duplicated", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_incomplete_license_and_commissioning_records()
    {
        var options = CreateOptions();
        options.Licenses =
        [
            new LicenseEntitlementOptions { Id = "", Capabilities = [] },
        ];
        options.Commissioning =
        [
            new CommissioningRecordOptions
            {
                Id = "",
                Capability = CapabilityKeys.ModalityPhoton,
                Reference = "",
                CommissionedOn = default,
            },
        ];

        var result = _validator.Validate(Options.DefaultName, options);

        Assert.True(result.Failed);
        var text = string.Join(" | ", result.Failures!);
        Assert.Contains("Licenses[0]:Id is required", text, StringComparison.Ordinal);
        Assert.Contains("Licenses[0]:Capabilities must list at least one capability key", text, StringComparison.Ordinal);
        Assert.Contains("Commissioning[0]:Id is required", text, StringComparison.Ordinal);
        Assert.Contains("Commissioning[0]:Reference is required", text, StringComparison.Ordinal);
        Assert.Contains("Commissioning[0]:CommissionedOn is required", text, StringComparison.Ordinal);
    }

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
                ExpiresOn = new DateOnly(2027, 12, 31),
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
                ExpiresOn = new DateOnly(2027, 1, 15),
            },
        ],
    };
}
