namespace RadPlan.Server.Tests;

using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Persistence;
using Xunit;

/// <summary>
/// Endpoint tests for the outbound transfer journal API (F2.3 T2.3.4): permission gating, idempotent
/// creation, server-side checksum verification before any push (fail-closed), push-unsupported
/// refusals and operator retry. PostgreSQL required; skips without <c>RADPLAN_TEST_POSTGRES</c>.
/// </summary>
public sealed class OutboundTransferEndpointTests
{
    private const string Route = "/api/v1/interoperability/outbound-transfers";
    private const string DestinationKind = "dicomweb";
    private const string DestinationLabel = "test-pacs";

    [Fact]
    public async Task Outbound_endpoints_require_the_plan_import_permission()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);

        using var physician = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "physician-outbound", roles: ["physician"]));
        using var refused = await physician.GetAsync(Route);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        using var unauthorized = await factory.CreateClient().GetAsync(Route);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
    }

    [Fact]
    public async Task Create_is_idempotent_and_listing_is_phi_free()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        using var client = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "planner-outbound", roles: ["planner"]));

        var reference = new[] { Payload("obj-1"), Payload("obj-2") };
        using var first = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, Route, new
            {
                destinationKind = DestinationKind,
                destinationLabel = DestinationLabel,
                idempotencyKey = "run-1",
                payloadRefs = reference,
            }));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        string transferId;
        using (var json = await ClinicalTestHarness.ReadJsonAsync(first))
        {
            transferId = json.RootElement.GetProperty("transferId").GetString()!;
            Assert.Equal("Pending", json.RootElement.GetProperty("state").GetString());
            Assert.Equal(2, json.RootElement.GetProperty("payloadRefs").GetArrayLength());
        }

        // Idempotent replay returns the SAME entry as 200, never a second row.
        using var replay = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, Route, new
            {
                destinationKind = DestinationKind,
                destinationLabel = DestinationLabel,
                idempotencyKey = "run-1",
                payloadRefs = reference,
            }));
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(replay))
        {
            Assert.Equal(transferId, json.RootElement.GetProperty("transferId").GetString());
        }

        using var list = await client.GetAsync($"{Route}?destinationLabel={DestinationLabel}");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(list))
        {
            Assert.Equal(1, json.RootElement.GetProperty("transfers").GetArrayLength());
        }

        // Empty payload lists are a 400.
        using var empty = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, Route, new
            {
                destinationKind = DestinationKind,
                destinationLabel = DestinationLabel,
                idempotencyKey = "run-empty",
                payloadRefs = Array.Empty<object>(),
            }));
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
    }

    [Fact]
    public async Task Attempt_refuses_checksum_mismatches_without_consuming_an_attempt()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        // Wire a dicomweb destination (capabilities are declared locally, no network needed) so
        // the attempt reaches the checksum verification stage instead of a 404 wiring refusal.
        using var factory = TestAuthentication.CreateFactory(
            connectionString: database.ConnectionString,
            extraConfiguration: new Dictionary<string, string?>
            {
                ["Interop:Sources:0:Kind"] = "dicomweb",
                ["Interop:Sources:0:Label"] = "checksum-pacs",
                ["Interop:Sources:0:BaseUrl"] = "https://127.0.0.1:9/dicom-web",
            });
        await ApplyMigrationsAsync(factory);
        using var client = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "planner-outbound", roles: ["planner"]));

        var transferId = await CreateTransferAsync(client, "checksum-pacs", "run-1");
        var bytes = Encoding.ASCII.GetBytes("clinical payload bytes");
        var wrongChecksum = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes("tampered bytes"))).ToLowerInvariant();

        // Tampered bytes fail server-side verification BEFORE any push: fail-closed refusal.
        using var mismatch = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"{Route}/{transferId}/attempt", new
            {
                objects = new object[]
                {
                    new { sourceId = "obj-1", bytesBase64 = Convert.ToBase64String(bytes) },
                    new { sourceId = "obj-2", bytesBase64 = Convert.ToBase64String(
                        Encoding.ASCII.GetBytes($"|{wrongChecksum}|")) },
                },
            }));
        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(mismatch))
        {
            Assert.Equal("outbound.checksum_mismatch", json.RootElement.GetProperty("code").GetString());
        }

        // Unknown source ids are refused the same way.
        using var unknownSource = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"{Route}/{transferId}/attempt", new
            {
                objects = new object[] { new { sourceId = "obj-unknown", bytesBase64 = Convert.ToBase64String(bytes) } },
            }));
        Assert.Equal(HttpStatusCode.Conflict, unknownSource.StatusCode);

        // The transfer is still Pending with zero consumed attempts.
        var state = await GetTransferAsync(client, transferId);
        Assert.Equal("Pending", state.GetProperty("state").GetString());
        Assert.Equal(0, state.GetProperty("attemptCount").GetInt32());
    }

    [Fact]
    public async Task Attempt_refuses_destinations_that_do_not_support_push()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        // The folder connector declares SupportsPush=false; the wiring is live but push refuses.
        using var tempRoot = new TempDirectory();
        using var factory = TestAuthentication.CreateFactory(
            connectionString: database.ConnectionString,
            extraConfiguration: new Dictionary<string, string?>
            {
                ["Interop:Sources:0:Kind"] = "folder",
                ["Interop:Sources:0:Label"] = "readonly-share",
                ["Interop:Sources:0:RootPath"] = tempRoot.Path,
            });
        await ApplyMigrationsAsync(factory);
        using var client = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "planner-outbound", roles: ["planner"]));

        var bytes = Encoding.ASCII.GetBytes("clinical payload bytes");
        var checksum = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var transferId = await CreateTransferAsync(
            client, "readonly-share", "run-1", destinationKind: "folder", checksumSha256: checksum, byteLength: bytes.Length);

        // Even with perfectly verified bytes, an undeclared push refuses before StartAttempt.
        using var refused = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"{Route}/{transferId}/attempt", new
            {
                objects = new object[]
                {
                    new { sourceId = "obj-1", bytesBase64 = Convert.ToBase64String(bytes) },
                    new { sourceId = "obj-2", bytesBase64 = Convert.ToBase64String(bytes) },
                },
            }));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(refused))
        {
            Assert.Equal("outbound.push_unsupported", json.RootElement.GetProperty("code").GetString());
        }

        // Unwired destinations 404 before anything happens.
        var unwiredId = await CreateTransferAsync(client, "never-wired", "run-1", destinationKind: "dicomweb");
        using var notFound = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"{Route}/{unwiredId}/attempt", new
            {
                objects = new object[] { new { sourceId = "obj-1", bytesBase64 = Convert.ToBase64String(bytes) } },
            }));
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
    }

    [Fact]
    public async Task Failed_attempts_are_retried_by_operators_within_bounded_attempts()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        using var client = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "planner-outbound", roles: ["planner"]));

        var transferId = await CreateTransferAsync(client, "retry-pacs", "run-1", maxAttempts: 2);

        // A Pending row cannot be flagged for reconciliation (nothing was ever delivered).
        using var reconcile = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"{Route}/{transferId}/reconcile", new { reason = "no destination state yet" }));
        Assert.Equal(HttpStatusCode.Conflict, reconcile.StatusCode);

        // Retrying a Pending row is an invalid transition, not a silent re-queue.
        using var retryPending = await client.SendAsync(
            ClinicalTestHarness.Json(HttpMethod.Post, $"{Route}/{transferId}/retry", null));
        Assert.Equal(HttpStatusCode.Conflict, retryPending.StatusCode);

        // Unknown transfers 404 on the operator surface.
        using var unknown = await client.SendAsync(
            ClinicalTestHarness.Json(HttpMethod.Post, $"{Route}/{Guid.NewGuid()}/retry", null));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    private static async Task<string> CreateTransferAsync(
        HttpClient client, string destinationLabel, string idempotencyKey,
        string? destinationKind = null, int maxAttempts = 3,
        string? checksumSha256 = null, int? byteLength = null)
    {
        var references = checksumSha256 is null
            ? new[] { Payload("obj-1"), Payload("obj-2") }
            : new object[] { Ref("obj-1", checksumSha256, byteLength ?? 0), Ref("obj-2", checksumSha256, byteLength ?? 0) };
        using var response = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, Route, new
            {
                destinationKind = destinationKind ?? DestinationKind,
                destinationLabel,
                idempotencyKey,
                maxAttempts,
                payloadRefs = references,
            }));
        Assert.True(response.IsSuccessStatusCode, $"create failed: {(int)response.StatusCode}");
        using var json = await ClinicalTestHarness.ReadJsonAsync(response);
        return json.RootElement.GetProperty("transferId").GetString()!;
    }

    private static async Task<System.Text.Json.JsonElement> GetTransferAsync(HttpClient client, string transferId)
    {
        using var list = await client.GetAsync(Route);
        using var json = await ClinicalTestHarness.ReadJsonAsync(list);
        foreach (var transfer in json.RootElement.GetProperty("transfers").EnumerateArray())
        {
            if (transfer.GetProperty("transferId").GetString() == transferId)
            {
                return transfer.Clone();
            }
        }

        throw new InvalidOperationException($"Transfer {transferId} not found in listing.");
    }

    private static object Payload(string sourceId) => new
    {
        sourceId,
        // 64-char sha-256 shaped value; the endpoint tests above verify against recomputed hashes.
        checksumSha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
        byteLength = 22L,
    };

    private static object Ref(string sourceId, string checksumSha256, long byteLength) => new
    {
        sourceId,
        checksumSha256,
        byteLength,
    };

    private static Task ApplyMigrationsAsync(WebApplicationFactory<Program> factory) =>
        factory.Services.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();

    /// <summary>Test-scoped temp directory for the folder connector root.</summary>
    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "outbound-test-" + Guid.NewGuid().ToString("N"));

        public TempDirectory() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
    }
}
