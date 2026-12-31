using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using RadPlan.Audit;
using RadPlan.Contracts.Audit;
using RadPlan.Persistence;
using Xunit;

namespace RadPlan.Server.Tests.Audit;

/// <summary>
/// Integration tests for the tamper-evident clinical audit trail (T1.5.3): append → verify →
/// tamper matrix → concurrent appends → permission enforcement → audit-read self-recording.
/// Tamper operations run as the table owner with the append-only trigger disabled explicitly,
/// which is exactly the threat model: verification detects alteration even with database-level
/// write access.
/// </summary>
public sealed class AuditTrailIntegrationTests
{
    /// <summary>Creates a migrated host for the audit tests; null when PostgreSQL is not configured.</summary>
    private static async Task<(PostgresTestDatabase Database, WebApplicationFactoryAdapter Adapter)?> CreateHostAsync()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return null;

        var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        }

        return (database, new WebApplicationFactoryAdapter(factory));
    }

    private static async Task<long> AppendAsync(IAuditTrail trail, string action = "audit.read", string actor = "issuer|user-1")
    {
        var draft = new AuditEventDraft
        {
            Action = action,
            ActorIdentity = actor,
            Payload = new Dictionary<string, object?> { ["opaque_ref"] = "target-1" },
        };
        var appended = await trail.AppendAsync(draft);
        return appended.Sequence;
    }

    [Fact]
    public async Task Appended_chain_verifies_clean_and_payload_is_never_stored_raw()
    {
        var host = await CreateHostAsync();
        if (host is null) return;
        var database = host.Value.Database;
        var adapter = host.Value.Adapter;
        await using var _ = database;
        using var factory = adapter.Factory;

        var trail = factory.Services.GetRequiredService<IAuditTrail>();
        for (var index = 0; index < 3; index++)
        {
            await trail.AppendAsync(new AuditEventDraft
            {
                Action = AuditActions.UserProvisioned,
                ActorIdentity = "issuer|user-1",
                TargetObjectId = $"user-{index}",
                Payload = new Dictionary<string, object?> { ["opaque_ref"] = index },
            });
        }

        var report = await trail.VerifyAsync();

        Assert.True(report.Verified, report.Reason);
        Assert.Null(report.FirstBrokenSequence);
        Assert.Equal(3, report.EventCount);

        // No raw payload content: the stored row carries only the payload digest.
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var query = new NpgsqlCommand("SELECT payload_digest, event_digest, previous_event_digest, sequence FROM audit.audit_events ORDER BY sequence", connection);
        await using var reader = await query.ExecuteReaderAsync();
        long previousSequence = 0;
        var rowCount = 0;
        while (await reader.ReadAsync())
        {
            rowCount++;
            Assert.Matches("^[0-9a-f]{64}$", reader.GetString(0));
            Assert.Matches("^[0-9a-f]{64}$", reader.GetString(1));
            if (rowCount > 1)
            {
                Assert.Equal(previousSequence + 1, reader.GetInt64(3));
            }
            previousSequence = reader.GetInt64(3);
        }
        Assert.Equal(3, rowCount);
    }

    [Fact]
    public async Task Tampered_outcome_is_detected_with_exact_broken_sequence()
    {
        var host = await CreateHostAsync();
        if (host is null) return;
        var database = host.Value.Database;
        var adapter = host.Value.Adapter;
        await using var _ = database;
        using var factory = adapter.Factory;

        var trail = factory.Services.GetRequiredService<IAuditTrail>();
        for (var index = 0; index < 3; index++)
        {
            await AppendAsync(trail, actor: $"issuer|user-{index}");
        }

        // Owner-level tamper: disable the append-only guard, edit one stored field, re-enable.
        await WithTriggerDisabledAsync(database.ConnectionString, "UPDATE audit.audit_events SET outcome = 'forged' WHERE sequence = 2");

        var report = await trail.VerifyAsync();

        Assert.False(report.Verified);
        Assert.Equal(2, report.FirstBrokenSequence);
        Assert.Contains("digest mismatch", report.Reason);
    }

    [Fact]
    public async Task Tampered_digest_and_chain_break_are_detected()
    {
        var host = await CreateHostAsync();
        if (host is null) return;
        var database = host.Value.Database;
        var adapter = host.Value.Adapter;
        await using var _ = database;
        using var factory = adapter.Factory;

        var trail = factory.Services.GetRequiredService<IAuditTrail>();
        await AppendAsync(trail);
        await AppendAsync(trail);
        await AppendAsync(trail);

        await WithTriggerDisabledAsync(database.ConnectionString,
            "UPDATE audit.audit_events SET event_digest = repeat('f', 64) WHERE sequence = 3");
        var digestReport = await trail.VerifyAsync();
        Assert.False(digestReport.Verified);
        Assert.Equal(3, digestReport.FirstBrokenSequence);
        Assert.Contains("digest mismatch", digestReport.Reason);

        // The digest covers previous_event_digest, so editing the linkage alone also surfaces as
        // a digest mismatch at the edited sequence; pure chain-linkage breaks are exercised by
        // the deleted-row test below.
        await WithTriggerDisabledAsync(database.ConnectionString,
            "UPDATE audit.audit_events SET previous_event_digest = repeat('e', 64) WHERE sequence = 2");
        var linkageReport = await trail.VerifyAsync();
        Assert.False(linkageReport.Verified);
        Assert.Equal(2, linkageReport.FirstBrokenSequence);
    }

    [Fact]
    public async Task Deleted_row_and_foreign_row_are_detected()
    {
        var host = await CreateHostAsync();
        if (host is null) return;
        var database = host.Value.Database;
        var adapter = host.Value.Adapter;
        await using var _ = database;
        using var factory = adapter.Factory;

        var trail = factory.Services.GetRequiredService<IAuditTrail>();
        await AppendAsync(trail);
        await AppendAsync(trail);
        await AppendAsync(trail);

        // Delete a middle row: the successor no longer binds to its predecessor's digest.
        await WithTriggerDisabledAsync(database.ConnectionString, "DELETE FROM audit.audit_events WHERE sequence = 2");
        var deletedReport = await trail.VerifyAsync();
        Assert.False(deletedReport.Verified);
        Assert.Equal(3, deletedReport.FirstBrokenSequence);
        Assert.Contains("Chain break", deletedReport.Reason);

        // Restore deletion-consistent state, then delete the head: the chain state detects it.
        await WithTriggerDisabledAsync(database.ConnectionString, "DELETE FROM audit.audit_events WHERE sequence = 3");
        var headDeletedReport = await trail.VerifyAsync();
        Assert.False(headDeletedReport.Verified);
        Assert.NotNull(headDeletedReport.Reason);

        // A foreign row inserted with arbitrary digests (the append-only trigger only guards
        // UPDATE/DELETE; unauthorized INSERTs are caught by verification) is detected.
        await WithTriggerDisabledAsync(database.ConnectionString, """
            INSERT INTO audit.audit_events
                (sequence, event_id, timestamp, actor_identity, action, outcome, payload_digest, previous_event_digest, event_digest)
            VALUES
                (99, gen_random_uuid(), now(), 'attacker', 'audit.read', 'ok', repeat('1', 64), repeat('2', 64), repeat('3', 64))
            """);
        var foreignReport = await trail.VerifyAsync();
        Assert.False(foreignReport.Verified);
        Assert.NotNull(foreignReport.Reason);
    }

    [Fact]
    public async Task Append_only_trigger_rejects_update_and_delete()
    {
        var host = await CreateHostAsync();
        if (host is null) return;
        var database = host.Value.Database;
        var adapter = host.Value.Adapter;
        await using var _ = database;
        using var factory = adapter.Factory;

        var trail = factory.Services.GetRequiredService<IAuditTrail>();
        await AppendAsync(trail);

        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();

        await using var update = new NpgsqlCommand("UPDATE audit.audit_events SET outcome = 'x'", connection);
        var updateException = await Assert.ThrowsAsync<PostgresException>(() => update.ExecuteNonQueryAsync());
        Assert.Contains("append-only", updateException.MessageText);

        await using var delete = new NpgsqlCommand("DELETE FROM audit.audit_events", connection);
        var deleteException = await Assert.ThrowsAsync<PostgresException>(() => delete.ExecuteNonQueryAsync());
        Assert.Contains("append-only", deleteException.MessageText);
    }

    [Fact]
    public async Task Concurrent_appends_stay_sequential_and_verifiable()
    {
        var host = await CreateHostAsync();
        if (host is null) return;
        var database = host.Value.Database;
        var adapter = host.Value.Adapter;
        await using var _ = database;
        using var factory = adapter.Factory;

        var trail = factory.Services.GetRequiredService<IAuditTrail>();
        var appends = Enumerable.Range(0, 8).Select(_ => AppendAsync(trail, actor: $"issuer|user-{Random.Shared.Next(100)}"));
        var sequences = (await Task.WhenAll(appends)).OrderBy(sequence => sequence).ToArray();

        // Every append got a unique sequence and the committed order is gap-free per the lock.
        Assert.Equal(8, sequences.Distinct().Count());
        Assert.Equal(1, sequences.First());
        Assert.Equal(Enumerable.Range(1, 8).Select(index => (long)index).ToArray(), sequences);

        var report = await trail.VerifyAsync();
        Assert.True(report.Verified, report.Reason);
        Assert.Equal(8, report.EventCount);
    }

    [Fact]
    public async Task Invalid_draft_fails_closed_with_actionable_message()
    {
        var host = await CreateHostAsync();
        if (host is null) return;
        var database = host.Value.Database;
        var adapter = host.Value.Adapter;
        await using var _ = database;
        using var factory = adapter.Factory;

        var trail = factory.Services.GetRequiredService<IAuditTrail>();

        var unknownAction = await Assert.ThrowsAsync<AuditEventValidationException>(() =>
            trail.AppendAsync(new AuditEventDraft { Action = "patient.record_viewed" }));
        Assert.Contains("not a known taxonomy slug", unknownAction.Message);

        var tooLong = await Assert.ThrowsAsync<AuditEventValidationException>(() =>
            trail.AppendAsync(new AuditEventDraft
            {
                Action = AuditActions.AuditRead,
                Justification = new string('x', 513),
            }));
        Assert.Contains("justification", tooLong.Message);
    }

    [Fact]
    public async Task Missing_audit_schema_fails_closed()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;
        await using var _ = database;

        var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
            // Simulate a degraded/incompatible database: owner drops the audit schema.
            await using var connection = new NpgsqlConnection(database.ConnectionString);
            await connection.OpenAsync();
            await using var drop = new NpgsqlCommand("DROP SCHEMA audit CASCADE", connection);
            await drop.ExecuteNonQueryAsync();
        }

        var trail = factory.Services.GetRequiredService<IAuditTrail>();
        var appendException = await Assert.ThrowsAsync<AuditTrailUnavailableException>(() =>
            trail.AppendAsync(new AuditEventDraft { Action = AuditActions.AuditRead }));
        Assert.Contains("audit schema is applied", appendException.Message);

        var verifyException = await Assert.ThrowsAsync<AuditTrailUnavailableException>(() => trail.VerifyAsync());
        Assert.Contains("fails closed", verifyException.Message);

        var listException = await Assert.ThrowsAsync<AuditTrailUnavailableException>(() => trail.ListAsync(RadPlan.Contracts.Pagination.PageRequest.Create()));
        Assert.Contains("fails closed", listException.Message);
    }

    private static async Task WithTriggerDisabledAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using (var disable = new NpgsqlCommand("ALTER TABLE audit.audit_events DISABLE TRIGGER audit_events_append_only", connection))
        {
            await disable.ExecuteNonQueryAsync();
        }

        await using (var mutate = new NpgsqlCommand(sql, connection))
        {
            await mutate.ExecuteNonQueryAsync();
        }

        await using (var enable = new NpgsqlCommand("ALTER TABLE audit.audit_events ENABLE TRIGGER audit_events_append_only", connection))
        {
            await enable.ExecuteNonQueryAsync();
        }
    }

    /// <summary>Adapter so the <see cref="PostgresTestDatabase"/> can be disposed before the factory.</summary>
    private sealed class WebApplicationFactoryAdapter : IDisposable
    {
        public WebApplicationFactoryAdapter(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory) => Factory = factory;

        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }

        public void Dispose() => Factory.Dispose();
    }
}

/// <summary>
/// Permission enforcement and audit-read self-recording over HTTP (T1.5.3).
/// </summary>
public sealed class AuditEndpointTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;
    private readonly WebApplicationFactory<Program>? _factory;

    public AuditEndpointTests()
    {
        var created = PostgresTestDatabase.CreateAsync().GetAwaiter().GetResult();
        if (!created.IsAvailable) return;
        _database = created;
        _factory = TestAuthentication.CreateFactory(connectionString: _database.ConnectionString);
        using var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Audit_events_require_authentication_and_audit_read_permission()
    {
        if (_factory is null) return;

        using var anonymous = _factory.CreateClient();
        using var unauthenticated = await anonymous.GetAsync("/api/v1/audit/events");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

        using var forbiddenClient = _factory.CreateClient();
        forbiddenClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TestAuthentication.CreateToken(subject: "no-audit", roles: ["planner"]));
        using var forbidden = await forbiddenClient.GetAsync("/api/v1/audit/events");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var json = JsonDocument.Parse(await forbidden.Content.ReadAsStringAsync());
        Assert.Equal("forbidden", json.RootElement.GetProperty("code").GetString());

        using var allowedClient = _factory.CreateClient();
        allowedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TestAuthentication.CreateToken(subject: "auditor", roles: ["admin"]));
        using var allowed = await allowedClient.GetAsync("/api/v1/audit/events");
        Assert.True(allowed.StatusCode == HttpStatusCode.OK, await allowed.Content.ReadAsStringAsync());
        using var page = JsonDocument.Parse(await allowed.Content.ReadAsStringAsync());
        Assert.True(page.RootElement.GetProperty("items").GetArrayLength() >= 1);
    }

    [Fact]
    public async Task Audit_reads_are_self_recorded_and_verification_reports_clean()
    {
        if (_factory is null) return;

        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TestAuthentication.CreateToken(subject: "auditor", roles: ["admin"]));

        using var events = await client.GetAsync("/api/v1/audit/events?limit=5");
        Assert.Equal(HttpStatusCode.OK, events.StatusCode);

        using var verify = await client.GetAsync("/api/v1/audit/verify");
        Assert.True(verify.StatusCode == HttpStatusCode.OK, await verify.Content.ReadAsStringAsync());
        using var report = JsonDocument.Parse(await verify.Content.ReadAsStringAsync());
        Assert.True(report.RootElement.GetProperty("verified").GetBoolean());
        Assert.Equal(JsonValueKind.Null, report.RootElement.GetProperty("firstBrokenSequence").ValueKind);

        // The verify call is itself audited: at least two audit.read/audit.verify events exist.
        using var after = await client.GetAsync("/api/v1/audit/events?limit=200");
        using var page = JsonDocument.Parse(await after.Content.ReadAsStringAsync());
        var actions = page.RootElement.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("action").GetString())
            .Where(action => action is AuditActions.AuditRead or AuditActions.AuditVerify)
            .ToList();
        Assert.Contains(AuditActions.AuditRead, actions);
        Assert.Contains(AuditActions.AuditVerify, actions);
    }

    public void Dispose()
    {
        _factory?.Dispose();
        _database?.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
