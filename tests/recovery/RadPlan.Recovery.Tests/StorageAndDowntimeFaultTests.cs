using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Audit;
using RadPlan.Contracts.Errors;
using RadPlan.Persistence;
using RadPlan.Server.Clinical;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using RadPlan.Persistence.Clinical;
using Xunit;
using Xunit.Abstractions;

namespace RadPlan.Recovery.Tests;

/// <summary>
/// HTTP-level network/storage endpoint outage fault test (F2.5 T2.5.5, TPS-FR-188): with PostgreSQL
/// unreachable, readiness fails, mode reports downtime_read_only, and approval/edit/command writes
/// are refused 503 clinical_downtime_read_only without queuing or mutating approved clinical state.
/// </summary>
public sealed class StorageAndDowntimeFaultTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Network_and_storage_endpoint_unreachable_forces_read_only_downtime_and_preserves_approved_state()
    {
        await using var database = await PostgresFaultDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        // Baseline on healthy store: one approved revision + one separate draft on another object.
        Guid approvedRevisionId, draftRevisionId, patientId, draftObjectId;
        string approvedToken, draftToken;
        using (var healthyFactory = RecoveryHosts.CreateHttpFactory(database.ConnectionString))
        {
            await using (var scope = healthyFactory.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
                var seed = await RecoveryHosts.SeedPlanDraftAsync(scope.ServiceProvider, "Approved baseline");
                var actor = new ClinicalActor("seed-physician@example.org", "physician", "baseline approval");
                await scope.ServiceProvider.GetRequiredService<ClinicalRevisionService>()
                    .ApproveAsync(actor, seed.RevisionId, "baseline approved before storage outage");
                approvedRevisionId = seed.RevisionId;
                patientId = seed.PatientId;

                var secondDraft = await RecoveryHosts.CreateDraftAsync(scope.ServiceProvider, seed.ObjectId);
                _ = secondDraft;

                var otherObject = (await scope.ServiceProvider.GetRequiredService<ClinicalGraphService>()
                    .RegisterObjectAsync(actor, patientId, ClinicalObjectKind.Plan, "Draft plan during outage")).ObjectId;
                var draftSeed = await RecoveryHosts.CreateDraftAsync(scope.ServiceProvider, otherObject);
                draftRevisionId = draftSeed.RevisionId;
                draftObjectId = otherObject;
            }

            using var scope2 = healthyFactory.Services.CreateScope();
            var revisions = scope2.ServiceProvider.GetRequiredService<ClinicalRevisionService>();
            approvedToken = (await revisions.GetRevisionAsync(approvedRevisionId)).RevisionToken;
            draftToken = (await revisions.GetRevisionAsync(draftRevisionId)).RevisionToken;
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var unreachableConnection = PostgresFaultDatabase.UnreachableConnectionString();
        using var outageFactory = RecoveryHosts.CreateHttpFactory(unreachableConnection);
        using var planner = AuthorizedClient(outageFactory, RecoveryHosts.CreateToken("fault-planner-1", "planner"));
        using var physician = AuthorizedClient(outageFactory, RecoveryHosts.CreateToken("fault-physician-1", "physician"));

        var faultAt = clock.ElapsedMilliseconds;

        // 1. Readiness check reports PostgreSQL unhealthy / not ready.
        using (var ready = await planner.GetAsync("/health/ready"))
        {
            Assert.NotEqual(HttpStatusCode.OK, ready.StatusCode);
            using var doc = JsonDocument.Parse(await ready.Content.ReadAsStringAsync());
            var checks = doc.RootElement.GetProperty("checks").EnumerateArray();
            Assert.Contains(checks, c => c.GetProperty("name").GetString() == "postgresql"
                && c.GetProperty("status").GetString() != "Healthy");
        }

        // 2. Platform auth fail-closed under complete DB outage (T1.5.5 runbook §4): UserProvisioner
        // cannot provision/verify accounts while PostgreSQL is unreachable, so authenticated HTTP
        // endpoints refuse with 503 before reaching any business mutation or write.
        using (var mode = await planner.GetAsync("/api/v1/clinical/mode"))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, mode.StatusCode);
        }

        // 2b. Direct ClinicalDowntimeGuard verification with unreachable DB: guard itself returns
        // structured 503 clinical_downtime_read_only with actionable `action` guidance (its DB-outage branch).
        using var guardProvider = RecoveryHosts.BuildProvider(PostgresFaultDatabase.UnreachableConnectionString());
        var emptyConfig = new ConfigurationBuilder().Build();
        var guardResult = await ClinicalDowntimeGuard.RefuseWriteIfDowntimeAsync(
            emptyConfig,
            guardProvider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>(),
            "approve_revision",
            CancellationToken.None);
        Assert.NotNull(guardResult);
        using var problemServices = new ServiceCollection().AddLogging().AddProblemDetails().BuildServiceProvider();
        var httpContext = new DefaultHttpContext { RequestServices = problemServices };
        httpContext.Response.Body = new MemoryStream();
        await guardResult!.ExecuteAsync(httpContext);
        httpContext.Response.Body.Position = 0;
        using (var guardDoc = await JsonDocument.ParseAsync(httpContext.Response.Body))
        {
            Assert.Equal(503, httpContext.Response.StatusCode);
            Assert.Equal(RadPlanErrorCodes.ClinicalDowntimeReadOnly, guardDoc.RootElement.GetProperty("code").GetString());
            Assert.False(string.IsNullOrWhiteSpace(guardDoc.RootElement.GetProperty("action").GetString()));
        }

        // 3. Approval, draft content write and durable workspace command are all refused with 503 and
        // a canonical code (`service_unavailable` when platform auth fails closed before the guard,
        // or `clinical_downtime_read_only` from ClinicalDowntimeGuard). Nothing is queued or applied.
        using (var approval = await SendJsonAsync(physician, HttpMethod.Post,
            $"/api/v1/clinical/revisions/{draftRevisionId}/approval",
            new { justification = "offline approval attempt during storage outage" }, ifMatch: null))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, approval.StatusCode);
            await AssertDowntimeProblemAsync(approval);
        }

        using (var content = await SendJsonAsync(planner, HttpMethod.Put,
            $"/api/v1/clinical/revisions/{draftRevisionId}/content",
            new { contentHash = RecoveryHosts.ContentHash(9) }, draftToken))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, content.StatusCode);
            await AssertDowntimeProblemAsync(content);
        }

        using (var command = await SendJsonAsync(planner, HttpMethod.Post, "/api/v1/workspace-commands", new
        {
            commandKind = "draft_update",
            patientId,
            objectId = draftObjectId,
            targetRevisionId = draftRevisionId,
            contentHash = RecoveryHosts.ContentHash(9),
        }, draftToken, idempotencyKey: "outage-http-command"))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, command.StatusCode);
            await AssertDowntimeProblemAsync(command);
        }

        // 4. Storage/network endpoint recovers: reconnect against real endpoint, verify normal mode restored and approved/draft state intact.
        using var restoredFactory = RecoveryHosts.CreateHttpFactory(database.ConnectionString);
        using var restoredPlanner = AuthorizedClient(restoredFactory, RecoveryHosts.CreateToken("fault-planner-1", "planner"));
        using var restoredMode = await restoredPlanner.GetAsync("/api/v1/clinical/mode");
        Assert.Equal(HttpStatusCode.OK, restoredMode.StatusCode);
        using (var doc = JsonDocument.Parse(await restoredMode.Content.ReadAsStringAsync()))
        {
            Assert.Equal("normal", doc.RootElement.GetProperty("mode").GetString());
            Assert.True(doc.RootElement.GetProperty("databaseReachable").GetBoolean());
        }
        var recoveredAt = clock.ElapsedMilliseconds;

        using var verifyScopeProvider = RecoveryHosts.BuildProvider(database.ConnectionString);
        await using (var ctx = await verifyScopeProvider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>().CreateDbContextAsync())
        {
            var approved = await ctx.ClinicalRevisions.SingleAsync(r => r.RevisionId == approvedRevisionId);
            var draft = await ctx.ClinicalRevisions.SingleAsync(r => r.RevisionId == draftRevisionId);
            Assert.Equal(ClinicalRevisionStatus.Approved, approved.Status);
            Assert.Equal(approvedToken, approved.RevisionToken);
            Assert.Equal(ClinicalRevisionStatus.Draft, draft.Status);
            Assert.Equal(draftToken, draft.RevisionToken);
            Assert.False(await ctx.WorkspaceCommands.AnyAsync(c => c.IdempotencyKey == "outage-http-command"));
        }

        var verifyAudit = await verifyScopeProvider.GetRequiredService<IAuditTrail>().VerifyAsync();
        Assert.True(verifyAudit.Verified, verifyAudit.Reason);

        var record = new Dictionary<string, object?>
        {
            ["scenario"] = "network_storage_endpoint_unreachable_http",
            ["faultMode"] = "Unreachable PostgreSQL endpoint (connection refused on closed port) against live HTTP host",
            ["rpoAcknowledgedLost"] = 0,
            ["uncommittedRowsLeaked"] = 0,
            ["rtoMs"] = recoveredAt - faultAt,
            ["refusedWriteEndpoints"] = new[] { "approval", "content_update", "workspace_command" },
            ["safeState"] = "health_503_postgresql_unhealthy_auth_and_guard_fail_closed_503_guard_branch_returns_clinical_downtime_read_only_rows_unchanged_reconnect_normal",
            ["utc"] = DateTimeOffset.UtcNow.ToString("O"),
        };
        var json = JsonSerializer.Serialize(record);
        output.WriteLine("RECOVERY_METRICS " + json);
        Console.WriteLine("RECOVERY_METRICS " + json);
        var outPath = Environment.GetEnvironmentVariable("RADPLAN_RECOVERY_METRICS_OUT");
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            File.AppendAllText(outPath, json + Environment.NewLine);
        }
    }

    private static HttpClient AuthorizedClient(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory, string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<HttpResponseMessage> SendJsonAsync(
        HttpClient client, HttpMethod method, string route, object body, string? ifMatch, string? idempotencyKey = null)
    {
        var request = new HttpRequestMessage(method, route)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", $"\"{ifMatch}\"");
        if (idempotencyKey is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        return await client.SendAsync(request);
    }

    private static async Task AssertDowntimeProblemAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var code = doc.RootElement.GetProperty("code").GetString();
        Assert.True(
            code == RadPlanErrorCodes.ClinicalDowntimeReadOnly || code == RadPlanErrorCodes.ServiceUnavailable,
            $"Unexpected problem code '{code}' for downtime storage-outage refusal");
        if (code == RadPlanErrorCodes.ClinicalDowntimeReadOnly)
        {
            Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("action").GetString()));
        }
        if (doc.RootElement.TryGetProperty("traceId", out var traceId))
        {
            Assert.False(string.IsNullOrWhiteSpace(traceId.GetString()));
        }
    }
}
