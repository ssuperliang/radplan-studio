using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Contracts.Errors;
using RadPlan.Contracts.Audit;
using RadPlan.Persistence;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Server.Tests;

/// <summary>
/// HTTP tests for T2.5.4 freshness and downtime read-only mode (TPS-FR-188): offline/downtime
/// never approves or mutates clinical state, and actionable 503 problem codes are returned.
/// </summary>
public sealed class ClinicalDowntimeAndFreshnessEndpointTests
{
    [Fact]
    public async Task Freshness_endpoint_classifies_and_enforces_plan_read_permission()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        var (patientId, objectId, draftRevisionId, draftToken) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        Assert.NotEqual(Guid.Empty, patientId);
        _ = objectId;

        using var anonClient = factory.CreateClient();
        using var anon = await anonClient.SendAsync(ClinicalTestHarness.Json(HttpMethod.Post, "/api/v1/clinical/revisions/freshness", new { items = Array.Empty<object>() }));
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);

        using var admin = ClinicalTestHarness.CreateAuthenticatedClient(factory, TestAuthentication.CreateToken(subject: "admin-only", roles: ["admin"]));
        using var forbidden = await admin.SendAsync(ClinicalTestHarness.Json(HttpMethod.Post, "/api/v1/clinical/revisions/freshness", new { items = new[] { new { itemId = "a", objectId, revisionId = draftRevisionId } } }));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var planner = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());
        using (var bad = await planner.SendAsync(ClinicalTestHarness.Json(HttpMethod.Post, "/api/v1/clinical/revisions/freshness", new { })))
        {
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        }

        using (var draftCheck = await planner.SendAsync(ClinicalTestHarness.Json(HttpMethod.Post, "/api/v1/clinical/revisions/freshness", new
            {
                items = new[]
                {
                    new { itemId = "d1", objectId, revisionId = draftRevisionId, expectedRevisionToken = (string?)draftToken },
                    new { itemId = "cross", objectId = Guid.NewGuid(), revisionId = draftRevisionId, expectedRevisionToken = (string?)null },
                },
            })))
        {
            Assert.Equal(HttpStatusCode.OK, draftCheck.StatusCode);
            using var doc = await ClinicalTestHarness.ReadJsonAsync(draftCheck);
            Assert.Equal("normal", doc.RootElement.GetProperty("mode").GetString());
            var items = doc.RootElement.GetProperty("items").EnumerateArray().ToList();
            Assert.Equal(2, items.Count);
            Assert.Equal("draft", items[0].GetProperty("state").GetString());
            Assert.False(items[0].GetProperty("isSafeAsCurrent").GetBoolean());
            Assert.Equal("object_missing", items[1].GetProperty("state").GetString());
        }

        await ClinicalTestHarness.ApproveRevisionAsync(factory, draftRevisionId);
        using var approvedCheck = await planner.SendAsync(ClinicalTestHarness.Json(HttpMethod.Post, "/api/v1/clinical/revisions/freshness", new
        {
            items = new[] { new { itemId = "d1", objectId, revisionId = draftRevisionId, expectedRevisionToken = (string?)draftToken } },
        }));
        using var approvedDoc = await ClinicalTestHarness.ReadJsonAsync(approvedCheck);
        Assert.Equal("current_approved", approvedDoc.RootElement.GetProperty("items")[0].GetProperty("state").GetString());
        Assert.True(approvedDoc.RootElement.GetProperty("items")[0].GetProperty("isSafeAsCurrent").GetBoolean());
    }

    [Fact]
    public async Task Downtime_read_only_refuses_approval_edits_leases_and_commands_without_corrupting_approved_state()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var normalFactory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        var (patientId, objectId, approvedRevisionId, _) = await ClinicalTestHarness.SeedPlanDraftAsync(factory: normalFactory, label: "Approved base");
        await ClinicalTestHarness.ApproveRevisionAsync(normalFactory, approvedRevisionId);

        Guid draftRevisionId;
        string draftToken;
        await using (var scope = normalFactory.Services.CreateAsyncScope())
        {
            var revisions = scope.ServiceProvider.GetRequiredService<ClinicalRevisionService>();
            var created = await revisions.CreateDraftAsync(
                new ClinicalActor("seed-draft2@example.org", justification: "second draft"),
                objectId,
                ClinicalTestHarness.ContentHashV2,
                [ClinicalTestHarness.SchemaMarker()]);
            draftRevisionId = created.RevisionId;
            draftToken = created.RevisionToken;
        }

        using var downtimeFactory = TestAuthentication.CreateFactory(
            connectionString: database.ConnectionString,
            extraConfiguration: new Dictionary<string, string?> { ["Clinical:DowntimeReadOnly"] = "true" });
        using var physician = ClinicalTestHarness.CreateAuthenticatedClient(downtimeFactory, ClinicalTestHarness.PhysicianToken());
        using var planner = ClinicalTestHarness.CreateAuthenticatedClient(downtimeFactory, ClinicalTestHarness.PlannerToken());

        // Mode endpoint reports downtime read-only with explicit capabilities.
        using var modeResponse = await physician.GetAsync("/api/v1/clinical/mode");
        Assert.Equal(HttpStatusCode.OK, modeResponse.StatusCode);
        using (var modeDoc = await ClinicalTestHarness.ReadJsonAsync(modeResponse))
        {
            Assert.Equal("downtime_read_only", modeDoc.RootElement.GetProperty("mode").GetString());
            Assert.False(modeDoc.RootElement.GetProperty("canApprove").GetBoolean());
            Assert.False(modeDoc.RootElement.GetProperty("canEditDrafts").GetBoolean());
            Assert.True(modeDoc.RootElement.GetProperty("canReadApproved").GetBoolean());
            Assert.True(modeDoc.RootElement.GetProperty("operatorDowntimeReadOnly").GetBoolean());
        }

        // Approval refused with 503 + clinical_downtime_read_only and actionable guidance.
        using var approve = await physician.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post,
            $"/api/v1/clinical/revisions/{draftRevisionId}/approval",
            new { justification = "attempt during downtime" }));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, approve.StatusCode);
        using (var problem = await ClinicalTestHarness.ReadJsonAsync(approve))
        {
            Assert.Equal(RadPlanErrorCodes.ClinicalDowntimeReadOnly, problem.RootElement.GetProperty("code").GetString());
            Assert.False(string.IsNullOrWhiteSpace(problem.RootElement.GetProperty("action").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(problem.RootElement.GetProperty("detail").GetString()));
        }

        using var contentUpdate = await planner.SendAsync(ClinicalTestHarness.JsonIfMatch(
            HttpMethod.Put,
            $"/api/v1/clinical/revisions/{draftRevisionId}/content",
            draftToken,
            new { contentHash = ClinicalTestHarness.ContentHashV1 }));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, contentUpdate.StatusCode);

        using var leaseAcquire = await planner.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post,
            $"/api/v1/clinical/objects/{objectId}/edit-lease",
            new { ttlSeconds = 60 }));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, leaseAcquire.StatusCode);

        var commandRequest = ClinicalTestHarness.Json(HttpMethod.Post, "/api/v1/workspace-commands", new
        {
            commandKind = "draft_update",
            patientId,
            objectId,
            targetRevisionId = draftRevisionId,
            contentHash = ClinicalTestHarness.ContentHashV1,
        });
        commandRequest.Headers.TryAddWithoutValidation("Idempotency-Key", "downtime-cmd-1");
        commandRequest.Headers.TryAddWithoutValidation("If-Match", $"\"{draftToken}\"");
        using var commandResponse = await planner.SendAsync(commandRequest);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, commandResponse.StatusCode);
        using (var cmdProblem = await ClinicalTestHarness.ReadJsonAsync(commandResponse))
        {
            Assert.Equal(RadPlanErrorCodes.ClinicalDowntimeReadOnly, cmdProblem.RootElement.GetProperty("code").GetString());
        }

        // Authoritative state unchanged: approved revision still approved, draft still draft with same token,
        // no queued command journal row and no approval audit entry created.
        using var verifyScope = downtimeFactory.Services.CreateAsyncScope();
        var ctxFactory = verifyScope.ServiceProvider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();
        await using var db = await ctxFactory.CreateDbContextAsync();
        var approvedRow = await db.ClinicalRevisions.SingleAsync(r => r.RevisionId == approvedRevisionId);
        var draftRow = await db.ClinicalRevisions.SingleAsync(r => r.RevisionId == draftRevisionId);
        Assert.Equal(ClinicalRevisionStatus.Approved, approvedRow.Status);
        Assert.Equal(ClinicalRevisionStatus.Draft, draftRow.Status);
        Assert.Equal(draftToken, draftRow.RevisionToken);
        Assert.False(await db.WorkspaceCommands.AnyAsync(c => c.IdempotencyKey == "downtime-cmd-1"));
        Assert.False(await db.AuditEvents.AnyAsync(e => e.Action == AuditActions.ClinicalRevisionApproved && e.TargetObjectId == draftRevisionId.ToString()));

        // Read-only access to approved revision and freshness verification still works.
        using var getApproved = await physician.GetAsync($"/api/v1/clinical/revisions/{approvedRevisionId}");
        Assert.Equal(HttpStatusCode.OK, getApproved.StatusCode);
    }
}
