namespace RadPlan.Persistence.Tests;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Contracts.Errors;
using RadPlan.Persistence.Clinical;
using Xunit;

/// <summary>
/// PostgreSQL integration tests for the connector capability profile service (T2.3.3): record +
/// idempotent refresh, pinned-profile refusal, pre-flight enforcement via typed conflicts and
/// the no-profile failure mode. Skips when <c>RADPLAN_TEST_POSTGRES</c> is not configured.
/// </summary>
public sealed class ConnectorCapabilityProfileServiceTests
{
    private static readonly ClinicalActor Actor = new("interop@example.org", justification: "profile test");

    private static ConnectorCapabilityProfileService.ProfileRefreshRequest Request(string label, bool pinned = false) => new(
        "dicomweb",
        label,
        "1.0.0",
        "RadPlan.Connectors.DicomWeb",
        "1.0.0",
        SupportsQuery: true,
        SupportsRetrieve: true,
        SupportsStore: true,
        SupportsPush: false,
        SupportedSopClasses: ["1.2.840.10008.5.1.4.1.1.2"],
        SupportedTransferSyntaxes: ["1.2.840.10008.1.2.1"],
        Protocols: ["QIDO-RS", "WADO-RS", "STOW-RS"],
        Pinned: pinned);

    [Fact]
    public async Task Record_refreshes_atomically_and_lists_phI_free_profiles()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var service = provider.GetRequiredService<ConnectorCapabilityProfileService>();

        var first = await service.RecordAsync(Actor, Request("site-pacs"));
        Assert.Equal("dicomweb", first.SourceKind);
        Assert.Equal("site-pacs", first.SourceLabel);

        // Idempotent refresh: same (kind, label) upserts, never duplicates.
        var refreshed = await service.RecordAsync(Actor, Request("site-pacs") with { SupportsPush = true });
        var list = await service.ListAsync(50);

        Assert.True(refreshed.SupportsPush);
        Assert.Single(list, row => row.SourceLabel == "site-pacs");
        Assert.Contains(list, row => row.SupportsPush);
    }

    [Fact]
    public async Task Pinned_profiles_refuse_silent_refresh()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var service = provider.GetRequiredService<ConnectorCapabilityProfileService>();

        await service.RecordAsync(Actor, Request("pinned-pacs", pinned: true));

        // A silent refresh conflicts — even when the request re-asserts pinned, because the
        // caller has not acknowledged that it is changing pinned evidence.
        foreach (var silent in new[] { Request("pinned-pacs"), Request("pinned-pacs", pinned: true) })
        {
            var conflict = await Assert.ThrowsAsync<ClinicalConflictException>(
                () => service.RecordAsync(Actor, silent with { SupportsQuery = false }));
            Assert.Equal(RadPlanErrorCodes.CapabilityProfilePinned, conflict.ProblemCode);
        }

        // An explicitly acknowledged pinned refresh keeps the evidence trail while updating facts.
        var refreshed = await service.RecordAsync(
            Actor, Request("pinned-pacs", pinned: true) with { AcknowledgePinnedChange = true, SupportsQuery = false });
        Assert.False(refreshed.SupportsQuery);
        Assert.True(refreshed.Pinned);

        // Unpinning is possible, but only as an explicitly acknowledged operator action.
        var unpinnedRefused = await Assert.ThrowsAsync<ClinicalConflictException>(
            () => service.RecordAsync(Actor, Request("pinned-pacs", pinned: false)));
        Assert.Equal(RadPlanErrorCodes.CapabilityProfilePinned, unpinnedRefused.ProblemCode);
        var unpinned = await service.RecordAsync(
            Actor, Request("pinned-pacs", pinned: false) with { AcknowledgePinnedChange = true });
        Assert.False(unpinned.Pinned);
    }

    [Fact]
    public async Task Pre_flight_enforces_declared_capabilities_with_typed_conflicts()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var service = provider.GetRequiredService<ConnectorCapabilityProfileService>();
        await service.RecordAsync(Actor, Request("guarded-pacs"));

        // Declared capability passes.
        var view = await service.EnsureOperationAllowedAsync(Actor, "dicomweb", "guarded-pacs", InteropCapabilityOperation.Query);
        Assert.Equal("guarded-pacs", view.SourceLabel);

        // Undeclared push refuses with the stable code — before any transfer.
        var refused = await Assert.ThrowsAsync<ClinicalConflictException>(
            () => service.EnsureOperationAllowedAsync(Actor, "dicomweb", "guarded-pacs", InteropCapabilityOperation.Push));
        Assert.Equal(RadPlanErrorCodes.CapabilityOperationRefused, refused.ProblemCode);

        // Undeclared SOP class refuses with its own stable code.
        var sopRefused = await Assert.ThrowsAsync<ClinicalConflictException>(
            () => service.EnsureOperationAllowedAsync(
                Actor, "dicomweb", "guarded-pacs", InteropCapabilityOperation.Retrieve,
                sopClassUid: "1.2.840.10008.5.1.4.1.1.999"));
        Assert.Equal(InteropCapabilityRules.SopClassUnsupported, sopRefused.ProblemCode);
    }

    [Fact]
    public async Task Unknown_sources_refuse_pre_flight_with_not_found()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var service = provider.GetRequiredService<ConnectorCapabilityProfileService>();

        await Assert.ThrowsAsync<ClinicalNotFoundException>(
            () => service.EnsureOperationAllowedAsync(Actor, "dicomweb", "never-recorded", InteropCapabilityOperation.Query));
    }

    private static ServiceProvider BuildProvider(string connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Persistence:ConnectionString"] = connectionString,
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPersistence(configuration);
        return services.BuildServiceProvider();
    }

    private static Task ApplyMigrationsAsync(ServiceProvider provider) =>
        provider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
}
