using System.IdentityModel.Tokens.Jwt;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using RadPlan.Audit;
using RadPlan.Contracts.Audit;
using RadPlan.Persistence;
using RadPlan.Persistence.Clinical;
using RadPlan.Persistence.Workspace;
using Xunit.Abstractions;

namespace RadPlan.Recovery.Tests;

/// <summary>
/// Isolated PostgreSQL database per fault scenario (never mutates the shared service database).
/// Also exposes an admin connection string used to terminate server backend PIDs, simulating
/// abrupt process crash / power loss where PostgreSQL must roll back uncommitted work on its own.
/// </summary>
internal sealed class PostgresFaultDatabase : IAsyncDisposable
{
    private readonly string _adminConnectionString;
    private readonly string _databaseName;

    private PostgresFaultDatabase(bool isAvailable, string adminConnectionString, string databaseName, string connectionString)
    {
        IsAvailable = isAvailable;
        _adminConnectionString = adminConnectionString;
        _databaseName = databaseName;
        ConnectionString = connectionString;
    }

    public bool IsAvailable { get; }
    public string ConnectionString { get; }
    public string AdminConnectionString => _adminConnectionString;
    public string DatabaseName => _databaseName;

    public static async Task<PostgresFaultDatabase> CreateAsync()
    {
        var configured = Environment.GetEnvironmentVariable("RADPLAN_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(configured))
        {
            return new PostgresFaultDatabase(false, string.Empty, string.Empty, string.Empty);
        }

        var adminBuilder = new NpgsqlConnectionStringBuilder(configured)
        {
            Database = "postgres",
            Pooling = false,
        };
        var databaseName = "radplan_fault_" + Guid.NewGuid().ToString("N")[..12];
        await using (var admin = new NpgsqlConnection(adminBuilder.ConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin);
            await create.ExecuteNonQueryAsync();
        }

        var testBuilder = new NpgsqlConnectionStringBuilder(configured)
        {
            Database = databaseName,
            Pooling = false,
        };
        return new PostgresFaultDatabase(true, adminBuilder.ConnectionString, databaseName, testBuilder.ConnectionString);
    }

    /// <summary>
    /// Abruptly terminates every other backend session connected to THIS isolated fault database.
    /// The server rolls back their uncommitted transactions exactly as if the host lost power or
    /// the client processes were SIGKILLed (no graceful EF rollback runs in the victim session).
    /// </summary>
    public int TerminateWorkloadBackendsSync()
    {
        using var admin = new NpgsqlConnection(AdminConnectionString);
        admin.Open();
        using var cmd = new NpgsqlCommand(
            $"SELECT count(pg_terminate_backend(pid))::int FROM pg_stat_activity WHERE datname = '{_databaseName}' AND pid <> pg_backend_pid() AND backend_type = 'client backend'",
            admin);
        return (int)cmd.ExecuteScalar()!;
    }

    public async ValueTask DisposeAsync()
    {
        if (!IsAvailable) return;
        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(AdminConnectionString);
        await admin.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)", admin);
        await drop.ExecuteNonQueryAsync();
    }

    public static string UnreachableConnectionString()
    {
        var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return $"Host=127.0.0.1;Port={port};Database=postgres;Username=radplan;Password=radplan;Timeout=1;Command Timeout=2;Pooling=false";
    }
}

internal static class RecoveryHosts
{
    public const string Owner = "https://identity.example|fault-planner";
    public const string PlannerTokenSubject = "fault-planner";

    public static ServiceProvider BuildProvider(string connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Persistence:ConnectionString"] = connectionString })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPersistence(configuration);
        services.AddAuditTrail(configuration);
        return services.BuildServiceProvider();
    }

    public static async Task<(Guid PatientId, Guid ObjectId, Guid RevisionId, string Token)> SeedPlanDraftAsync(
        IServiceProvider provider, string label = "Fault test plan")
    {
        await provider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        var actor = new ClinicalActor(Owner, "planner", "fault seed");
        var patientId = (await provider.GetRequiredService<PatientIdentityService>()
            .RegisterPatientAsync(actor, "HOSP-FAULT", $"MRN-{Guid.NewGuid():N}")).PatientId!.Value;
        var objectId = (await provider.GetRequiredService<ClinicalGraphService>()
            .RegisterObjectAsync(actor, patientId, ClinicalObjectKind.Plan, label)).ObjectId;
        var created = await CreateDraftAsync(provider, objectId);
        return (patientId, objectId, created.RevisionId, created.Token);
    }

    public static async Task<(Guid RevisionId, string Token)> CreateDraftAsync(IServiceProvider provider, Guid objectId)
    {
        var actor = new ClinicalActor(Owner, "planner", "fault seed");
        var created = await provider.GetRequiredService<ClinicalRevisionService>().CreateDraftAsync(
            actor,
            objectId,
            ContentHash(1),
            [
                new RevisionProvenanceDraft(
                    ClinicalProvenanceEntryType.SchemaVersion,
                    ExternalReference: HistoricalPlanRules.CurrentPlanContentSchemaVersion,
                    Detail: HistoricalPlanRules.SchemaVersionProvenanceDetail),
                new RevisionProvenanceDraft(ClinicalProvenanceEntryType.Artifact, ArtifactSha256: ContentHash(1)),
            ]);
        return (created.RevisionId, created.RevisionToken);
    }

    public static string ContentHash(int seed) => seed.ToString("D64");

    public static Func<RadPlanDbContext, WorkspaceCommandRecord, CancellationToken, Task> AuditCallback(IAuditTrail audit) =>
        (context, row, ct) => audit.AppendAsync(
            new AuditEventDraft
            {
                Action = AuditActions.WorkspaceCommandCommitted,
                ActorIdentity = row.ActorIdentity,
                ActorRole = "planner",
                Outcome = "ok",
                TargetObjectId = row.ObjectId.ToString(),
                TargetRevision = row.ResultingRevisionToken,
                Payload = new Dictionary<string, object?>
                {
                    ["command_kind"] = row.CommandKind,
                    ["revision_no"] = row.ResultingRevisionNo,
                },
            },
            context,
            ct);

    public static string CreateToken(string subject, params string[] roles)
    {
        var now = DateTimeOffset.UtcNow;
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, subject),
            new("name", subject),
        };
        foreach (var role in roles) claims.Add(new Claim("role", role));
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes("radplan-test-signing-key-0123456789abcdef")),
            SecurityAlgorithms.HmacSha256);
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: "https://radplan.test/dev",
            audience: "radplan-api",
            claims: claims,
            notBefore: now.AddMinutes(-1).UtcDateTime,
            expires: now.AddMinutes(10).UtcDateTime,
            signingCredentials: credentials));
    }

    public static WebApplicationFactory<Program> CreateHttpFactory(
        string connectionString,
        IReadOnlyDictionary<string, string?>? extraConfiguration = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                var values = new Dictionary<string, string?>
                {
                    ["Authentication:Mode"] = "Development",
                    ["Authentication:SigningKey"] = "radplan-test-signing-key-0123456789abcdef",
                    ["Authentication:DevelopmentIssuer"] = "https://radplan.test/dev",
                    ["Authentication:Audience"] = "radplan-api",
                    ["Authentication:RoleClaimType"] = "role",
                    ["Persistence:ConnectionString"] = connectionString,
                };
                if (extraConfiguration is not null)
                {
                    foreach (var pair in extraConfiguration) values[pair.Key] = pair.Value;
                }
                configuration.AddInMemoryCollection(values);
            });
        });
}
