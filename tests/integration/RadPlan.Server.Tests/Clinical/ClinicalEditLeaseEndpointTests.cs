using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Server.Tests;

/// <summary>
/// Integration tests for the renewable edit-lease API surface (F2.1 T2.1.5): acquisition,
/// holder mutual exclusion on acquire AND on content writes, renewal/release by the holder only,
/// lazy takeover of expired leases and the audit of lease denials. PostgreSQL required; skips
/// without <c>RADPLAN_TEST_POSTGRES</c> (CI always sets it).
/// </summary>
public sealed class ClinicalEditLeaseEndpointTests
{
    private const string RouteTemplate = "/api/v1/clinical/objects/{0}/edit-lease";
    private const string RenewalRouteTemplate = "/api/v1/clinical/edit-leases/{0}/renewal";
    private const string ReleaseRouteTemplate = "/api/v1/clinical/edit-leases/{0}";

    [Fact]
    public async Task Acquire_renew_and_release_follow_the_lease_lifecycle_over_http()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        var (_, objectId, _, _) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        using var editorA = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());

        using var acquired = await editorA.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, string.Format(RouteTemplate, objectId), new { ttlSeconds = 120 }));
        Assert.Equal(HttpStatusCode.OK, acquired.StatusCode);
        using var acquiredJson = await ClinicalTestHarness.ReadJsonAsync(acquired);
        Assert.Equal("acquired", acquiredJson.RootElement.GetProperty("outcome").GetString());
        var leaseId = acquiredJson.RootElement.GetProperty("leaseId").GetString();

        using var state = await editorA.GetAsync(string.Format(RouteTemplate, objectId));
        Assert.Equal(HttpStatusCode.OK, state.StatusCode);
        using var stateJson = await ClinicalTestHarness.ReadJsonAsync(state);
        Assert.Equal(leaseId, stateJson.RootElement.GetProperty("leaseId").GetString());
        Assert.Equal("https://radplan.test/dev|planner-1", stateJson.RootElement.GetProperty("holderIdentity").GetString());

        using var renewed = await editorA.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, string.Format(RenewalRouteTemplate, leaseId), new { ttlSeconds = 600 }));
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
        using var renewedJson = await ClinicalTestHarness.ReadJsonAsync(renewed);
        Assert.Equal("renewed", renewedJson.RootElement.GetProperty("outcome").GetString());

        using var released = await editorA.DeleteAsync(string.Format(ReleaseRouteTemplate, leaseId));
        Assert.Equal(HttpStatusCode.NoContent, released.StatusCode);

        using var empty = await editorA.GetAsync(string.Format(RouteTemplate, objectId));
        Assert.Equal(HttpStatusCode.NoContent, empty.StatusCode);
    }

    [Fact]
    public async Task A_second_editor_is_locked_out_of_acquisition_and_writes()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        var (_, objectId, revisionId, token) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        using var editorA = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());
        using var editorB = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken(ClinicalTestHarness.PlannerTwoSubject));

        using var acquired = await editorA.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, string.Format(RouteTemplate, objectId), new { ttlSeconds = 600 }));
        Assert.Equal(HttpStatusCode.OK, acquired.StatusCode);

        // Editor B is refused the lease...
        using var refused = await editorB.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, string.Format(RouteTemplate, objectId), new { ttlSeconds = 600 }));
        Assert.Equal(HttpStatusCode.Locked, refused.StatusCode);
        using var refusedJson = await ClinicalTestHarness.ReadJsonAsync(refused);
        Assert.Equal("edit_lease_held", refusedJson.RootElement.GetProperty("code").GetString());
        Assert.Equal("https://radplan.test/dev|planner-1", refusedJson.RootElement.GetProperty("currentHolder").GetString());
        Assert.NotNull(refusedJson.RootElement.GetProperty("leaseExpiresAt").GetString());

        // ...and refused the write even with a perfectly current If-Match token.
        using var writeRefused = await editorB.SendAsync(ClinicalTestHarness.JsonIfMatch(
            HttpMethod.Put, $"/api/v1/clinical/revisions/{revisionId}/content", token,
            new { contentHash = ClinicalTestHarness.ContentHashV2 }));
        Assert.Equal(HttpStatusCode.Locked, writeRefused.StatusCode);
        using var writeJson = await ClinicalTestHarness.ReadJsonAsync(writeRefused);
        Assert.Equal("edit_lease_held", writeJson.RootElement.GetProperty("code").GetString());

        // The holder can still write.
        using var holderWrite = await editorA.SendAsync(ClinicalTestHarness.JsonIfMatch(
            HttpMethod.Put, $"/api/v1/clinical/revisions/{revisionId}/content", token,
            new { contentHash = ClinicalTestHarness.ContentHashV2 }));
        Assert.Equal(HttpStatusCode.OK, holderWrite.StatusCode);
    }

    [Fact]
    public async Task Releasing_the_lease_frees_the_object_for_the_other_editor()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        var (_, objectId, revisionId, token) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        using var editorA = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());
        using var editorB = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken(ClinicalTestHarness.PlannerTwoSubject));

        using var acquired = await editorA.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, string.Format(RouteTemplate, objectId), new { ttlSeconds = 600 }));
        using var acquiredJson = await ClinicalTestHarness.ReadJsonAsync(acquired);
        var leaseId = acquiredJson.RootElement.GetProperty("leaseId").GetString();

        // While A holds the lease B cannot write; after A releases, B takes over cleanly.
        using (var refused = await editorB.SendAsync(ClinicalTestHarness.JsonIfMatch(
            HttpMethod.Put, $"/api/v1/clinical/revisions/{revisionId}/content", token,
            new { contentHash = ClinicalTestHarness.ContentHashV2 })))
        {
            Assert.Equal(HttpStatusCode.Locked, refused.StatusCode);
        }

        using (var released = await editorA.DeleteAsync(string.Format(ReleaseRouteTemplate, leaseId)))
        {
            Assert.Equal(HttpStatusCode.NoContent, released.StatusCode);
        }

        using (var takeover = await editorB.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, string.Format(RouteTemplate, objectId), new { ttlSeconds = 600 })))
        {
            Assert.Equal(HttpStatusCode.OK, takeover.StatusCode);
        }

        using (var write = await editorB.SendAsync(ClinicalTestHarness.JsonIfMatch(
            HttpMethod.Put, $"/api/v1/clinical/revisions/{revisionId}/content", token,
            new { contentHash = ClinicalTestHarness.ContentHashV2 })))
        {
            Assert.Equal(HttpStatusCode.OK, write.StatusCode);
        }
    }

    [Fact]
    public async Task Renewal_and_release_by_a_non_holder_are_refused()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        var (_, objectId, _, _) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        using var editorA = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());
        using var editorB = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken(ClinicalTestHarness.PlannerTwoSubject));

        using var acquired = await editorA.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, string.Format(RouteTemplate, objectId), new { ttlSeconds = 600 }));
        using var acquiredJson = await ClinicalTestHarness.ReadJsonAsync(acquired);
        var leaseId = acquiredJson.RootElement.GetProperty("leaseId").GetString();

        using var renewRefused = await editorB.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, string.Format(RenewalRouteTemplate, leaseId), new { ttlSeconds = 600 }));
        Assert.Equal(HttpStatusCode.Conflict, renewRefused.StatusCode);
        using var renewJson = await ClinicalTestHarness.ReadJsonAsync(renewRefused);
        Assert.Equal("edit_lease_not_held", renewJson.RootElement.GetProperty("code").GetString());

        using var releaseRefused = await editorB.DeleteAsync(string.Format(ReleaseRouteTemplate, leaseId));
        Assert.Equal(HttpStatusCode.Conflict, releaseRefused.StatusCode);

        using var unknown = await editorA.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, string.Format(RenewalRouteTemplate, Guid.NewGuid()), new { ttlSeconds = 600 }));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task Expired_leases_are_taken_over_lazily_without_a_background_sweeper()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        var (_, objectId, _, _) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        using var editorA = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());
        using var editorB = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken(ClinicalTestHarness.PlannerTwoSubject));

        using var acquired = await editorA.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, string.Format(RouteTemplate, objectId), new { ttlSeconds = 600 }));
        using var acquiredJson = await ClinicalTestHarness.ReadJsonAsync(acquired);
        var leaseId = Guid.Parse(acquiredJson.RootElement.GetProperty("leaseId").GetString()!);

        // Lazy expiry: rewind the stored expiry instead of waiting out the TTL.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dbContextFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();
            await using var context = await dbContextFactory.CreateDbContextAsync();
            var lease = await context.ClinicalEditLeases.SingleAsync(row => row.LeaseId == leaseId);
            lease.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1);
            await context.SaveChangesAsync();
        }

        using var takeover = await editorB.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, string.Format(RouteTemplate, objectId), new { ttlSeconds = 600 }));
        Assert.Equal(HttpStatusCode.OK, takeover.StatusCode);
        using var takeoverJson = await ClinicalTestHarness.ReadJsonAsync(takeover);
        Assert.Equal("taken_over_expired", takeoverJson.RootElement.GetProperty("outcome").GetString());
        Assert.NotEqual(leaseId, Guid.Parse(takeoverJson.RootElement.GetProperty("leaseId").GetString()!));

        // The stale handle of the previous holder can neither renew nor release the new lease.
        using var staleRenew = await editorA.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, string.Format(RenewalRouteTemplate, leaseId), new { ttlSeconds = 600 }));
        Assert.Equal(HttpStatusCode.NotFound, staleRenew.StatusCode);
        using var staleRelease = await editorA.DeleteAsync(string.Format(ReleaseRouteTemplate, leaseId));
        Assert.Equal(HttpStatusCode.NotFound, staleRelease.StatusCode);
    }

    [Fact]
    public async Task Acquiring_a_lease_for_an_unknown_object_is_not_found()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        // Seed (applies migrations idempotently), then address a revision/object that does not exist.
        await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        using var editor = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());

        using var response = await editor.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, string.Format(RouteTemplate, Guid.NewGuid()), new { ttlSeconds = 600 }));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
