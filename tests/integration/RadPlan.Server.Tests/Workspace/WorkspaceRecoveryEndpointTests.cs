using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Contracts.Audit;
using RadPlan.Persistence;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Server.Tests;

/// <summary>HTTP tests for POST /api/v1/workspaces/{workspaceId}/recovery (F2.5 T2.5.3).</summary>
public sealed class WorkspaceRecoveryEndpointTests
{
    [Fact]
    public async Task Recovery_endpoint_restores_multi_series_overlays_audits_and_enforces_isolation()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await factory.Services.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        using var planner = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken());
        using var planner2 = ClinicalTestHarness.CreateAuthenticatedClient(factory, ClinicalTestHarness.PlannerToken(ClinicalTestHarness.PlannerTwoSubject));

        var (patientId, planId, revisionId, _) = await ClinicalTestHarness.SeedPlanDraftAsync(factory);
        Guid seriesA;
        Guid rtssA;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var graph = scope.ServiceProvider.GetRequiredService<ClinicalGraphService>();
            var actor = new ClinicalActor("rec-endpoint@example.org", justification: "seed series");
            seriesA = (await graph.RegisterObjectAsync(actor, patientId, ClinicalObjectKind.ImageSeries, "CT 1")).ObjectId;
            rtssA = (await graph.RegisterObjectAsync(actor, patientId, ClinicalObjectKind.StructureSet, "RTSS 1")).ObjectId;
        }

        var workspaceId = Guid.NewGuid();
        var snapRequest = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/workspaces/{workspaceId}");
        snapRequest.Headers.TryAddWithoutValidation("If-Match", "\"v0\"");
        snapRequest.Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new
            {
                patientId,
                expectedSnapshotVersion = 0,
                state = new
                {
                    stateVersion = 1,
                    patientId,
                    activeTabId = "tab-1",
                    activePlanObjectId = planId,
                    tabs = new[]
                    {
                        new
                        {
                            tabId = "tab-1",
                            title = "Recovered",
                            state = new
                            {
                                activePlanObjectId = planId,
                                activePlanRevisionId = revisionId,
                                layout = "mpr",
                                primarySeriesObjectId = seriesA,
                                secondarySeriesObjectId = (Guid?)null,
                                linked = false,
                                overlayObjectIds = new[] { rtssA },
                                doseObjectIds = Array.Empty<Guid>(),
                                selectedObjectIds = new[] { planId },
                                crosshairMm = new { xMm = 1.0, yMm = 2.0, zMm = 3.0 },
                                viewport = new { zoom = 1.0, windowCenter = 40, windowWidth = 400, sliceIndex = 2 },
                            },
                        },
                    },
                    savedViews = Array.Empty<object>(),
                    history = Array.Empty<object>(),
                    historyIndex = 0,
                    planViewStates = Array.Empty<object>(),
                },
            }), System.Text.Encoding.UTF8, "application/json");
        using var createSnap = await planner.SendAsync(snapRequest);
        Assert.Equal(HttpStatusCode.OK, createSnap.StatusCode);

        // Recovery before save is forbidden cross-owner / unknown -> 403/404, anonymous -> 401.
        using var cross = await planner2.PostAsync($"/api/v1/workspaces/{workspaceId}/recovery", null);
        Assert.Equal(HttpStatusCode.Forbidden, cross.StatusCode);
        using var missing = await planner.PostAsync($"/api/v1/workspaces/{Guid.NewGuid()}/recovery", null);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var anon = await factory.CreateClient().PostAsync($"/api/v1/workspaces/{workspaceId}/recovery", null);
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);

        using var recovered = await planner.PostAsync($"/api/v1/workspaces/{workspaceId}/recovery", null);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        using var doc = await ClinicalTestHarness.ReadJsonAsync(recovered);
        Assert.True(doc.RootElement.GetProperty("canRestoreUi").GetBoolean());
        Assert.Equal("restored", doc.RootElement.GetProperty("status").GetString());
        var restoredTab = doc.RootElement.GetProperty("restoredState").GetProperty("tabs")[0];
        Assert.Equal(seriesA, restoredTab.GetProperty("state").GetProperty("primarySeriesObjectId").GetGuid());
        Assert.Single(restoredTab.GetProperty("state").GetProperty("overlayObjectIds").EnumerateArray());
        Assert.True(doc.RootElement.GetProperty("hasDraftWork").GetBoolean());

        // Draft revision still draft after recovery (never promoted).
        using var revGet = await planner.GetAsync($"/api/v1/clinical/revisions/{revisionId}");
        using var revDoc = await ClinicalTestHarness.ReadJsonAsync(revGet);
        Assert.Equal("draft", revDoc.RootElement.GetProperty("status").GetString());

        // Recovery event audited.
        using var auditScope = factory.Services.CreateAsyncScope();
        var ctx = auditScope.ServiceProvider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();
        await using var db = await ctx.CreateDbContextAsync();
        Assert.True(await db.AuditEvents.AnyAsync(e => e.Action == AuditActions.WorkspaceRecoveryCompleted && e.TargetObjectId == workspaceId.ToString()));

    }
}
