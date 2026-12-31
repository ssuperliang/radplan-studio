using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RadPlan.Audit;
using RadPlan.Contracts.Audit;
using RadPlan.Contracts.Errors;
using RadPlan.Contracts.Pagination;
using RadPlan.Persistence;
using RadPlan.Persistence.Clinical;
using RadPlan.Server.Diagnostics;
using Xunit;

namespace RadPlan.Server.Tests;

/// <summary>
/// Integration tests for the PR #139 pre-merge review fixes on the HTTP surface (F2.1): approval
/// atomicity when the audit sink fails (F2), typed error semantics (F3), legacy approval refusal
/// over the API (F4), trust-bounded migration reports (F6), the admin-gated stale-state
/// reconcile operation (F7) and the lease expiry field (F8). PostgreSQL required; skips without
/// <c>RADPLAN_TEST_POSTGRES</c> (CI always sets it).
/// </summary>
public sealed class ClinicalReviewFixEndpointTests
{
    [Fact]
    public async Task A_failing_audit_sink_rolls_the_whole_approval_back()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString)
            .WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            {
                // Review fix F2: the approval endpoint commits approval + invalidation + audit in
                // ONE transaction. A failing audit sink must therefore leave the revision exactly
                // as it was — never an approval without its compliance evidence.
                services.RemoveAll<IAuditTrail>();
                services.AddSingleton<IAuditTrail>(new FailingAuditTrail());
            }));
        var (_, _, revisionId, _) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        using var client = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PhysicianToken());

        using var response = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/clinical/revisions/{revisionId}/approval", new { justification = "should roll back" }));

        // The request fails closed (the global handler reports it as a 5xx problem); what the
        // test proves is the ATOMICITY: no approval survived without its audit evidence.
        Assert.True((int)response.StatusCode >= 500, $"Expected a 5xx problem, got {(int)response.StatusCode}");

        await using var scope = factory.Services.CreateAsyncScope();
        var snapshot = await scope.ServiceProvider.GetRequiredService<ClinicalRevisionService>()
            .GetRevisionAsync(revisionId);
        Assert.Equal(ClinicalRevisionStatus.Draft, snapshot.Status);

        // And the revision remains approvable once the audit sink is healthy again.
        using var healthy = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ClinicalTestHarness.ApproveRevisionAsync(healthy, revisionId, "retry after audit sink recovered");
        await using var verify = healthy.Services.CreateAsyncScope();
        var approved = await verify.ServiceProvider.GetRequiredService<ClinicalRevisionService>()
            .GetRevisionAsync(revisionId);
        Assert.Equal(ClinicalRevisionStatus.Approved, approved.Status);
    }

    [Fact]
    public async Task Unknown_revisions_and_malformed_hashes_map_to_typed_error_semantics()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        var (_, _, revisionId, token) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        using var planner = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());
        using var physician = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PhysicianToken());

        // Review fix F3: unknown IDs are 404 (by exception type), never a 500.
        using var getMissing = await planner.GetAsync($"/api/v1/clinical/revisions/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, getMissing.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(getMissing))
        {
            Assert.Equal(RadPlanErrorCodes.NotFound, json.RootElement.GetProperty("code").GetString());
        }

        using var compatibilityMissing = await planner.GetAsync($"/api/v1/clinical/revisions/{Guid.NewGuid()}/compatibility");
        Assert.Equal(HttpStatusCode.NotFound, compatibilityMissing.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(compatibilityMissing))
        {
            Assert.Equal(RadPlanErrorCodes.NotFound, json.RootElement.GetProperty("code").GetString());
        }

        // A syntactically invalid content hash is a 400 (client error), rejected before any
        // service call — with a machine-readable validation_failed code.
        using var malformedHash = await planner.SendAsync(ClinicalTestHarness.JsonIfMatch(
            HttpMethod.Put, $"/api/v1/clinical/revisions/{revisionId}/content", token,
            new { contentHash = "not-a-hash" }));
        Assert.Equal(HttpStatusCode.BadRequest, malformedHash.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(malformedHash))
        {
            Assert.Equal(RadPlanErrorCodes.ValidationFailed, json.RootElement.GetProperty("code").GetString());
        }

        // Correct length, non-hex → still a 400 (the shape check is a genuine precondition).
        using var nonHexHash = await planner.SendAsync(ClinicalTestHarness.JsonIfMatch(
            HttpMethod.Put, $"/api/v1/clinical/revisions/{revisionId}/content", token,
            new { contentHash = new string('g', 64) }));
        Assert.Equal(HttpStatusCode.BadRequest, nonHexHash.StatusCode);
    }

    [Fact]
    public async Task Legacy_revisions_are_refused_at_the_approval_endpoint()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        // legacy: true → no current schema marker → historical by the fail-safe rule.
        var (_, _, legacyRevisionId, _) = await ClinicalTestHarness.SeedPlanDraftAsync(factory, legacy: true);
        using var client = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PhysicianToken());

        // Review fix F4: a legacy draft cannot be approved in place — 409 with the stable
        // legacy_revision_read_only code and an actionable migrate-first message.
        using var response = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/clinical/revisions/{legacyRevisionId}/approval", new { justification = "premature" }));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var json = await ClinicalTestHarness.ReadJsonAsync(response);
        Assert.Equal(RadPlanErrorCodes.LegacyRevisionReadOnly, json.RootElement.GetProperty("code").GetString());
        Assert.Contains("migrate", json.RootElement.GetProperty("detail").GetString()!, StringComparison.Ordinal);

        await using var scope = factory.Services.CreateAsyncScope();
        var snapshot = await scope.ServiceProvider.GetRequiredService<ClinicalRevisionService>()
            .GetRevisionAsync(legacyRevisionId);
        Assert.Equal(ClinicalRevisionStatus.Draft, snapshot.Status);

        // Control: a current-schema seed approves through the same endpoint.
        var (_, _, currentRevisionId, _) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        using var approved = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/clinical/revisions/{currentRevisionId}/approval", new { justification = "current schema" }));
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
    }

    [Fact]
    public async Task Migration_reports_are_bounded_at_the_http_boundary()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        var (_, _, legacyRevisionId, _) = await ClinicalTestHarness.SeedPlanDraftAsync(factory, legacy: true);
        using var client = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());

        // Review fix F6: 101 client-supplied features exceed the trust boundary → 400.
        var overflow = Enumerable.Range(0, 101)
            .Select(index => new { featureCode = $"feature.{index:D4}", detail = (string?)null })
            .ToArray();
        using var tooMany = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/clinical/revisions/{legacyRevisionId}/compatibility/migration",
            new { contentHash = ClinicalTestHarness.ContentHashV2, unsupportedFeatures = overflow }));
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(tooMany))
        {
            Assert.Equal(RadPlanErrorCodes.ValidationFailed, json.RootElement.GetProperty("code").GetString());
        }

        // A single feature with a 257-character detail exceeds the detail bound → 400.
        using var tooLong = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/clinical/revisions/{legacyRevisionId}/compatibility/migration",
            new
            {
                contentHash = ClinicalTestHarness.ContentHashV2,
                unsupportedFeatures = new[] { new { featureCode = "mlc.dynamics", detail = new string('x', 257) } },
            }));
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
    }

    [Fact]
    public async Task Stale_state_reconcile_is_admin_gated_and_reports_its_counters()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ClinicalTestHarness.SeedPlanDraftAsync(factory);

        using var physician = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PhysicianToken());
        using var forbidden = await physician.PostAsync(DiagnosticsEndpoints.StaleReconcileRoute, null);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(forbidden))
        {
            Assert.Equal(RadPlanErrorCodes.Forbidden, json.RootElement.GetProperty("code").GetString());
        }

        using var anonymous = factory.CreateClient();
        using var unauthorized = await anonymous.PostAsync(DiagnosticsEndpoints.StaleReconcileRoute, null);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

        // Review fix F7: the idempotent sweep is exposed as an admin-gated operation and audited.
        using var admin = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "admin-1", roles: ["admin"]));
        using var response = await admin.PostAsync(DiagnosticsEndpoints.StaleReconcileRoute, null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(response))
        {
            Assert.Equal(0, json.RootElement.GetProperty("newlyStale").GetInt32());
            Assert.Equal(0, json.RootElement.GetProperty("restoredCurrent").GetInt32());
            Assert.Equal(0, json.RootElement.GetProperty("waves").GetInt32());
        }

        // The run itself is audited with opaque counters only.
        await using var scope = factory.Services.CreateAsyncScope();
        var page = await scope.ServiceProvider.GetRequiredService<IAuditTrail>()
            .ListAsync(PageRequest.Create(limit: 200, cursor: null));
        Assert.Contains(page.Items, e => e.Action == AuditActions.ClinicalStaleStateReconciled);
    }

    [Fact]
    public async Task Lease_state_reports_expiry_and_expired_renewals_conflict()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        var (_, objectId, _, _) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        using var planner = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());

        using var acquired = await planner.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/clinical/objects/{objectId}/edit-lease", new { ttlSeconds = 300 }));
        Assert.Equal(HttpStatusCode.OK, acquired.StatusCode);
        using var acquiredJson = await ClinicalTestHarness.ReadJsonAsync(acquired);
        var leaseId = acquiredJson.RootElement.GetProperty("leaseId").GetGuid();

        // Review fix F8: the lease read model exposes an explicit isExpired flag so clients do
        // not have to re-derive it from expiresAt against their own clock.
        await ForceExpireAsync(factory, leaseId);

        using var state = await planner.GetAsync($"/api/v1/clinical/objects/{objectId}/edit-lease");
        Assert.Equal(HttpStatusCode.OK, state.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(state))
        {
            Assert.True(json.RootElement.GetProperty("isExpired").GetBoolean());
        }

        // The expired lease cannot be renewed — a 409 with the stable expired code (re-acquire).
        using var renewal = await planner.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/clinical/edit-leases/{leaseId}/renewal", new { ttlSeconds = 300 }));
        Assert.Equal(HttpStatusCode.Conflict, renewal.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(renewal))
        {
            Assert.Equal(RadPlanErrorCodes.EditLeaseExpired, json.RootElement.GetProperty("code").GetString());
        }
    }

    private static async Task ForceExpireAsync(WebApplicationFactory<Program> factory, Guid leaseId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RadPlanDbContext>();
        await db.ClinicalEditLeases
            .Where(row => row.LeaseId == leaseId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
    }

    /// <summary>
    /// Test double that fails the same-transaction append (review fix F2 atomicity probe) while
    /// serving benign responses elsewhere — notably the hosted-service startup append, which must
    /// succeed so the test host can boot.
    /// </summary>
    private sealed class FailingAuditTrail : IAuditTrail
    {
        public Task<AuditEvent> AppendAsync(AuditEventDraft draft, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AuditEvent { EventId = Guid.NewGuid(), Action = draft.Action, ActorIdentity = draft.ActorIdentity });

        public Task<AuditEvent> AppendAsync(AuditEventDraft draft, RadPlanDbContext context, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("audit sink unavailable (test double)");

        public Task<AuditVerificationReport> VerifyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AuditVerificationReport(Verified: true, 0, null, null, DateTimeOffset.UtcNow));

        public Task<PageResponse<AuditEvent>> ListAsync(PageRequest page, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PageResponse<AuditEvent>([], null));
    }
}
