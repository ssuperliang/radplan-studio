using System.Net;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Audit;
using RadPlan.Contracts.Audit;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Server.Tests;

/// <summary>
/// Integration tests for the clinical revision API surface (F2.1 T2.1.5): ETag = revision token,
/// mandatory If-Match (428 fail closed), optimistic conflict (409 + current token, never a silent
/// overwrite), approval running dependency invalidation in the same request, and the
/// plan.edit/plan.approve permission gates. PostgreSQL required; skips without
/// <c>RADPLAN_TEST_POSTGRES</c> (CI always sets it).
/// </summary>
public sealed class ClinicalRevisionEndpointTests
{
    [Fact]
    public async Task Revision_endpoints_require_authentication()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        using var client = factory.CreateClient();

        using var unauthorized = await client.GetAsync($"/api/v1/clinical/revisions/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(unauthorized))
        {
            Assert.Equal("unauthorized", json.RootElement.GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task Get_revision_returns_the_revision_token_as_etag()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        var (_, _, revisionId, token) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        using var client = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());

        using var response = await client.GetAsync($"/api/v1/clinical/revisions/{revisionId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal($"\"{token}\"", response.Headers.ETag?.ToString());
        using var json = await ClinicalTestHarness.ReadJsonAsync(response);
        Assert.Equal(token, json.RootElement.GetProperty("revisionToken").GetString());
        Assert.Equal("draft", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(ClinicalTestHarness.ContentHashV1, json.RootElement.GetProperty("contentHash").GetString());
        Assert.NotEmpty(json.RootElement.GetProperty("provenance").EnumerateArray());
    }

    [Fact]
    public async Task Content_update_without_if_match_is_rejected_fail_closed()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        var (_, _, revisionId, _) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        using var client = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());

        using var response = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Put, $"/api/v1/clinical/revisions/{revisionId}/content", new { contentHash = ClinicalTestHarness.ContentHashV2 }));

        // 428 (not 400): RFC 9110 "Precondition Required" says exactly that this resource demands
        // conditional requests; it distinguishes a missing precondition from a malformed body and
        // is understood by generic clients without reading the problem body.
        Assert.Equal(HttpStatusCode.PreconditionRequired, response.StatusCode);
        using var json = await ClinicalTestHarness.ReadJsonAsync(response);
        Assert.Equal("precondition_required", json.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Content_update_with_stale_if_match_returns_conflict_and_the_current_token()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        var (_, _, revisionId, originalToken) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        using var client = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());

        using var response = await client.SendAsync(ClinicalTestHarness.JsonIfMatch(
            HttpMethod.Put, $"/api/v1/clinical/revisions/{revisionId}/content", originalToken,
            new { contentHash = ClinicalTestHarness.ContentHashV2 }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var newToken = ClinicalTestHarness.ETagOf(response);
        Assert.NotEqual(originalToken, newToken);

        // A second writer still holding the ORIGINAL token must lose — no silent overwrite.
        using var stale = await client.SendAsync(ClinicalTestHarness.JsonIfMatch(
            HttpMethod.Put, $"/api/v1/clinical/revisions/{revisionId}/content", originalToken,
            new { contentHash = "3333333333333333333333333333333333333333333333333333333333333333" }));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var json = await ClinicalTestHarness.ReadJsonAsync(stale);
        Assert.Equal("revision_conflict", json.RootElement.GetProperty("code").GetString());
        Assert.Equal(newToken, json.RootElement.GetProperty("currentRevisionToken").GetString());
    }

    [Fact]
    public async Task Two_editors_cannot_silently_overwrite_and_the_loser_can_rebase()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        var (_, _, revisionId, token) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        using var editorA = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());
        using var editorB = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken(ClinicalTestHarness.PlannerTwoSubject));

        // Both editors read the same revision (same token) and race to write.
        using var winA = await editorA.SendAsync(ClinicalTestHarness.JsonIfMatch(
            HttpMethod.Put, $"/api/v1/clinical/revisions/{revisionId}/content", token,
            new { contentHash = ClinicalTestHarness.ContentHashV2 }));
        Assert.Equal(HttpStatusCode.OK, winA.StatusCode);

        using var loseB = await editorB.SendAsync(ClinicalTestHarness.JsonIfMatch(
            HttpMethod.Put, $"/api/v1/clinical/revisions/{revisionId}/content", token,
            new { contentHash = "3333333333333333333333333333333333333333333333333333333333333333" }));
        Assert.Equal(HttpStatusCode.Conflict, loseB.StatusCode);
        using var conflict = await ClinicalTestHarness.ReadJsonAsync(loseB);
        var currentToken = conflict.RootElement.GetProperty("currentRevisionToken").GetString();

        // The conflict response carries the current token, so editor B can rebase and succeed.
        using var rebased = await editorB.SendAsync(ClinicalTestHarness.JsonIfMatch(
            HttpMethod.Put, $"/api/v1/clinical/revisions/{revisionId}/content", currentToken!,
            new { contentHash = "3333333333333333333333333333333333333333333333333333333333333333" }));
        Assert.Equal(HttpStatusCode.OK, rebased.StatusCode);
        Assert.NotEqual(currentToken, ClinicalTestHarness.ETagOf(rebased));
    }

    [Fact]
    public async Task Conflict_denial_is_recorded_in_the_audit_trail()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        var (_, _, revisionId, token) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        using var client = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());

        using (var first = await client.SendAsync(ClinicalTestHarness.JsonIfMatch(
            HttpMethod.Put, $"/api/v1/clinical/revisions/{revisionId}/content", token,
            new { contentHash = ClinicalTestHarness.ContentHashV2 })))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        using (var stale = await client.SendAsync(ClinicalTestHarness.JsonIfMatch(
            HttpMethod.Put, $"/api/v1/clinical/revisions/{revisionId}/content", token,
            new { contentHash = "3333333333333333333333333333333333333333333333333333333333333333" })))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var page = await scope.ServiceProvider.GetRequiredService<IAuditTrail>()
            .ListAsync(RadPlan.Contracts.Pagination.PageRequest.Create(limit: 200, cursor: null));
        Assert.Contains(page.Items, e => e.Action == AuditActions.ClinicalRevisionConflictDenied && e.TargetObjectId == revisionId.ToString());
    }

    [Fact]
    public async Task Approval_runs_invalidation_in_the_same_request_and_is_idempotence_guarded()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);

        // Upstream: approved plan revision #1. Dependent: a result revision pinning it (Dose kind).
        var (_, upstreamObject, upstreamRevisionOne, _) = await ClinicalTestHarness.SeedPlanDraftAsync(factory, label: "Upstream plan");
        await ClinicalTestHarness.ApproveRevisionAsync(factory, upstreamRevisionOne);

        var (_, _, dependentRevision, _) = await ClinicalTestHarness.SeedPlanDraftAsync(factory, label: "Dependent result");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var actor = new ClinicalActor("seed@example.org");
            await scope.ServiceProvider.GetRequiredService<DependencyInvalidationService>()
                .RecordDependencyAsync(actor, dependentRevision, upstreamRevisionOne, ClinicalDependencyKind.Dose);
        }

        // A NEW revision of the SAME upstream object is approved through the endpoint: the
        // approval endpoint must mark the dependent stale in the SAME request (invalidation wiring).
        Guid upstreamRevisionTwo;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var draft = await scope.ServiceProvider.GetRequiredService<ClinicalRevisionService>()
                .CreateDraftAsync(
                    new ClinicalActor("seed@example.org"),
                    upstreamObject,
                    ClinicalTestHarness.ContentHashV2,
                    [
                        new RevisionProvenanceDraft(ClinicalProvenanceEntryType.Artifact, ArtifactSha256: ClinicalTestHarness.ContentHashV2, Detail: "edited plan content"),
                        ClinicalTestHarness.SchemaMarker(),
                    ]);
            upstreamRevisionTwo = draft.RevisionId;
        }

        using var client = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PhysicianToken());
        using var approved = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/clinical/revisions/{upstreamRevisionTwo}/approval", new { justification = "reviewed" }));

        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        using var json = await ClinicalTestHarness.ReadJsonAsync(approved);
        Assert.Equal("approved", json.RootElement.GetProperty("status").GetString());
        // The dependent result is directly superseded (one stale edge, no transitive wave).
        Assert.Equal(1, json.RootElement.GetProperty("staleResults").GetInt32());
        Assert.Equal(0, json.RootElement.GetProperty("invalidationWaves").GetInt32());

        // The dependency edge is stale in the database, with the invalidation provenance recorded.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dependencies = await scope.ServiceProvider.GetRequiredService<DependencyInvalidationService>()
                .ListDependenciesAsync(dependentRevision);
            var edge = Assert.Single(dependencies);
            Assert.False(edge.Current);
            Assert.Equal(ClinicalDependencyStatus.Stale, edge.Dependency.Status);
            Assert.Equal(upstreamRevisionTwo, edge.Dependency.InvalidatedByRevisionId);
        }

        // Approval is terminal: a second approval attempt on the already-approved revision is an
        // actionable 409, never a rewrite. (Approving the dependent draft itself stays legal.)
        using var repeat = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/clinical/revisions/{upstreamRevisionTwo}/approval", null));
        Assert.Equal(HttpStatusCode.Conflict, repeat.StatusCode);
        using var repeatJson = await ClinicalTestHarness.ReadJsonAsync(repeat);
        Assert.Equal("conflict", repeatJson.RootElement.GetProperty("code").GetString());

        // Unknown revision → 404.
        using var missing = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/clinical/revisions/{Guid.NewGuid()}/approval", null));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Separation_of_duties_is_enforced_on_the_endpoint_surface()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        var (_, _, revisionId, token) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        using var planner = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());
        using var physician = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PhysicianToken());

        // planner (plan.edit) may write content but may not approve.
        using var plannerEdit = await planner.SendAsync(ClinicalTestHarness.JsonIfMatch(
            HttpMethod.Put, $"/api/v1/clinical/revisions/{revisionId}/content", token,
            new { contentHash = ClinicalTestHarness.ContentHashV2 }));
        Assert.Equal(HttpStatusCode.OK, plannerEdit.StatusCode);

        using var plannerApprove = await planner.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/clinical/revisions/{revisionId}/approval", null));
        Assert.Equal(HttpStatusCode.Forbidden, plannerApprove.StatusCode);
        using var forbidden = await ClinicalTestHarness.ReadJsonAsync(plannerApprove);
        Assert.Equal("forbidden", forbidden.RootElement.GetProperty("code").GetString());
        Assert.Equal("plan.approve", forbidden.RootElement.GetProperty("permission").GetString());

        // physician (plan.approve) may approve but may not edit content.
        using var physicianEdit = await physician.SendAsync(ClinicalTestHarness.JsonIfMatch(
            HttpMethod.Put, $"/api/v1/clinical/revisions/{revisionId}/content", token,
            new { contentHash = "3333333333333333333333333333333333333333333333333333333333333333" }));
        Assert.Equal(HttpStatusCode.Forbidden, physicianEdit.StatusCode);
        using var editForbidden = await ClinicalTestHarness.ReadJsonAsync(physicianEdit);
        Assert.Equal("plan.edit", editForbidden.RootElement.GetProperty("permission").GetString());

        using var physicianApprove = await physician.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"/api/v1/clinical/revisions/{revisionId}/approval", new { justification = "verified" }));
        Assert.Equal(HttpStatusCode.OK, physicianApprove.StatusCode);
    }

    [Fact]
    public async Task Content_update_on_missing_revision_is_not_found()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        using var client = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());

        using var response = await client.SendAsync(ClinicalTestHarness.JsonIfMatch(
            HttpMethod.Put, $"/api/v1/clinical/revisions/{Guid.NewGuid()}/content", "1:0123456789abcdef",
            new { contentHash = ClinicalTestHarness.ContentHashV2 }));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
