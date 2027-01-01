using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using RadPlan.Audit;
using RadPlan.Contracts.Audit;
using RadPlan.Persistence;
using RadPlan.Persistence.Clinical;
using RadPlan.Persistence.Workspace;
using Xunit;
using Xunit.Abstractions;

namespace RadPlan.Recovery.Tests;

/// <summary>
/// Automated crash / power-loss / network-drop / storage-outage / worker-death fault matrix
/// (F2.5 T2.5.5, TPS-FR-006/009/010/188).
/// Independent oracles:
///  - PostgreSQL transaction atomicity under hard session termination (pg_terminate_backend kills
///    the victim session so NO client-side rollback hook can complete cleanly);
///  - PostgreSQL native disk_full SQLSTATE 53100 fault raised by database trigger;
///  - the append-only audit hash chain verifier (IAuditTrail.VerifyAsync), independent of test row counts.
/// RPO (acknowledged commands lost, and partial uncommitted rows leaked) is asserted = 0. RTO is
/// measured wall-clock from fault injection to verified post-restart recovery; no unapproved
/// clinical RTO threshold is asserted.
/// </summary>
public sealed class RecoveryFaultMatrixTests(ITestOutputHelper output)
{
    private static readonly ClinicalActor Actor = new(RecoveryHosts.Owner, "planner", "recovery fault test");

    [Fact]
    public async Task Process_crash_terminates_backend_after_journal_save_before_commit_and_recovers_cleanly()
    {
        await using var database = await PostgresFaultDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        Guid workspaceId = Guid.NewGuid();
        Guid patientId, objectId, draftId;
        string tokenAfterK0;
        using (var providerA = RecoveryHosts.BuildProvider(database.ConnectionString))
        {
            await providerA.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
            var seed = await RecoveryHosts.SeedPlanDraftAsync(providerA, "Crash plan");
            patientId = seed.PatientId;
            objectId = seed.ObjectId;
            draftId = seed.RevisionId;

            await SaveWorkspaceAsync(providerA, workspaceId, patientId, objectId, draftId);

            var journalA = providerA.GetRequiredService<WorkspaceCommandJournalService>();
            var auditA = providerA.GetRequiredService<IAuditTrail>();
            var k0 = await journalA.ExecuteAsync(
                Actor, RecoveryHosts.Owner,
                new ExecuteWorkspaceCommandRequest(WorkspaceCommandKind.DraftUpdate, patientId, objectId, draftId, RecoveryHosts.ContentHash(2)),
                "pre-crash-k0", seed.Token, CancellationToken.None,
                appendAuditOnContextAsync: RecoveryHosts.AuditCallback(auditA));
            tokenAfterK0 = k0.ResultingRevisionToken;

            // Hard process crash: terminate the workload's PostgreSQL session server-side after
            // clinical update and journal insert but BEFORE transaction commit.
            journalA.FaultHook = point =>
            {
                if (point == WorkspaceJournalFaultPoint.AfterJournalSaveBeforeCommit)
                {
                    var killed = database.TerminateWorkloadBackendsSync();
                    Assert.True(killed >= 1, "expected to terminate the in-flight journal backend session");
                }
            };

            var clock = System.Diagnostics.Stopwatch.StartNew();
            await Assert.ThrowsAnyAsync<Exception>(() => journalA.ExecuteAsync(
                Actor, RecoveryHosts.Owner,
                new ExecuteWorkspaceCommandRequest(WorkspaceCommandKind.DraftUpdate, patientId, objectId, draftId, RecoveryHosts.ContentHash(3)),
                "crash-k1", tokenAfterK0, CancellationToken.None,
                appendAuditOnContextAsync: RecoveryHosts.AuditCallback(auditA)));
            var faultAt = clock.ElapsedMilliseconds;
            await providerA.DisposeAsync();

            // Restart as fresh process/provider: startup recovery runs before client retry.
            await using var providerB = RecoveryHosts.BuildProvider(database.ConnectionString);
            var report = await providerB.GetRequiredService<WorkspaceRecoveryService>().RecoverAsync(workspaceId, RecoveryHosts.Owner, Actor);
            Assert.True(report.CanRestoreUi);
            Assert.Equal(1, report.SnapshotVersion);

            var retry = await providerB.GetRequiredService<WorkspaceCommandJournalService>().ExecuteAsync(
                Actor, RecoveryHosts.Owner,
                new ExecuteWorkspaceCommandRequest(WorkspaceCommandKind.DraftUpdate, patientId, objectId, draftId, RecoveryHosts.ContentHash(3)),
                "crash-k1", tokenAfterK0, CancellationToken.None,
                appendAuditOnContextAsync: RecoveryHosts.AuditCallback(providerB.GetRequiredService<IAuditTrail>()));
            var recoveredAt = clock.ElapsedMilliseconds;

            Assert.False(retry.IsReplay); // K1 never committed before crash; retry applied it once.
            var revisionAfter = await providerB.GetRequiredService<ClinicalRevisionService>().GetRevisionAsync(draftId);
            Assert.Equal(retry.ResultingRevisionToken, revisionAfter.RevisionToken);

            var allCommands = await providerB.GetRequiredService<WorkspaceCommandJournalService>().ListForOwnerAsync(RecoveryHosts.Owner, patientId);
            Assert.Equal(2, allCommands.Count);
            Assert.Single(allCommands, c => c.IdempotencyKey == "pre-crash-k0" && c.ResultingRevisionToken == tokenAfterK0);
            Assert.Single(allCommands, c => c.IdempotencyKey == "crash-k1" && c.ResultingRevisionToken == retry.ResultingRevisionToken);

            var verify = await providerB.GetRequiredService<IAuditTrail>().VerifyAsync();
            Assert.True(verify.Verified, verify.Reason);
            await AssertCommittedCommandAuditCountAsync(providerB, 2);

            EmitMetrics("process_crash_backend_terminated", "pg_terminate_backend after journal save before commit",
                faultAt, recoveredAt, 1, allCommands.Count(c => c.IdempotencyKey == "pre-crash-k0"), 0,
                "startup_recovery_restored_snapshot_k0_intact_k1_retry_committed_once", 0);
        }
    }

    [Fact]
    public async Task Power_loss_after_clinical_mutation_before_journal_save_rolls_back_without_partial_rows()
    {
        await using var database = await PostgresFaultDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var providerA = RecoveryHosts.BuildProvider(database.ConnectionString);
        await providerA.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        var (patientId, objectId, draftId, draftToken) = await RecoveryHosts.SeedPlanDraftAsync(providerA, "Power loss plan");
        var journalA = providerA.GetRequiredService<WorkspaceCommandJournalService>();
        var auditA = providerA.GetRequiredService<IAuditTrail>();

        journalA.FaultHook = point =>
        {
            if (point == WorkspaceJournalFaultPoint.AfterClinicalMutationBeforeJournalSave)
            {
                database.TerminateWorkloadBackendsSync();
            }
        };

        var clock = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<Exception>(() => journalA.ExecuteAsync(
            Actor, RecoveryHosts.Owner,
            new ExecuteWorkspaceCommandRequest(WorkspaceCommandKind.DraftUpdate, patientId, objectId, draftId, RecoveryHosts.ContentHash(4)),
            "power-loss-k1", draftToken, CancellationToken.None,
            appendAuditOnContextAsync: RecoveryHosts.AuditCallback(auditA)));
        var faultAt = clock.ElapsedMilliseconds;
        await providerA.DisposeAsync();

        // Fresh boot after power loss: draft token unchanged, zero journal rows, zero audit rows leaked.
        await using var providerB = RecoveryHosts.BuildProvider(database.ConnectionString);
        Assert.Equal(draftToken, (await providerB.GetRequiredService<ClinicalRevisionService>().GetRevisionAsync(draftId)).RevisionToken);
        Assert.Empty(await providerB.GetRequiredService<WorkspaceCommandJournalService>().ListForOwnerAsync(RecoveryHosts.Owner));

        var retry = await providerB.GetRequiredService<WorkspaceCommandJournalService>().ExecuteAsync(
            Actor, RecoveryHosts.Owner,
            new ExecuteWorkspaceCommandRequest(WorkspaceCommandKind.DraftUpdate, patientId, objectId, draftId, RecoveryHosts.ContentHash(4)),
            "power-loss-k1", draftToken, CancellationToken.None,
            appendAuditOnContextAsync: RecoveryHosts.AuditCallback(providerB.GetRequiredService<IAuditTrail>()));
        var recoveredAt = clock.ElapsedMilliseconds;
        Assert.False(retry.IsReplay);

        Assert.Equal(retry.ResultingRevisionToken, (await providerB.GetRequiredService<ClinicalRevisionService>().GetRevisionAsync(draftId)).RevisionToken);
        Assert.Single(await providerB.GetRequiredService<WorkspaceCommandJournalService>().ListForOwnerAsync(RecoveryHosts.Owner));
        await AssertCommittedCommandAuditCountAsync(providerB, 1);
        var verify = await providerB.GetRequiredService<IAuditTrail>().VerifyAsync();
        Assert.True(verify.Verified, verify.Reason);

        EmitMetrics("power_loss_before_journal_save", "pg_terminate_backend after clinical mutation before journal save",
            faultAt, recoveredAt, 0, 0, 0, "rolled_back_clean_draft_retry_committed_once_audit_chain_intact", 1);
    }

    [Fact]
    public async Task Network_drop_after_commit_before_ack_replays_exactly_once_across_concurrent_retries()
    {
        await using var database = await PostgresFaultDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var providerA = RecoveryHosts.BuildProvider(database.ConnectionString);
        await providerA.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        var (patientId, objectId, draftId, draftToken) = await RecoveryHosts.SeedPlanDraftAsync(providerA, "Net drop plan");
        var journalA = providerA.GetRequiredService<WorkspaceCommandJournalService>();
        var auditA = providerA.GetRequiredService<IAuditTrail>();

        journalA.FaultHook = point =>
        {
            if (point == WorkspaceJournalFaultPoint.AfterCommitBeforeAck)
            {
                throw new HttpRequestException("simulated network drop: TCP connection reset before response reaches client");
            }
        };

        var clock = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<HttpRequestException>(() => journalA.ExecuteAsync(
            Actor, RecoveryHosts.Owner,
            new ExecuteWorkspaceCommandRequest(WorkspaceCommandKind.DraftUpdate, patientId, objectId, draftId, RecoveryHosts.ContentHash(5)),
            "netdrop-k1", draftToken, CancellationToken.None,
            appendAuditOnContextAsync: RecoveryHosts.AuditCallback(auditA)));
        var faultAt = clock.ElapsedMilliseconds;
        await providerA.DisposeAsync();

        // New server instance; client retries identical command from 4 threads (double-click + retry timer).
        await using var providerB = RecoveryHosts.BuildProvider(database.ConnectionString);
        var journalB = providerB.GetRequiredService<WorkspaceCommandJournalService>();
        var attempts = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => journalB.ExecuteAsync(
            Actor, RecoveryHosts.Owner,
            new ExecuteWorkspaceCommandRequest(WorkspaceCommandKind.DraftUpdate, patientId, objectId, draftId, RecoveryHosts.ContentHash(5)),
            "netdrop-k1", draftToken, CancellationToken.None,
            appendAuditOnContextAsync: RecoveryHosts.AuditCallback(providerB.GetRequiredService<IAuditTrail>()))));
        var recoveredAt = clock.ElapsedMilliseconds;

        Assert.All(attempts, attempt =>
        {
            Assert.True(attempt.IsReplay);
            Assert.Equal(attempts[0].CommandId, attempt.CommandId);
            Assert.Equal(attempts[0].ResultingRevisionToken, attempt.ResultingRevisionToken);
        });

        var journalRows = await journalB.ListForOwnerAsync(RecoveryHosts.Owner, patientId);
        Assert.Single(journalRows);
        var currentRevision = await providerB.GetRequiredService<ClinicalRevisionService>().GetRevisionAsync(draftId);
        Assert.Equal(attempts[0].ResultingRevisionToken, currentRevision.RevisionToken);

        var verify = await providerB.GetRequiredService<IAuditTrail>().VerifyAsync();
        Assert.True(verify.Verified, verify.Reason);
        await AssertCommittedCommandAuditCountAsync(providerB, 1);

        EmitMetrics("network_drop_after_commit_before_ack", "HttpRequestException after commit before ack, 4 concurrent retries",
            faultAt, recoveredAt, 1, journalRows.Count, 0, "exactly_once_commit_single_audit_event_chain_verified", 4);
    }

    [Fact]
    public async Task Storage_write_outage_via_native_disk_full_trigger_aborts_atomically_until_restored()
    {
        await using var database = await PostgresFaultDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var providerA = RecoveryHosts.BuildProvider(database.ConnectionString);
        await providerA.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        var (patientId, objectId, draftId, draftToken) = await RecoveryHosts.SeedPlanDraftAsync(providerA, "Storage outage plan");
        var journalA = providerA.GetRequiredService<WorkspaceCommandJournalService>();
        var auditA = providerA.GetRequiredService<IAuditTrail>();

        await using (var ctx = await providerA.GetRequiredService<IDbContextFactory<RadPlanDbContext>>().CreateDbContextAsync())
        {
            await ctx.Database.ExecuteSqlRawAsync("""
                CREATE OR REPLACE FUNCTION workspace.simulate_storage_outage() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  RAISE EXCEPTION 'simulated storage outage ENOSPC' USING ERRCODE = '53100';
                END $$;
                CREATE TRIGGER trg_simulate_storage_outage BEFORE INSERT ON workspace.command_journal
                FOR EACH ROW EXECUTE FUNCTION workspace.simulate_storage_outage();
                """);
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                await journalA.ExecuteAsync(
                    Actor, RecoveryHosts.Owner,
                    new ExecuteWorkspaceCommandRequest(WorkspaceCommandKind.DraftUpdate, patientId, objectId, draftId, RecoveryHosts.ContentHash(6)),
                    "storage-outage-k1", draftToken, CancellationToken.None,
                    appendAuditOnContextAsync: RecoveryHosts.AuditCallback(auditA));
                Assert.Fail($"Storage outage attempt {attempt} must fail closed, never return success.");
            }
            catch (Exception exception)
            {
                Assert.True(ContainsSqlState(exception, "53100"), exception.ToString());
            }
        }
        var faultAt = clock.ElapsedMilliseconds;

        // During storage outage, persisted draft state is untouched and zero journal/audit rows leaked.
        Assert.Equal(draftToken, (await providerA.GetRequiredService<ClinicalRevisionService>().GetRevisionAsync(draftId)).RevisionToken);
        Assert.Empty(await journalA.ListForOwnerAsync(RecoveryHosts.Owner));
        await AssertCommittedCommandAuditCountAsync(providerA, 0);

        // Storage restored and service restarted on fresh provider.
        await using (var ctx = await providerA.GetRequiredService<IDbContextFactory<RadPlanDbContext>>().CreateDbContextAsync())
        {
            await ctx.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER IF EXISTS trg_simulate_storage_outage ON workspace.command_journal;
                DROP FUNCTION IF EXISTS workspace.simulate_storage_outage();
                """);
        }
        await providerA.DisposeAsync();

        await using var providerB = RecoveryHosts.BuildProvider(database.ConnectionString);
        var recovered = await providerB.GetRequiredService<WorkspaceCommandJournalService>().ExecuteAsync(
            Actor, RecoveryHosts.Owner,
            new ExecuteWorkspaceCommandRequest(WorkspaceCommandKind.DraftUpdate, patientId, objectId, draftId, RecoveryHosts.ContentHash(6)),
            "storage-outage-k1", draftToken, CancellationToken.None,
            appendAuditOnContextAsync: RecoveryHosts.AuditCallback(providerB.GetRequiredService<IAuditTrail>()));
        Assert.False(recovered.IsReplay);
        var recoveredAt = clock.ElapsedMilliseconds;

        Assert.Single(await providerB.GetRequiredService<WorkspaceCommandJournalService>().ListForOwnerAsync(RecoveryHosts.Owner));
        var verify = await providerB.GetRequiredService<IAuditTrail>().VerifyAsync();
        Assert.True(verify.Verified, verify.Reason);

        EmitMetrics("storage_write_outage_disk_full_trigger", "Postgres SQLSTATE 53100 disk_full BEFORE INSERT trigger on command_journal, 3 failed attempts",
            faultAt, recoveredAt, 0, 0, 0, "all_3_outage_attempts_rolled_back_retry_committed_once", 3);
    }

    [Fact]
    public async Task Worker_death_mid_push_and_inflight_work_recovers_safely_under_concurrent_recovery_runs()
    {
        await using var database = await PostgresFaultDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        Guid workspaceId = Guid.NewGuid();
        Guid transferId1, transferId2;
        Guid batchId = Guid.NewGuid();
        using (var seedProvider = RecoveryHosts.BuildProvider(database.ConnectionString))
        {
            await seedProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
            var seed = await RecoveryHosts.SeedPlanDraftAsync(seedProvider, "Worker death plan");
            await SaveWorkspaceAsync(seedProvider, workspaceId, seed.PatientId, seed.ObjectId, seed.RevisionId);

            var journal = seedProvider.GetRequiredService<WorkspaceCommandJournalService>();
            await journal.ExecuteAsync(
                Actor, RecoveryHosts.Owner,
                new ExecuteWorkspaceCommandRequest(WorkspaceCommandKind.DraftUpdate, seed.PatientId, seed.ObjectId, seed.RevisionId, RecoveryHosts.ContentHash(2)),
                "pre-death-cmd", seed.Token, CancellationToken.None);

            var outbound = seedProvider.GetRequiredService<OutboundTransferJournalService>();
            var t1 = await outbound.CreateAsync(Actor, new OutboundTransferJournalService.TransferCreateRequest(
                "dicom_web", "PACS-FAULT", "worker-death-out-1", [new OutboundPayloadRef("sop-1", new string('a', 64), 100)]));
            await outbound.StartAttemptAsync(Actor, t1.View.TransferId);
            var t2 = await outbound.CreateAsync(Actor, new OutboundTransferJournalService.TransferCreateRequest(
                "dicom_web", "PACS-FAULT", "worker-death-out-2", [new OutboundPayloadRef("sop-2", new string('b', 64), 120)]));
            await outbound.StartAttemptAsync(Actor, t2.View.TransferId);
            transferId1 = t1.View.TransferId;
            transferId2 = t2.View.TransferId;

            await using var ctx = await seedProvider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>().CreateDbContextAsync();
            ctx.ImportBatches.Add(new ImportBatchRecord
            {
                BatchId = batchId, SourceKind = "folder", Status = ImportBatchStatus.Staging,
                CreatedByIdentity = Actor.Identity, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
            });
            await ctx.SaveChangesAsync();
        } // worker process dies here without completing InFlight pushes or publishing batch

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var faultAt = clock.ElapsedMilliseconds;

        // Two recovery workers boot concurrently after worker death and recover the same workspace.
        await using var provider1 = RecoveryHosts.BuildProvider(database.ConnectionString);
        await using var provider2 = RecoveryHosts.BuildProvider(database.ConnectionString);
        var reports = await Task.WhenAll(
            provider1.GetRequiredService<WorkspaceRecoveryService>().RecoverAsync(workspaceId, RecoveryHosts.Owner, Actor),
            provider2.GetRequiredService<WorkspaceRecoveryService>().RecoverAsync(workspaceId, RecoveryHosts.Owner, Actor));
        var recoveredAt = clock.ElapsedMilliseconds;

        Assert.All(reports, report =>
        {
            Assert.True(report.CanRestoreUi);
            Assert.True(report.HasDraftWork); // draft never promoted
        });

        var outboundCheck = provider1.GetRequiredService<OutboundTransferJournalService>();
        foreach (var id in new[] { transferId1, transferId2 })
        {
            var stored = await outboundCheck.GetAsync(id);
            Assert.Equal(OutboundTransferState.NeedsReconciliation, stored.State);
            Assert.Null(stored.DeliveredAt); // never fabricated delivery on worker death
        }

        await using (var ctx = await provider1.GetRequiredService<IDbContextFactory<RadPlanDbContext>>().CreateDbContextAsync())
        {
            var batch = await ctx.ImportBatches.SingleAsync(b => b.BatchId == batchId);
            Assert.NotEqual(ImportBatchStatus.Published, batch.Status); // unpublished batch never auto-published
        }

        var commands = await provider1.GetRequiredService<WorkspaceCommandJournalService>().ListForOwnerAsync(RecoveryHosts.Owner);
        Assert.Single(commands); // no duplicate command from concurrent recovery

        Assert.Equal("pre-death-cmd", commands[0].IdempotencyKey);
        EmitMetrics("worker_death_mid_push", "Two InFlight outbound transfers + unpublished import batch left on worker death; 2 concurrent RecoverAsync",
            faultAt, recoveredAt, 1, commands.Count, 0, "inflight_flagged_needs_reconciliation_never_delivered_unpublished_kept_draft_k0_intact", 2);
    }

    private static async Task SaveWorkspaceAsync(IServiceProvider provider, Guid workspaceId, Guid patientId, Guid objectId, Guid draftId)
    {
        var view = new WorkspaceViewState(objectId, draftId, "single", null, null, false, [], [], [objectId],
            new WorkspaceCrosshair(0, 0, 0), new WorkspaceViewportState(1, 40, 400, 0));
        var state = new WorkspaceSnapshotState(1, patientId, "tab-1", objectId, [new WorkspaceTabState("tab-1", "Fault view", view)], [], [], 0, []);
        await provider.GetRequiredService<WorkspaceSnapshotService>().PutAsync(workspaceId, RecoveryHosts.Owner, patientId, 0, "fault-snap-1", state);
    }

    private static async Task AssertCommittedCommandAuditCountAsync(IServiceProvider provider, int expected)
    {
        await using var ctx = await provider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>().CreateDbContextAsync();
        var count = await ctx.AuditEvents.CountAsync(e => e.Action == AuditActions.WorkspaceCommandCommitted);
        Assert.Equal(expected, count);
    }

    private static bool ContainsSqlState(Exception exception, string sqlState)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException pg && pg.SqlState == sqlState) return true;
            if (current.Message.Contains(sqlState, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private void EmitMetrics(string scenario, string faultMode, long faultAtMs, long recoveredAtMs,
        int ackBefore, int ackFound, int leakedRows, string safeState, int extraAttempts)
    {
        var record = new Dictionary<string, object?>
        {
            ["scenario"] = scenario,
            ["faultMode"] = faultMode,
            ["rpoAcknowledgedLost"] = ackBefore - ackFound,
            ["uncommittedRowsLeaked"] = leakedRows,
            ["rtoMs"] = recoveredAtMs - faultAtMs,
            ["acknowledgedBeforeFault"] = ackBefore,
            ["acknowledgedFoundAfterRestart"] = ackFound,
            ["extraConcurrentOrFailedAttempts"] = extraAttempts,
            ["safeState"] = safeState,
            ["utc"] = DateTimeOffset.UtcNow.ToString("O"),
        };
        var json = System.Text.Json.JsonSerializer.Serialize(record);
        output.WriteLine("RECOVERY_METRICS " + json);
        Console.WriteLine("RECOVERY_METRICS " + json);
        var outPath = Environment.GetEnvironmentVariable("RADPLAN_RECOVERY_METRICS_OUT");
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            lock (typeof(RecoveryFaultMatrixTests))
            {
                File.AppendAllText(outPath, json + Environment.NewLine);
            }
        }
    }
}
