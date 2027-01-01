using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Contracts.Errors;
using RadPlan.Persistence.Clinical;
using RadPlan.Persistence.Workspace;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// PostgreSQL tests for the durable command journal (F2.5 T2.5.2):
/// acknowledged edits survive client crashes, uncommitted interrupted attempts roll back cleanly,
/// expected-token concurrency admits one winner, and approved revisions are never modified.
/// </summary>
public sealed class WorkspaceCommandJournalServiceTests
{
    private const string Owner = "https://identity.example|planner-journal";
    private static readonly ClinicalActor Actor = new(Owner, "planner", "journal test");

    [Fact]
    public async Task Committed_edits_survive_crash_and_replay_exactly_once_across_service_restarts()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var (patientId, objectId, draftId, draftToken) = await SeedDraftAsync(provider);

        var journal = provider.GetRequiredService<WorkspaceCommandJournalService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();

        // 1. Crash AFTER staging clinical update and journal row, BEFORE commit: nothing may survive.
        journal.FaultHook = point =>
        {
            if (point == WorkspaceJournalFaultPoint.AfterJournalSaveBeforeCommit) throw new SimulatedCrashException();
        };
        var hashA = new string('b', 64);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => journal.ExecuteAsync(
            Actor, Owner,
            new ExecuteWorkspaceCommandRequest(WorkspaceCommandKind.DraftUpdate, patientId, objectId, draftId, hashA),
            "cmd-k1", draftToken, CancellationToken.None));

        Assert.Empty(await journal.ListForOwnerAsync(Owner));
        Assert.Equal(draftToken, (await revisions.GetRevisionAsync(draftId)).RevisionToken);

        // Retry with the SAME idempotency key after crash commits cleanly once.
        journal.FaultHook = null;
        var committed1 = await journal.ExecuteAsync(
            Actor, Owner,
            new ExecuteWorkspaceCommandRequest(WorkspaceCommandKind.DraftUpdate, patientId, objectId, draftId, hashA),
            "cmd-k1", draftToken, CancellationToken.None);
        Assert.False(committed1.IsReplay);
        Assert.Equal(WorkspaceCommandStatus.Committed, committed1.Status);
        var tokenAfter1 = (await revisions.GetRevisionAsync(draftId)).RevisionToken;
        Assert.Equal(tokenAfter1, committed1.ResultingRevisionToken);

        // 2. Crash AFTER commit, BEFORE client receives acknowledgement: command is durable.
        var hashB = new string('c', 64);
        journal.FaultHook = point =>
        {
            if (point == WorkspaceJournalFaultPoint.AfterCommitBeforeAck) throw new SimulatedCrashException();
        };
        await Assert.ThrowsAsync<SimulatedCrashException>(() => journal.ExecuteAsync(
            Actor, Owner,
            new ExecuteWorkspaceCommandRequest(WorkspaceCommandKind.DraftUpdate, patientId, objectId, draftId, hashB),
            "cmd-k2", tokenAfter1, CancellationToken.None));
        journal.FaultHook = null;

        // Simulate a completely new client process (fresh service + fresh context factory provider).
        using var provider2 = BuildProvider(database.ConnectionString);
        var journal2 = provider2.GetRequiredService<WorkspaceCommandJournalService>();
        var revisions2 = provider2.GetRequiredService<ClinicalRevisionService>();

        // Client replays the unacknowledged request verbatim with the original If-Match token.
        var replayed = await journal2.ExecuteAsync(
            Actor, Owner,
            new ExecuteWorkspaceCommandRequest(WorkspaceCommandKind.DraftUpdate, patientId, objectId, draftId, hashB),
            "cmd-k2", tokenAfter1, CancellationToken.None);
        Assert.True(replayed.IsReplay);
        Assert.Equal(committed1.ResultingRevisionId, replayed.ResultingRevisionId);

        var entries = await journal2.ListForOwnerAsync(Owner, patientId);
        Assert.Equal(2, entries.Count);
        Assert.Single(entries, e => e.IdempotencyKey == "cmd-k2");
        var k2 = Assert.Single(entries, e => e.IdempotencyKey == "cmd-k2");
        Assert.Equal(replayed.CommandId, k2.CommandId);

        // Replaying command 1 with its original token still returns its exact historical result.
        var replay1 = await journal2.ExecuteAsync(
            Actor, Owner,
            new ExecuteWorkspaceCommandRequest(WorkspaceCommandKind.DraftUpdate, patientId, objectId, draftId, hashA),
            "cmd-k1", draftToken, CancellationToken.None);
        Assert.True(replay1.IsReplay);
        Assert.Equal(committed1.ResultingRevisionToken, replay1.ResultingRevisionToken);

        // Direct fetch by id works; cross-owner fetch is refused.
        var fetched = await journal2.GetAsync(k2.CommandId, Owner);
        Assert.NotNull(fetched);
        Assert.Equal(k2.ResultingRevisionToken, fetched!.ResultingRevisionToken);
        await Assert.ThrowsAsync<WorkspaceOwnerMismatchException>(
            () => journal2.GetAsync(k2.CommandId, "https://identity.example|someone-else"));

        // Concurrent same-key HTTP/service submissions serialize on the advisory lock (only 1 commit).
        var beforeConcurrentCount = (await revisions2.ListRevisionsAsync(objectId)).Count;
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => journal2.ExecuteAsync(
            Actor, Owner,
            new ExecuteWorkspaceCommandRequest(WorkspaceCommandKind.DraftCreate, patientId, objectId, null, new string('d', 64)),
            "create-concurrent-key", k2.ResultingRevisionToken, CancellationToken.None)));
        Assert.Single(results, r => !r.IsReplay);
        Assert.All(results, r => Assert.Equal(results[0].ResultingRevisionToken, r.ResultingRevisionToken));
        var afterConcurrent = await revisions2.ListRevisionsAsync(objectId);
        Assert.Equal(beforeConcurrentCount + 1, afterConcurrent.Count);
    }

    [Fact]
    public async Task Concurrent_expected_token_races_admit_exactly_one_winner()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var (patientId, objectId, draftId, draftToken) = await SeedDraftAsync(provider);
        var journal = provider.GetRequiredService<WorkspaceCommandJournalService>();

        var outcomes = await Task.WhenAll(Enumerable.Range(1, 6).Select(i => TryUpdateAsync(journal, patientId, objectId, draftId, draftToken, i)));
        Assert.Single(outcomes, outcome => outcome.Succeeded);
        Assert.Equal(5, outcomes.Count(outcome => !outcome.Succeeded && outcome.Code == RadPlanErrorCodes.RevisionConflict));

        var entries = await journal.ListForOwnerAsync(Owner);
        Assert.Single(entries);
        var current = await provider.GetRequiredService<ClinicalRevisionService>().GetRevisionAsync(draftId);
        Assert.Equal(entries[0].ResultingRevisionToken, current.RevisionToken);
    }

    [Fact]
    public async Task Approved_and_invalid_commands_refuse_without_journal_rows_or_clinical_damage()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var (patientId, objectId, draftId, _) = await SeedDraftAsync(provider);
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();
        var approvedResult = await revisions.ApproveAsync(new ClinicalActor("phys@example.org", "physician"), draftId, "approve");
        Assert.Equal(ClinicalRevisionStatus.Approved, approvedResult.Status);

        var journal = provider.GetRequiredService<WorkspaceCommandJournalService>();
        var approvedUpdate = await Assert.ThrowsAsync<WorkspaceCommandRefusedException>(() => journal.ExecuteAsync(
            Actor, Owner,
            new ExecuteWorkspaceCommandRequest(WorkspaceCommandKind.DraftUpdate, patientId, objectId, draftId, new string('f', 64)),
            "approved-edit-key", approvedResult.RevisionToken));
        Assert.Equal(409, approvedUpdate.StatusCode);

        // Wrong expected token on create -> 409 revision_conflict.
        var badCreate = await Assert.ThrowsAsync<WorkspaceCommandRefusedException>(() => journal.ExecuteAsync(
            Actor, Owner,
            new ExecuteWorkspaceCommandRequest(WorkspaceCommandKind.DraftCreate, patientId, objectId, null, new string('e', 64)),
            "create-wrong-token", "999:deadbeefdeadbeef"));
        Assert.Equal(RadPlanErrorCodes.RevisionConflict, badCreate.ProblemCode);

        // Approved revision is completely untouched and zero journal rows were persisted.
        Assert.Empty(await journal.ListForOwnerAsync(Owner));
        var after = await revisions.GetRevisionAsync(draftId);
        Assert.Equal(ClinicalRevisionStatus.Approved, after.Status);
        Assert.Equal(approvedResult.RevisionToken, after.RevisionToken);
    }

    private static async Task<(bool Succeeded, string? Code)> TryUpdateAsync(
        WorkspaceCommandJournalService journal, Guid patientId, Guid objectId, Guid draftId, string token, int index)
    {
        try
        {
            await journal.ExecuteAsync(
                Actor, Owner,
                new ExecuteWorkspaceCommandRequest(WorkspaceCommandKind.DraftUpdate, patientId, objectId, draftId, ("abcdef"[index - 1]).ToString().PadRight(64, '0')),
                $"race-key-{index}", token);
            return (true, null);
        }
        catch (WorkspaceCommandRefusedException exception)
        {
            return (false, exception.ProblemCode);
        }
    }

    private static async Task<(Guid PatientId, Guid ObjectId, Guid RevisionId, string Token)> SeedDraftAsync(IServiceProvider provider)
    {
        var actor = new ClinicalActor("seed@example.org", justification: "seed");
        var identity = provider.GetRequiredService<PatientIdentityService>();
        var graph = provider.GetRequiredService<ClinicalGraphService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();
        var patientId = (await identity.RegisterPatientAsync(actor, "HOSP-J", "MRN-J-" + Guid.NewGuid().ToString("N")[..8])).PatientId!.Value;
        var objectId = (await graph.RegisterObjectAsync(actor, patientId, ClinicalObjectKind.Plan, "Journal plan")).ObjectId;
        var rev = await revisions.CreateDraftAsync(actor, objectId, new string('a', 64), [ClinicalTestSupport.SchemaMarker()]);
        return (patientId, objectId, rev.RevisionId, rev.RevisionToken);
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

    private static Task ApplyMigrationsAsync(ServiceProvider provider) =>
        provider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();

    private sealed class SimulatedCrashException() : Exception("Simulated process crash");
}
