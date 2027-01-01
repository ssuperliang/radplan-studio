using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Contracts.Errors;
using RadPlan.Persistence;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Server.Tests;

/// <summary>
/// HTTP integration tests for durable edit commands (F2.5 T2.5.2):
/// mandatory Idempotency-Key and If-Match, crash-safe replay, concurrent same-key submissions,
/// approved/legacy protection, lease 423 and owner isolation.
/// </summary>
public sealed class WorkspaceCommandEndpointTests
{
    private const string Route = "/api/v1/workspace-commands";

    [Fact]
    public async Task Durable_commands_acknowledge_only_committed_work_and_replay_idempotently()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await factory.Services.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        using var planner = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());
        using var planner2 = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken(ClinicalTestHarness.PlannerTwoSubject));

        var (patientId, objectId, revisionId, token) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        var hashV2 = ClinicalTestHarness.ContentHashV2;
        var body = new
        {
            commandKind = "draft_update",
            patientId,
            objectId,
            targetRevisionId = revisionId,
            contentHash = hashV2,
        };

        // Missing Idempotency-Key -> 428 precondition_required.
        using var noKey = await SendAsync(planner, body, token, key: null);
        Assert.Equal(HttpStatusCode.PreconditionRequired, noKey.StatusCode);
        await AssertCodeAsync(noKey, RadPlanErrorCodes.PreconditionRequired);

        // Missing If-Match -> 428.
        using var noIfMatch = await SendAsync(planner, body, ifMatch: null, key: "k-1");
        Assert.Equal(HttpStatusCode.PreconditionRequired, noIfMatch.StatusCode);

        // Stale token -> 409 revision_conflict with currentRevisionToken and no journal row.
        using var stale = await SendAsync(planner, body, "1:0000000000000000", key: "k-stale");
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        await AssertCodeAsync(stale, RadPlanErrorCodes.RevisionConflict);

        // Concurrent requests with the same Idempotency-Key + payload all converge on one revision.
        var parallelResponses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => SendAsync(planner, body, token, key: "k-parallel")));
        foreach (var response in parallelResponses)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            response.Dispose();
        }

        // Single committed revision after k-parallel (parallel batch wrote one; stale/no-key wrote none).
        using var listResp = await planner.GetAsync($"{Route}?patientId={patientId}");
        Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);
        using var listDoc = await ClinicalTestHarness.ReadJsonAsync(listResp);
        var items = listDoc.RootElement.EnumerateArray().ToArray();
        Assert.Single(items);
        await using (var auditScope = factory.Services.CreateAsyncScope())
        {
            var ctxFactory = auditScope.ServiceProvider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();
            await using var ctx = await ctxFactory.CreateDbContextAsync();
            // Exactly one committed command audit row despite 5 concurrent submissions + replay.
            Assert.Equal(1, await ctx.AuditEvents.CountAsync(e => e.Action == RadPlan.Contracts.Audit.AuditActions.WorkspaceCommandCommitted));
        }

        // Sequential retry with same key (original If-Match token) -> replay with same result.
        using var replay = await SendAsync(planner, body, token, key: "k-parallel");
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using var replayDoc = await ClinicalTestHarness.ReadJsonAsync(replay);
        Assert.True(replayDoc.RootElement.GetProperty("isReplay").GetBoolean());
        Assert.Equal(items[0].GetProperty("commandId").GetGuid(), replayDoc.RootElement.GetProperty("commandId").GetGuid());

        // Same key with a different payload -> 409 conflict, no silent overwrite.
        var changedBody = new { commandKind = "draft_update", patientId, objectId, targetRevisionId = revisionId, contentHash = new string('9', 64) };
        using var keyConflict = await SendAsync(planner, changedBody, items[0].GetProperty("resultingRevisionToken").GetString(), key: "k-parallel");
        Assert.Equal(HttpStatusCode.Conflict, keyConflict.StatusCode);
        await AssertCodeAsync(keyConflict, RadPlanErrorCodes.Conflict);

        // Approved revision is immutable through the journal; physician approval still works and afterwards edits refuse.
        var currentToken = items[0].GetProperty("resultingRevisionToken").GetString()!;
        using var physician = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PhysicianToken());
        using var approve = await physician.PostAsync($"/api/v1/clinical/revisions/{revisionId}/approval",
            new StringContent(JsonSerializer.Serialize(new { justification = "approve via command test" }), System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);

        var postApproveBody = new { commandKind = "draft_update", patientId, objectId, targetRevisionId = revisionId, contentHash = new string('8', 64) };
        using var editApproved = await SendAsync(planner, postApproveBody, currentToken, key: "k-approved");
        Assert.Equal(HttpStatusCode.Conflict, editApproved.StatusCode);

        // Get by commandId: owner OK, other planner 403, non-owner data never leaked.
        var commandId = items[0].GetProperty("commandId").GetGuid();
        using var getOwner = await planner.GetAsync($"{Route}/{commandId}");
        Assert.Equal(HttpStatusCode.OK, getOwner.StatusCode);
        using var getOther = await planner2.GetAsync($"{Route}/{commandId}");
        Assert.Equal(HttpStatusCode.Forbidden, getOther.StatusCode);

        // Physician (no plan.edit permission) cannot execute draft commands; anonymous refused.
        using var physicianTry = await SendAsync(physician, body, currentToken, key: "k-phys");
        Assert.Equal(HttpStatusCode.Forbidden, physicianTry.StatusCode);
        using var anonClient = factory.CreateClient();
        using var anonTry = await SendAsync(anonClient, body, currentToken, key: "k-anon");
        Assert.Equal(HttpStatusCode.Unauthorized, anonTry.StatusCode);
    }

    [Fact]
    public async Task Leases_and_legacy_readonly_guard_durable_commands()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await factory.Services.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        using var planner = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());
        using var planner2 = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken(ClinicalTestHarness.PlannerTwoSubject));

        var (patientId, objectId, revisionId, token) = await ClinicalTestHarness.SeedPlanDraftAsync(factory, label: "Locked plan");

        // Acquire an edit lease as planner2, then planner's journal command must fail 423 with currentHolder.
        using var leaseResp = await planner2.PostAsync($"/api/v1/clinical/objects/{objectId}/edit-lease", new StringContent("{\"ttlSeconds\":120}", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, leaseResp.StatusCode);

        var updateBody = new { commandKind = "draft_update", patientId, objectId, targetRevisionId = revisionId, contentHash = ClinicalTestHarness.ContentHashV2 };
        using var locked = await SendAsync(planner, updateBody, token, key: "k-locked");
        Assert.Equal(HttpStatusCode.Locked, locked.StatusCode);
        await AssertCodeAsync(locked, RadPlanErrorCodes.EditLeaseHeld);

        // Legacy (historical) drafts are read-only even through durable commands.
        var (_, legacyObj, legacyRev, legacyToken) = await ClinicalTestHarness.SeedPlanDraftAsync(factory, label: "Legacy plan", legacy: true);
        object legacyBody;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var ctxFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();
            await using var ctx = await ctxFactory.CreateDbContextAsync();
            var obj = await ctx.ClinicalObjects.AsNoTracking().SingleAsync(o => o.ObjectId == legacyObj);
            legacyBody = new { commandKind = "draft_update", patientId = obj.PatientId, objectId = legacyObj, targetRevisionId = legacyRev, contentHash = ClinicalTestHarness.ContentHashV2 };
        }
        using var legacyResp = await SendAsync(planner, legacyBody, legacyToken, key: "k-legacy");
        Assert.Equal(HttpStatusCode.Conflict, legacyResp.StatusCode);
        await AssertCodeAsync(legacyResp, RadPlanErrorCodes.LegacyRevisionReadOnly);
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, object body, string? ifMatch, string? key)
    {
        var request = ClinicalTestHarness.Json(HttpMethod.Post, Route, body);
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", $"\"{ifMatch}\"");
        if (key is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        return client.SendAsync(request);
    }

    private static async Task AssertCodeAsync(HttpResponseMessage response, string expectedCode)
    {
        using var json = await ClinicalTestHarness.ReadJsonAsync(response);
        Assert.Equal(expectedCode, json.RootElement.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("traceId").GetString()));
    }
}
