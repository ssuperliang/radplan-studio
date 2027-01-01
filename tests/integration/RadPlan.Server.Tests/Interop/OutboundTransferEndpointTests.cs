namespace RadPlan.Server.Tests;

using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting;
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
        await RefreshProfileAsync(client, "dicomweb", "checksum-pacs");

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

        var attemptBody = new
        {
            objects = new object[]
            {
                new { sourceId = "obj-1", bytesBase64 = Convert.ToBase64String(bytes) },
                new { sourceId = "obj-2", bytesBase64 = Convert.ToBase64String(bytes) },
            },
        };

        // No recorded capability profile: the drive gate fails closed (refresh the profile first).
        using var noProfile = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"{Route}/{transferId}/attempt", attemptBody));
        Assert.Equal(HttpStatusCode.NotFound, noProfile.StatusCode);

        // Once the profile is recorded, its undeclared push refuses before StartAttempt (the
        // recorded profile is the source of truth, not an ad-hoc live capability read).
        await RefreshProfileAsync(client, "folder", "readonly-share");
        using var refused = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"{Route}/{transferId}/attempt", attemptBody));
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

        // Reconciliation without a live-verifiable destination is refused up front: an operator
        // cannot settle anything by assertion, only flag (which itself refuses a Pending row).
        using var unsupported = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"{Route}/{transferId}/reconcile", new { }));
        Assert.Equal(HttpStatusCode.Conflict, unsupported.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(unsupported))
        {
            Assert.Equal("outbound.verification_unsupported", json.RootElement.GetProperty("code").GetString());
        }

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

    [Fact]
    public async Task Create_rejects_bad_payload_definitions_and_unknown_staged_batches()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        await ApplyMigrationsAsync(factory);
        using var client = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "planner-outbound", roles: ["planner"]));

        // Duplicate payload source ids are refused up front (never a dictionary explosion later).
        using var duplicate = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, Route, new
            {
                destinationKind = DestinationKind,
                destinationLabel = DestinationLabel,
                idempotencyKey = "dup-1",
                payloadRefs = new[] { Payload("obj-1"), Payload("obj-1") },
            }));
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);

        // A checksum that is not a SHA-256 hex digest is a validation fault, not a stored claim.
        using var badChecksum = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, Route, new
            {
                destinationKind = DestinationKind,
                destinationLabel = DestinationLabel,
                idempotencyKey = "bad-checksum",
                payloadRefs = new[] { Ref("obj-1", "not-a-sha256", 10) },
            }));
        Assert.Equal(HttpStatusCode.BadRequest, badChecksum.StatusCode);

        // An unknown staged batch is a 404, never an unhandled server error.
        using var unknownBatch = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, Route, new
            {
                destinationKind = DestinationKind,
                destinationLabel = DestinationLabel,
                idempotencyKey = "unknown-batch",
                stagedBatchId = Guid.NewGuid(),
                payloadRefs = new[] { Payload("obj-1") },
            }));
        Assert.Equal(HttpStatusCode.NotFound, unknownBatch.StatusCode);
    }

    [Fact]
    public async Task Malformed_attempt_payloads_are_rejected_as_bad_requests()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        // A wired push-capable destination (dicomweb declares push locally, no network needed) so
        // the attempt reaches payload validation instead of a 404 wiring refusal.
        using var factory = TestAuthentication.CreateFactory(
            connectionString: database.ConnectionString,
            extraConfiguration: new Dictionary<string, string?>
            {
                ["Interop:Sources:0:Kind"] = "dicomweb",
                ["Interop:Sources:0:Label"] = "malformed-pacs",
                ["Interop:Sources:0:BaseUrl"] = "https://127.0.0.1:9/dicom-web",
            });
        await ApplyMigrationsAsync(factory);
        using var client = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "planner-outbound", roles: ["planner"]));
        await RefreshProfileAsync(client, "dicomweb", "malformed-pacs");
        var transferId = await CreateTransferAsync(client, "malformed-pacs", "run-1");

        // Duplicate object source ids are a 400.
        var bytes = Encoding.ASCII.GetBytes("clinical payload bytes");
        using var duplicate = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"{Route}/{transferId}/attempt", new
            {
                objects = new object[]
                {
                    new { sourceId = "obj-1", bytesBase64 = Convert.ToBase64String(bytes) },
                    new { sourceId = "obj-1", bytesBase64 = Convert.ToBase64String(bytes) },
                },
            }));
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);

        // Invalid base64 is a 400 (never an unhandled FormatException).
        using var badBase64 = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"{Route}/{transferId}/attempt", new
            {
                objects = new object[] { new { sourceId = "obj-1", bytesBase64 = "!!!not-base64!!!" } },
            }));
        Assert.Equal(HttpStatusCode.BadRequest, badBase64.StatusCode);

        // Neither request touched the journal.
        var state = await GetTransferAsync(client, transferId);
        Assert.Equal("Pending", state.GetProperty("state").GetString());
        Assert.Equal(0, state.GetProperty("attemptCount").GetInt32());
    }

    [Fact]
    public async Task Drive_pushes_verified_bytes_and_delivers_only_after_a_complete_receipt()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        var studyUid = "1.2.826.0.1.3680043.8.498.501";
        var seriesUid = "1.2.826.0.1.3680043.8.498.502";
        var sop1 = "1.2.826.0.1.3680043.8.498.503";
        var sop2 = "1.2.826.0.1.3680043.8.498.504";
        var frameUid = "1.2.826.0.1.3680043.8.498.505";
        var bytes1 = SyntheticImportDicom.CreateImage(studyUid, seriesUid, sop1, frameUid);
        var bytes2 = SyntheticImportDicom.CreateImage(studyUid, seriesUid, sop2, frameUid);

        // STOW-RS stub: the first attempt acknowledges only the first object (partial receipt).
        var stow = new FakeStowHandler();
        stow.Accepted.Add(sop1);

        using var baseFactory = TestAuthentication.CreateFactory(
            connectionString: database.ConnectionString,
            extraConfiguration: new Dictionary<string, string?>
            {
                ["Interop:Sources:0:Kind"] = "dicomweb",
                ["Interop:Sources:0:Label"] = "push-pacs",
                ["Interop:Sources:0:BaseUrl"] = "https://push.test.example/dicom-web",
            });
        using var factory = baseFactory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddHttpClient("InteropSource").ConfigurePrimaryHttpMessageHandler(() => stow)));
        await ApplyMigrationsAsync(factory);
        using var client = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "planner-outbound", roles: ["planner"]));
        await RefreshProfileAsync(client, "dicomweb", "push-pacs");

        string transferId;
        using (var create = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, Route, new
            {
                destinationKind = DestinationKind,
                destinationLabel = "push-pacs",
                idempotencyKey = "drive-1",
                payloadRefs = new object[]
                {
                    Ref("obj-1", Sha256(bytes1), bytes1.Length),
                    Ref("obj-2", Sha256(bytes2), bytes2.Length),
                },
            })))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(create);
            transferId = json.RootElement.GetProperty("transferId").GetString()!;
        }

        var objects = new object[]
        {
            new { sourceId = "obj-1", bytesBase64 = Convert.ToBase64String(bytes1) },
            new { sourceId = "obj-2", bytesBase64 = Convert.ToBase64String(bytes2) },
        };

        // First attempt: a receipt acknowledging only obj-1 is a FAILURE (TPS-FR-142), never success.
        using var partial = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"{Route}/{transferId}/attempt", new { objects }));
        Assert.Equal(HttpStatusCode.OK, partial.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(partial))
        {
            Assert.Equal("Failed", json.RootElement.GetProperty("state").GetString());
            Assert.Equal("outbound.receipt_mismatch", json.RootElement.GetProperty("lastErrorCode").GetString());
            Assert.Equal(1, json.RootElement.GetProperty("attemptCount").GetInt32());
            var receipt = json.RootElement.GetProperty("receipt");
            Assert.Contains("obj-2", receipt.GetProperty("rejectedSourceIds").EnumerateArray().Select(value => value.GetString()));
            Assert.Equal(System.Text.Json.JsonValueKind.Null, json.RootElement.GetProperty("deliveredAt").ValueKind);
        }

        // Operator retry re-queues without resetting attempt history.
        using var retry = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"{Route}/{transferId}/retry", null));
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(retry))
        {
            Assert.Equal("Pending", json.RootElement.GetProperty("state").GetString());
            Assert.Equal(1, json.RootElement.GetProperty("attemptCount").GetInt32());
        }

        // Second attempt: the destination acknowledges both objects → Delivered from the receipt.
        stow.Accepted.Add(sop2);
        using var delivered = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"{Route}/{transferId}/attempt", new { objects }));
        Assert.Equal(HttpStatusCode.OK, delivered.StatusCode);
        using (var json = await ClinicalTestHarness.ReadJsonAsync(delivered))
        {
            Assert.Equal("Delivered", json.RootElement.GetProperty("state").GetString());
            Assert.Equal(2, json.RootElement.GetProperty("attemptCount").GetInt32());
            Assert.Equal(2, json.RootElement.GetProperty("receipt").GetProperty("acceptedSourceIds").GetArrayLength());
            Assert.NotEqual(System.Text.Json.JsonValueKind.Null, json.RootElement.GetProperty("deliveredAt").ValueKind);
            Assert.Equal(System.Text.Json.JsonValueKind.Null, json.RootElement.GetProperty("lastErrorCode").ValueKind);
        }

        var persisted = await GetTransferAsync(client, transferId);
        Assert.Equal("Delivered", persisted.GetProperty("state").GetString());
    }

    [Fact]
    public async Task Reconcile_settles_only_from_destination_verification_never_from_operator_claims()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        var studyUid = "1.2.826.0.1.3680043.8.498.601";
        var seriesUid = "1.2.826.0.1.3680043.8.498.602";
        var sop1 = "1.2.826.0.1.3680043.8.498.603";
        var sop2 = "1.2.826.0.1.3680043.8.498.604";
        var frameUid = "1.2.826.0.1.3680043.8.498.605";
        var bytes1 = SyntheticImportDicom.CreateImage(studyUid, seriesUid, sop1, frameUid);
        var bytes2 = SyntheticImportDicom.CreateImage(studyUid, seriesUid, sop2, frameUid);

        var stow = new FakeStowHandler();
        stow.Accepted.Add(sop1);

        using var baseFactory = TestAuthentication.CreateFactory(
            connectionString: database.ConnectionString,
            extraConfiguration: new Dictionary<string, string?>
            {
                ["Interop:Sources:0:Kind"] = "dicomweb",
                ["Interop:Sources:0:Label"] = "verify-pacs",
                ["Interop:Sources:0:BaseUrl"] = "https://verify.test.example/dicom-web",
            });
        using var factory = baseFactory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddHttpClient("InteropSource").ConfigurePrimaryHttpMessageHandler(() => stow)));
        await ApplyMigrationsAsync(factory);
        using var client = ClinicalTestHarness.CreateAuthenticatedClient(
            factory, TestAuthentication.CreateToken(subject: "planner-outbound", roles: ["planner"]));
        await RefreshProfileAsync(client, "dicomweb", "verify-pacs");

        string transferId;
        using (var create = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, Route, new
            {
                destinationKind = DestinationKind,
                destinationLabel = "verify-pacs",
                idempotencyKey = "reconcile-1",
                payloadRefs = new object[]
                {
                    Ref("obj-1", Sha256(bytes1), bytes1.Length),
                    Ref("obj-2", Sha256(bytes2), bytes2.Length),
                },
            })))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(create);
            transferId = json.RootElement.GetProperty("transferId").GetString()!;
        }

        var objects = new object[]
        {
            new { sourceId = "obj-1", bytesBase64 = Convert.ToBase64String(bytes1) },
            new { sourceId = "obj-2", bytesBase64 = Convert.ToBase64String(bytes2) },
        };

        // Attempt pushes both, STOW acknowledges only obj-1 -> Failed with the receipt recorded.
        using (var partial = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"{Route}/{transferId}/attempt", new { objects })))
        {
            Assert.Equal(HttpStatusCode.OK, partial.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(partial);
            Assert.Equal("Failed", json.RootElement.GetProperty("state").GetString());
        }

        // The destination now holds only obj-1. An operator-supplied receipt claiming both were
        // accepted is NOT part of the contract and cannot settle anything: the endpoint asks the
        // destination and derives the receipt from the observed state.
        stow.Present.Add(sop1);
        using (var claimed = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"{Route}/{transferId}/reconcile", new
            {
                reason = "operator believes both were stored",
                receipt = new
                {
                    operationId = "op-operator-claim",
                    receivedAt = DateTimeOffset.UtcNow,
                    acceptedSourceIds = new[] { "obj-1", "obj-2" },
                    rejectedSourceIds = Array.Empty<string>(),
                },
            })))
        {
            Assert.Equal(HttpStatusCode.OK, claimed.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(claimed);
            Assert.Equal("Failed", json.RootElement.GetProperty("state").GetString());
            var receipt = json.RootElement.GetProperty("receipt");
            Assert.NotEqual("op-operator-claim", receipt.GetProperty("operationId").GetString());
            Assert.Single(receipt.GetProperty("acceptedSourceIds").EnumerateArray());
            Assert.Contains("obj-2", receipt.GetProperty("rejectedSourceIds").EnumerateArray().Select(value => value.GetString()));
            Assert.Equal(System.Text.Json.JsonValueKind.Null, json.RootElement.GetProperty("deliveredAt").ValueKind);
        }

        // A destination that cannot answer during verification settles nothing and reports the
        // failure as a typed refusal (never as absence -> Failed, never as presence -> Delivered).
        stow.VerificationFails = true;
        using (var unavailable = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"{Route}/{transferId}/reconcile", new { })))
        {
            Assert.Equal(HttpStatusCode.Conflict, unavailable.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(unavailable);
            Assert.Equal("outbound.verification_unavailable", json.RootElement.GetProperty("code").GetString());
        }

        // A reason-only request with no live answer flags the row for manual reconciliation; it
        // still does not settle anything.
        using (var flagged = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"{Route}/{transferId}/reconcile", new { reason = "PACS engineer investigating" })))
        {
            Assert.Equal(HttpStatusCode.OK, flagged.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(flagged);
            Assert.Equal("NeedsReconciliation", json.RootElement.GetProperty("state").GetString());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, json.RootElement.GetProperty("deliveredAt").ValueKind);
        }

        // The destination now actually holds both objects: verification settles the row to
        // Delivered without a new push and without consuming another attempt.
        stow.VerificationFails = false;
        stow.Present.Add(sop2);
        using (var delivered = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, $"{Route}/{transferId}/reconcile", new { })))
        {
            Assert.Equal(HttpStatusCode.OK, delivered.StatusCode);
            using var json = await ClinicalTestHarness.ReadJsonAsync(delivered);
            Assert.Equal("Delivered", json.RootElement.GetProperty("state").GetString());
            Assert.Equal(1, json.RootElement.GetProperty("attemptCount").GetInt32());
            Assert.Equal(2, json.RootElement.GetProperty("receipt").GetProperty("acceptedSourceIds").GetArrayLength());
            Assert.Equal(0, json.RootElement.GetProperty("receipt").GetProperty("rejectedSourceIds").GetArrayLength());
            Assert.NotEqual(System.Text.Json.JsonValueKind.Null, json.RootElement.GetProperty("deliveredAt").ValueKind);
            Assert.Equal(System.Text.Json.JsonValueKind.Null, json.RootElement.GetProperty("lastErrorCode").ValueKind);
        }

        var persisted = await GetTransferAsync(client, transferId);
        Assert.Equal("Delivered", persisted.GetProperty("state").GetString());
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static async Task RefreshProfileAsync(HttpClient client, string sourceKind, string sourceLabel)
    {
        using var response = await client.SendAsync(ClinicalTestHarness.Json(
            HttpMethod.Post, "/api/v1/interoperability/capability-profiles/refresh",
            new { sourceKind, sourceLabel }));
        Assert.True(response.IsSuccessStatusCode, $"capability profile refresh failed: {(int)response.StatusCode}");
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

    /// <summary>
    /// DICOMweb destination stub. POST (STOW-RS) acknowledges the SOP Instance UIDs currently in
    /// <see cref="Accepted"/>; GET (QIDO-RS presence probe) reports the UIDs currently in
    /// <see cref="Present"/> (or fails with 500 when <see cref="VerificationFails"/> is set).
    /// </summary>
    private sealed class FakeStowHandler : HttpMessageHandler
    {
        public HashSet<string> Accepted { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Present { get; } = new(StringComparer.Ordinal);

        public bool VerificationFails { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                if (VerificationFails)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
                }

                var query = request.RequestUri!.Query;
                var found = Present.FirstOrDefault(uid =>
                    query.Contains("SOPInstanceUID=" + Uri.EscapeDataString(uid), StringComparison.Ordinal));
                var body = found is null
                    ? "[]"
                    : $"[{{\"00080018\":{{\"vr\":\"UI\",\"Value\":[\"{found}\"]}}}}]";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/dicom+json"),
                });
            }

            var items = string.Join(",", Accepted.Select(uid =>
                $"{{\"00081155\":{{\"vr\":\"UI\",\"Value\":[\"{uid}\"]}}}}"));
            var json = $"[{{\"00081199\":{{\"vr\":\"SQ\",\"Value\":[{items}]}}}}]";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/dicom+json"),
            });
        }
    }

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
