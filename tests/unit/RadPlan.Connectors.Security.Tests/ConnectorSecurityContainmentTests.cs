namespace RadPlan.Connectors.Security.Tests;

using System.Net;
using System.Text;
using System.Text.Json;
using RadPlan.Connectors.CustomApi;
using RadPlan.Modules.Interoperability.Contracts.Connectors;
using Xunit;

/// <summary>
/// Failure-containment tests for the connector boundary (TPS-FR-145/146 negative paths): hostile
/// and degraded remote behaviour surfaces as TYPED, bounded, PHI-free failures — never a crash,
/// never unbounded retries, and every boundary operation leaves an auditable trace.
/// </summary>
public sealed class ConnectorSecurityContainmentTests
{
    private static readonly DicomFetchRequest AnyObject = new(
        "1.2.826.0.1.3680043.8.498.1", "1.2.826.0.1.3680043.8.498.2", "1.2.826.0.1.3680043.8.498.3");

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task Rate_limiting_backs_off_bounded_and_never_crashes(int maxRetries)
    {
        using var server = new FakeRemoteServer();
        // A sustained 429 storm: every request the connector may make is rate-limited.
        server.EnqueuePersistent(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        var audit = new CapturingAudit();
        var connector = new CustomApiSourceConnector(
            Options(maxRetries), new HttpClient(server), audit: audit);

        await Assert.ThrowsAsync<ConnectorTransientException>(
            () => connector.FetchAsync(AnyObject));

        // Bounded: initial attempt + maxRetries retries — the storm never loops forever.
        Assert.Equal(maxRetries + 1, server.RequestCount);

        // Containment leaves an audit trail with a typed failure outcome and PHI-free detail.
        var failed = Assert.Single(audit.Events, e => e.Outcome == "Failed");
        Assert.Equal("Fetch", failed.Operation);
        Assert.Equal("https://rhis.test.example/api/v1", failed.TargetId);
    }

    [Fact]
    public async Task A_hung_remote_surfaces_a_typed_timeout_within_the_configured_budget()
    {
        using var server = new FakeRemoteServer();
        var gate = server.GateNextResponse();
        var audit = new CapturingAudit();
        var connector = new CustomApiSourceConnector(
            Options(maxRetries: 0, timeoutSeconds: 1), new HttpClient(server), audit: audit);

        var timeout = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<ConnectorTimeoutException>(() => connector.FetchAsync(AnyObject));
        timeout.Stop();

        Assert.True(timeout.Elapsed < TimeSpan.FromSeconds(10), "timeout must be bounded, not hang");
        Assert.Contains(audit.Events, e => e.Operation == "Fetch" && e.Outcome == "Failed");
        gate.TrySetResult();
    }

    [Fact]
    public async Task Malformed_remote_payloads_are_typed_and_contained()
    {
        using var server = new FakeRemoteServer();
        server.OverrideResponse("/objects", new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<not-json>", Encoding.UTF8, "application/json"),
        });
        var audit = new CapturingAudit();
        var connector = new CustomApiSourceConnector(
            Options(maxRetries: 0), new HttpClient(server), audit: audit);

        // Containment: the malformed body is a typed connector failure (wrapping the parse error),
        // never a raw JsonException escaping the boundary as data.
        var failure = await Assert.ThrowsAsync<ConnectorFailureException>(() => ConsumeAsync(connector));
        Assert.IsType<JsonException>(failure.InnerException);

        // The malformed response never reaches the pipeline as data; the attempt is audited.
        Assert.Contains(audit.Events, e => e.Operation == "Discover" && e.Outcome == "Failed");
    }

    [Fact]
    public void Malformed_uids_become_typed_diagnostics_and_are_never_fabricated()
    {
        var manifest = new CustomApiObjectManifest
        {
            PatientIdentifier = "EXT-PID-0001",
            PatientIdentifierIssuer = "EXT-ISSUER",
            StudyInstanceUid = "not-a-uid",
            SeriesInstanceUid = "1.2.3",
            SopInstanceUid = "1.2..3", // double dot: invalid DICOM UID syntax
            SopClassUid = "1.2.840.10008.5.1.4.1.1.2",
            Modality = "CT",
            TransferSyntaxUid = "1.2.840.10008.1.2.1",
            FrameOfReferenceUid = "1.2.826.0.1.3680043.8.498.9",
        };

        var header = CustomApiSchemaMapper.Map("src-1", manifest, [1, 2, 3], verifyChecksum: false);

        // Typed diagnostics, not silent repair: invalid UIDs surface as named codes and the
        // header carries no fabricated value for them.
        Assert.Contains(header.Diagnostics, d => d.Code == "customapi.uid_invalid");
        Assert.Null(header.StudyInstanceUid);
        Assert.Null(header.SopInstanceUid);
        Assert.Equal("1.2.3", header.SeriesInstanceUid); // the valid one is kept as-is
    }

    [Fact]
    public async Task A_checksum_mismatch_fails_closed_and_is_audited()
    {
        using var server = new FakeRemoteServer();
        var payload = FakeRemoteServer.Payload(0x2A);
        var manifest = FakeRemoteServer.Manifest(
            "1.2.826.0.1.3680043.8.498.3", "1.2.826.0.1.3680043.8.498.2", "1.2.826.0.1.3680043.8.498.1",
            "1.2.826.0.1.3680043.8.498.9", payload,
            checksumOverride: Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(FakeRemoteServer.Payload(0x00))));
        server.SetObject("1.2.826.0.1.3680043.8.498.3", manifest);
        var audit = new CapturingAudit();
        var connector = new CustomApiSourceConnector(
            Options(maxRetries: 0), new HttpClient(server), audit: audit);

        // Fail-closed: tampered bytes are refused, never returned as data.
        await Assert.ThrowsAsync<ConnectorIntegrityException>(() => connector.FetchAsync(AnyObject));
        Assert.Contains(audit.Events, e => e.Operation == "Fetch" && e.Outcome == "Failed");
    }

    [Fact]
    public async Task Audit_records_never_carry_phi_even_for_successful_retrievals()
    {
        using var server = new FakeRemoteServer();
        var payload = FakeRemoteServer.Payload(0x1F);
        var manifest = FakeRemoteServer.Manifest(
            "1.2.826.0.1.3680043.8.498.3", "1.2.826.0.1.3680043.8.498.2", "1.2.826.0.1.3680043.8.498.1",
            "1.2.826.0.1.3680043.8.498.9", payload);
        server.SetObject("1.2.826.0.1.3680043.8.498.3", manifest);
        var audit = new CapturingAudit();
        var connector = new CustomApiSourceConnector(
            Options(maxRetries: 0), new HttpClient(server), audit: audit);

        var result = await connector.FetchAsync(AnyObject);
        Assert.Equal(payload, result.Bytes);

        // The audit trail names the boundary operation and opaque ids only — the manifest's PHI
        // (patient name, identifier, issuer, birth date) never appears.
        Assert.Contains(audit.Events, e => e.Operation == "Fetch" && e.Outcome == "Succeeded");
        var phiTokens = new[] { "Test^External", "EXT-PID-0001", "EXT-ISSUER", "19700101" };
        foreach (var e in audit.Events)
        {
            Assert.All(phiTokens, token =>
            {
                Assert.DoesNotContain(token, e.Detail, StringComparison.Ordinal);
                Assert.DoesNotContain(token, e.TargetId, StringComparison.Ordinal);
            });
        }
    }

    private static CustomApiConnectorOptions Options(int maxRetries, int timeoutSeconds = 5) => new()
    {
        BaseUrl = "https://rhis.test.example/api/v1",
        MaxRetries = maxRetries,
        RetryDelayMilliseconds = 1,
        RequestTimeoutSeconds = timeoutSeconds,
    };

    private static async Task ConsumeAsync(ISourceConnector connector)
    {
        await foreach (var _ in connector.DiscoverAsync(new SourceDiscoveryRequest()))
        {
        }
    }

    /// <summary>Captures connector audit events for containment assertions.</summary>
    private sealed class CapturingAudit : ISourceConnectorAudit
    {
        public List<SourceAuditEvent> Events { get; } = [];

        public void RecordOperation(SourceAuditEvent auditEvent) => Events.Add(auditEvent);
    }
}
