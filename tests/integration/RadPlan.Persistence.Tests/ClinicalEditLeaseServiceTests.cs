using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// PostgreSQL integration tests for renewable edit leases (F2.1 T2.1.5): one lease per object,
/// holder mutual exclusion, lazy takeover of expired leases, holder-only renewal/release and the
/// write-side check. Skips when <c>RADPLAN_TEST_POSTGRES</c> is not configured (CI always sets it).
/// </summary>
public sealed class ClinicalEditLeaseServiceTests
{
    private static readonly ClinicalActor EditorA = new("editor-a@example.org", justification: "authoring A");
    private static readonly ClinicalActor EditorB = new("editor-b@example.org", justification: "authoring B");

    [Fact]
    public async Task Acquire_renew_and_release_follow_the_documented_semantics()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var leases = provider.GetRequiredService<ClinicalEditLeaseService>();
        var objectId = await CreateObjectAsync(provider);

        var acquired = await leases.AcquireAsync(EditorA, objectId, ttlSeconds: 60);
        Assert.Equal(LeaseAcquisitionOutcome.Acquired, acquired.Outcome);
        Assert.NotNull(acquired.LeaseId);
        Assert.True(acquired.ExpiresAt!.Value > DateTimeOffset.UtcNow.AddSeconds(55));

        var state = await leases.GetStateAsync(objectId);
        Assert.NotNull(state);
        Assert.Equal(acquired.LeaseId, state!.LeaseId);
        Assert.False(state.IsExpired);

        // Renewal extends the same lease and counts the renewal.
        var renewed = await leases.RenewAsync(EditorA, acquired.LeaseId!.Value, ttlSeconds: 120);
        Assert.Equal(LeaseRenewalOutcome.Renewed, renewed.Outcome);
        Assert.Equal(acquired.LeaseId, renewed.LeaseId);
        Assert.True(renewed.ExpiresAt!.Value > acquired.ExpiresAt!.Value);
        Assert.Equal(1, (await leases.GetStateAsync(objectId))!.RenewCount);

        // Release by the holder removes the row; a later read reports no lease.
        var released = await leases.ReleaseAsync(EditorA, acquired.LeaseId.Value);
        Assert.Equal(LeaseReleaseOutcome.Released, released.Outcome);
        Assert.Null(await leases.GetStateAsync(objectId));
    }

    [Fact]
    public async Task A_second_writer_is_refused_while_another_holder_owns_the_lease()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var leases = provider.GetRequiredService<ClinicalEditLeaseService>();
        var objectId = await CreateObjectAsync(provider);

        await leases.AcquireAsync(EditorA, objectId, ttlSeconds: 300);

        var refused = await leases.AcquireAsync(EditorB, objectId, ttlSeconds: 300);
        Assert.Equal(LeaseAcquisitionOutcome.HeldByOther, refused.Outcome);
        Assert.Equal(EditorA.Identity, refused.HolderIdentity);
        Assert.Single(refused.Diagnostics);
        Assert.Equal("clinical_edit_lease.held_by_other", refused.Diagnostics[0].Code);

        var writeCheck = await leases.EnsureWritableByAsync(EditorB, objectId);
        Assert.False(writeCheck.Writable);
        Assert.Equal("clinical_edit_lease.held_by_other", writeCheck.Diagnostics[0].Code);

        // The holder itself may write, and acquiring again acts as renewal.
        var holderCheck = await leases.EnsureWritableByAsync(EditorA, objectId);
        Assert.True(holderCheck.Writable);
        var reacquired = await leases.AcquireAsync(EditorA, objectId, ttlSeconds: 300);
        Assert.Equal(LeaseAcquisitionOutcome.ReacquiredByHolder, reacquired.Outcome);
    }

    [Fact]
    public async Task Expired_leases_are_taken_over_lazily_and_stale_handles_are_invalidated()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var leases = provider.GetRequiredService<ClinicalEditLeaseService>();
        var objectId = await CreateObjectAsync(provider);

        var first = await leases.AcquireAsync(EditorA, objectId, ttlSeconds: 300);
        Assert.NotNull(first.LeaseId);

        // Lazy expiry: rewind the stored expiry instead of waiting out the TTL.
        await ForceExpireAsync(provider, objectId);

        var takeover = await leases.AcquireAsync(EditorB, objectId, ttlSeconds: 300);
        Assert.Equal(LeaseAcquisitionOutcome.TakenOverExpired, takeover.Outcome);
        Assert.NotEqual(first.LeaseId, takeover.LeaseId);

        // The takeover replaced the row with a fresh lease id: the stale handle of the previous
        // holder no longer exists, so it can neither renew nor release the new lease.
        var staleRenew = await leases.RenewAsync(EditorA, first.LeaseId!.Value);
        Assert.Equal(LeaseRenewalOutcome.NotFound, staleRenew.Outcome);
        var staleRelease = await leases.ReleaseAsync(EditorA, first.LeaseId.Value);
        Assert.Equal(LeaseReleaseOutcome.NotFound, staleRelease.Outcome);

        // Renewal of the live lease by a non-holder is refused with an actionable diagnostic.
        var notHolder = await leases.RenewAsync(EditorA, takeover.LeaseId!.Value);
        Assert.Equal(LeaseRenewalOutcome.NotHolder, notHolder.Outcome);
        Assert.Equal("clinical_edit_lease.not_holder", notHolder.Diagnostics[0].Code);

        // Renewal after expiry (of the current holder's own lease) forces re-acquisition.
        await ForceExpireAsync(provider, objectId);
        var expiredRenewal = await leases.RenewAsync(EditorB, takeover.LeaseId!.Value);
        Assert.Equal(LeaseRenewalOutcome.Expired, expiredRenewal.Outcome);
        Assert.Equal("clinical_edit_lease.expired", expiredRenewal.Diagnostics[0].Code);
    }

    [Fact]
    public async Task Renewal_and_release_by_a_non_holder_are_refused()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var leases = provider.GetRequiredService<ClinicalEditLeaseService>();
        var objectId = await CreateObjectAsync(provider);

        var acquired = await leases.AcquireAsync(EditorA, objectId, ttlSeconds: 300);

        var renew = await leases.RenewAsync(EditorB, acquired.LeaseId!.Value);
        Assert.Equal(LeaseRenewalOutcome.NotHolder, renew.Outcome);
        Assert.Equal("clinical_edit_lease.not_holder", renew.Diagnostics[0].Code);

        var release = await leases.ReleaseAsync(EditorB, acquired.LeaseId.Value);
        Assert.Equal(LeaseReleaseOutcome.NotHolder, release.Outcome);

        var unknownRenew = await leases.RenewAsync(EditorB, Guid.NewGuid());
        Assert.Equal(LeaseRenewalOutcome.NotFound, unknownRenew.Outcome);
        var unknownRelease = await leases.ReleaseAsync(EditorB, Guid.NewGuid());
        Assert.Equal(LeaseReleaseOutcome.NotFound, unknownRelease.Outcome);
    }

    [Fact]
    public async Task Acquire_on_an_unknown_object_fails_with_an_actionable_message()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var leases = provider.GetRequiredService<ClinicalEditLeaseService>();

        var exception = await Record.ExceptionAsync(() => leases.AcquireAsync(EditorA, Guid.NewGuid()));
        var invalidOperation = Assert.IsType<InvalidOperationException>(exception);
        Assert.Contains("does not exist", invalidOperation.Message, StringComparison.Ordinal);
    }

    private static async Task<Guid> CreateObjectAsync(ServiceProvider provider)
    {
        var patient = (await provider.GetRequiredService<PatientIdentityService>()
            .RegisterPatientAsync(EditorA, "HOSP-A", $"P-{Guid.NewGuid():N}")).PatientId!.Value;
        return (await provider.GetRequiredService<ClinicalGraphService>()
            .RegisterObjectAsync(EditorA, patient, ClinicalObjectKind.Plan, "Lease plan")).ObjectId;
    }

    private static async Task ForceExpireAsync(ServiceProvider provider, Guid objectId)
    {
        var factory = provider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();
        await using var context = await factory.CreateDbContextAsync();
        var lease = await context.ClinicalEditLeases.SingleAsync(row => row.ObjectId == objectId);
        lease.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1);
        await context.SaveChangesAsync();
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
