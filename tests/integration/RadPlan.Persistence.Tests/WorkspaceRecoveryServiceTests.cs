using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence.Clinical;
using RadPlan.Persistence.Workspace;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// PostgreSQL tests for startup workspace recovery (F2.5 T2.5.3): multi-series overlay restoration
/// after simulated crash, draft marking without approval promotion, command/job reconciliation
/// and fail-closed handling of unsupported schemas or revoked ownership.
/// </summary>
public sealed class WorkspaceRecoveryServiceTests
{
    private const string Owner = "https://identity.example|planner-rec";
    private static readonly ClinicalActor Actor = new(Owner, "planner", "recovery test");

    [Fact]
    public async Task Multi_series_overlays_restore_after_simulated_crash_with_drafts_explicitly_marked()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await provider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        var identity = provider.GetRequiredService<PatientIdentityService>();
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();
        var workspaces = provider.GetRequiredService<WorkspaceSnapshotService>();
        var journal = provider.GetRequiredService<WorkspaceCommandJournalService>();
        var recovery = provider.GetRequiredService<WorkspaceRecoveryService>();

        var patientId = (await identity.RegisterPatientAsync(Actor, "HOSP-R", "MRN-R1")).PatientId!.Value;
        var seriesA = await graph.RegisterObjectAsync(Actor, patientId, ClinicalObjectKind.ImageSeries, "CT A");
        var seriesB = await graph.RegisterObjectAsync(Actor, patientId, ClinicalObjectKind.ImageSeries, "CT B");
        var rtssA = await graph.RegisterObjectAsync(Actor, patientId, ClinicalObjectKind.StructureSet, "RTSS A");
        var rtssB = await graph.RegisterObjectAsync(Actor, patientId, ClinicalObjectKind.StructureSet, "RTSS B");
        var planObj = await graph.RegisterObjectAsync(Actor, patientId, ClinicalObjectKind.Plan, "Plan R");

        var planDraft = await revisions.CreateDraftAsync(Actor, planObj.ObjectId, new string('a', 64), [ClinicalTestSupport.SchemaMarker()]);
        var otherPatient = (await identity.RegisterPatientAsync(Actor, "HOSP-R", "MRN-R2")).PatientId!.Value;
        var foreignObj = await graph.RegisterObjectAsync(Actor, otherPatient, ClinicalObjectKind.StructureSet, "Foreign RTSS");

        // Durable edit command committed before crash; plan revision still draft afterwards.
        var cmd = await journal.ExecuteAsync(
            Actor, Owner,
            new ExecuteWorkspaceCommandRequest(WorkspaceCommandKind.DraftUpdate, patientId, planObj.ObjectId, planDraft.RevisionId, new string('b', 64)),
            "pre-crash-cmd", planDraft.RevisionToken);
        var currentDraft = await revisions.GetRevisionAsync(planDraft.RevisionId);

        var view = new WorkspaceViewState(
            planObj.ObjectId, planDraft.RevisionId,
            "side_by_side", seriesA.ObjectId, seriesB.ObjectId, true,
            [rtssA.ObjectId, rtssB.ObjectId, Guid.NewGuid(), foreignObj.ObjectId],
            [], [planObj.ObjectId],
            new WorkspaceCrosshair(10, 20, -30), new WorkspaceViewportState(1.5, 40, 400, 7));
        var state = new WorkspaceSnapshotState(
            1, patientId, "tab-1", planObj.ObjectId, [new WorkspaceTabState("tab-1", "Crash view", view)], [], [], 0, []);

        var workspaceId = Guid.NewGuid();
        await workspaces.PutAsync(workspaceId, Owner, patientId, 0, "snap-before-crash", state);

        // Simulate server/client crash by resolving fresh service instances from a new provider.
        using var restartedProvider = BuildProvider(database.ConnectionString);
        var recoveryAfterRestart = restartedProvider.GetRequiredService<WorkspaceRecoveryService>();
        var report = await recoveryAfterRestart.RecoverAsync(workspaceId, Owner, Actor);

        Assert.True(report.CanRestoreUi);
        Assert.Equal("restored", report.Status);
        Assert.NotNull(report.RestoredState);
        var restoredView = report.RestoredState!.Tabs[0].State;

        // Multi-series + multi-RTSS overlays survive intact; nonexistent and cross-patient refs dropped.
        Assert.Equal(seriesA.ObjectId, restoredView.PrimarySeriesObjectId);
        Assert.Equal(seriesB.ObjectId, restoredView.SecondarySeriesObjectId);
        Assert.True(restoredView.Linked);
        Assert.Equal([rtssA.ObjectId, rtssB.ObjectId], restoredView.OverlayObjectIds);
        Assert.Contains(report.References, r => r.ObjectId == foreignObj.ObjectId && r.Classification == WorkspaceRecoveryClassification.AccessRevoked && !r.KeptInRestoredView);
        Assert.Contains(report.References, r => r.Classification == WorkspaceRecoveryClassification.Missing && !r.KeptInRestoredView);

        // TPS-FR-010: draft is explicitly classified draft and NEVER promoted to approved in DB.
        Assert.True(report.HasDraftWork);
        Assert.Contains(report.References, r => r.Role == "active_plan" && r.Classification == WorkspaceRecoveryClassification.Draft && r.RevisionStatus == "draft");
        var afterRecoveryDraft = await restartedProvider.GetRequiredService<ClinicalRevisionService>().GetRevisionAsync(planDraft.RevisionId);
        Assert.Equal(ClinicalRevisionStatus.Draft, afterRecoveryDraft.Status);
        Assert.Equal(currentDraft.RevisionToken, afterRecoveryDraft.RevisionToken);

        // Committed command reconciled from journal.
        var rc = Assert.Single(report.Commands, c => c.CommandId == cmd.CommandId);
        Assert.Equal("draft", rc.RevisionStatus);
        Assert.True(rc.IsLatestRevisionForObject);

        // Snapshot version was not mutated by recovery, and recovery is idempotent.
        Assert.Equal(1, report.SnapshotVersion);
        var second = await recoveryAfterRestart.RecoverAsync(workspaceId, Owner, Actor);
        Assert.True(second.CanRestoreUi);
        Assert.Equal(restoredView.OverlayObjectIds, second.RestoredState!.Tabs[0].State.OverlayObjectIds);
    }

    [Fact]
    public async Task Startup_recovery_flags_orphaned_inflight_jobs_and_never_delivers_them()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await provider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        var identity = provider.GetRequiredService<PatientIdentityService>();
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var workspaces = provider.GetRequiredService<WorkspaceSnapshotService>();
        var outbound = provider.GetRequiredService<OutboundTransferJournalService>();

        var patientId = (await identity.RegisterPatientAsync(Actor, "HOSP-R", "MRN-JOBS")).PatientId!.Value;
        var planObj = await graph.RegisterObjectAsync(Actor, patientId, ClinicalObjectKind.Plan, "Plan jobs");
        var view = new WorkspaceViewState(planObj.ObjectId, null, "single", null, null, false, [], [], [], new WorkspaceCrosshair(0, 0, 0), new WorkspaceViewportState(1, 40, 400, 0));
        var workspaceId = Guid.NewGuid();
        await workspaces.PutAsync(workspaceId, Owner, patientId, 0, null, new WorkspaceSnapshotState(1, patientId, "tab-1", planObj.ObjectId, [new WorkspaceTabState("tab-1", "T", view)], [], [], 0, []));

        // Simulate worker death mid-push: transfer left in InFlight and an import batch left unpublished.
        var transfer = await outbound.CreateAsync(Actor, new OutboundTransferJournalService.TransferCreateRequest(
            "dicom_web", "PACS-R", "out-key-rec-1", [new OutboundPayloadRef("sop-1", new string('a', 64), 100)]));
        await outbound.StartAttemptAsync(Actor, transfer.View.TransferId);

        await using (var ctx = await provider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>().CreateDbContextAsync())
        {
            ctx.ImportBatches.Add(new ImportBatchRecord
            {
                BatchId = Guid.NewGuid(), SourceKind = "folder", Status = ImportBatchStatus.Staging,
                CreatedByIdentity = Actor.Identity, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
            });
            await ctx.SaveChangesAsync();
        }

        var recovery = provider.GetRequiredService<WorkspaceRecoveryService>();
        var report = await recovery.RecoverAsync(workspaceId, Owner, Actor);

        Assert.Contains(report.Jobs, j => j.JobId == transfer.View.TransferId && j.PreviousState == "in_flight" && j.RecoveryAction == "flagged_needs_reconciliation");
        Assert.Contains(report.Jobs, j => j.JobKind == "import_batch" && j.RecoveryAction == "kept_unpublished_draft");

        var stored = await outbound.GetAsync(transfer.View.TransferId);
        Assert.Equal(OutboundTransferState.NeedsReconciliation, stored.State);
        Assert.Null(stored.DeliveredAt);

        // Second run is idempotent (no longer InFlight; never marked delivered).
        var second = await recovery.RecoverAsync(workspaceId, Owner, Actor);
        Assert.DoesNotContain(second.Jobs, j => j.JobId == transfer.View.TransferId);
        Assert.Equal(OutboundTransferState.NeedsReconciliation, (await outbound.GetAsync(transfer.View.TransferId)).State);
    }

    [Fact]
    public async Task Unsupported_schema_and_cross_owner_recovery_fail_closed()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await provider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        var identity = provider.GetRequiredService<PatientIdentityService>();
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var workspaces = provider.GetRequiredService<WorkspaceSnapshotService>();

        var patientId = (await identity.RegisterPatientAsync(Actor, "HOSP-R", "MRN-SCHEMA")).PatientId!.Value;
        var planObj = await graph.RegisterObjectAsync(Actor, patientId, ClinicalObjectKind.Plan, "Plan schema");
        var view = new WorkspaceViewState(planObj.ObjectId, null, "single", null, null, false, [], [], [], new WorkspaceCrosshair(0, 0, 0), new WorkspaceViewportState(1, 40, 400, 0));
        var workspaceId = Guid.NewGuid();
        await workspaces.PutAsync(workspaceId, Owner, patientId, 0, null, new WorkspaceSnapshotState(1, patientId, "tab-1", planObj.ObjectId, [new WorkspaceTabState("tab-1", "T", view)], [], [], 0, []));

        var ctxFactory = provider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();
        await using (var ctx = await ctxFactory.CreateDbContextAsync())
        {
            await ctx.WorkspaceSnapshots.Where(r => r.WorkspaceId == workspaceId)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.StateSchemaVersion, "99.0.0"));
        }

        var recovery = provider.GetRequiredService<WorkspaceRecoveryService>();
        var report = await recovery.RecoverAsync(workspaceId, Owner, Actor);
        Assert.False(report.CanRestoreUi);
        Assert.Null(report.RestoredState);
        Assert.Equal("unsupported_schema", report.Status);
        Assert.Contains("99.0.0", report.SummaryMessage);

        await Assert.ThrowsAsync<WorkspaceOwnerMismatchException>(() => recovery.RecoverAsync(workspaceId, "other-owner", Actor));
        await Assert.ThrowsAsync<ClinicalNotFoundException>(() => recovery.RecoverAsync(Guid.NewGuid(), Owner, Actor));
    }

    private static ServiceProvider BuildProvider(string connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Persistence:ConnectionString"] = connectionString })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPersistence(configuration);
        return services.BuildServiceProvider();
    }
}
