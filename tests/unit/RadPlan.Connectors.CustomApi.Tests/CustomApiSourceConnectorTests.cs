namespace RadPlan.Connectors.CustomApi.Tests;

using System.Net;
using System.Text;
using System.Text.Json;
using RadPlan.Modules.Interoperability.Contracts.Connectors;
using Xunit;

/// <summary>
/// T2.3.2 connector transport tests against the in-process fake server: discovery/query/fetch
/// flows, authentication headers, typed failure mapping, bounded retries, timeouts, TLS
/// enforcement (no silent insecure downgrade) and SSRF containment for payload URLs.
/// </summary>
public sealed class CustomApiSourceConnectorTests : IDisposable
{
    private readonly FakeCustomApiServer _handler = new(new Dictionary<string, CustomApiObjectManifest>
    {
        ["1.2.826.0.1.3680043.8.498.3"] = FakeCustomApiServer.Manifest(
            "1.2.826.0.1.3680043.8.498.3",
            "1.2.826.0.1.3680043.8.498.2",
            "1.2.826.0.1.3680043.8.498.1",
            "1.2.826.0.1.3680043.8.498.4",
            FakeCustomApiServer.Payload(0x10)),
    });

    private readonly HttpClient _client;

    public CustomApiSourceConnectorTests()
    {
        _client = new HttpClient(_handler);
    }

    public void Dispose() => _client.Dispose();

    private static CustomApiConnectorOptions Options(Action<CustomApiConnectorOptions>? configure = null)
    {
        var options = new CustomApiConnectorOptions
        {
            BaseUrl = FakeCustomApiServer.BaseUrl,
            RequestTimeoutSeconds = 10,
            MaxRetries = 1,
            RetryDelayMilliseconds = 1,
        };
        configure?.Invoke(options);
        return options;
    }

    [Fact]
    public async Task Status_reports_ready_when_the_endpoint_answers()
    {
        var connector = new CustomApiSourceConnector(Options(), _client);
        var status = await connector.GetStatusAsync();
        Assert.Equal("Ready", status.State);
        Assert.Contains("/status", _handler.Requests[0].RequestUri!.AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Capabilities_declare_sdk_provenance_and_retrieve_only()
    {
        var connector = new CustomApiSourceConnector(Options(), _client);
        var capabilities = await connector.GetCapabilitiesAsync();

        Assert.Equal(SourceKind.CustomApi, capabilities.Kind);
        Assert.Equal(ConnectorSdkContracts.Version, capabilities.SdkVersion);
        Assert.Equal(CustomApiTestConformance.Provenance, capabilities.Provenance);
        Assert.True(capabilities.SupportsQuery);
        Assert.True(capabilities.SupportsRetrieve);
        Assert.False(capabilities.SupportsStore);
        Assert.False(capabilities.SupportsPush);
        Assert.Empty(ConnectorSdkConformance.ValidateProvenance(capabilities.Provenance, SourceKind.CustomApi));
        Assert.Empty(ConnectorSdkConformance.ValidateCapabilities(capabilities));
    }

    [Fact]
    public async Task Discover_and_query_map_manifests_to_phi_free_summaries()
    {
        var connector = new CustomApiSourceConnector(Options(), _client);

        var discovered = new List<DicomObjectSummary>();
        await foreach (var item in connector.DiscoverAsync(new SourceDiscoveryRequest()))
        {
            discovered.Add(item);
        }

        var queried = new List<DicomObjectSummary>();
        await foreach (var item in connector.QueryAsync(new SourceQuery(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["PatientID"] = "EXT-PID-0001",
                ["Modality"] = "CT",
            })))
        {
            queried.Add(item);
        }

        Assert.Single(discovered);
        Assert.Single(queried);
        var summary = discovered[0];
        Assert.Equal("1.2.826.0.1.3680043.8.498.3", summary.SopInstanceUid);
        Assert.Equal("CT", summary.Modality);
        Assert.False(summary.ToString()?.Contains("EXT-PID-0001", StringComparison.Ordinal), "summary must be PHI-free");

        Assert.Contains("/objects", _handler.Requests[0].RequestUri!.AbsolutePath, StringComparison.Ordinal);
        Assert.Contains("PatientID=", _handler.Requests[1].RequestUri!.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fetch_resolves_inline_payload_and_verifies_checksum()
    {
        var connector = new CustomApiSourceConnector(Options(), _client);
        var result = await connector.FetchAsync(new DicomFetchRequest(
            "1.2.826.0.1.3680043.8.498.1",
            "1.2.826.0.1.3680043.8.498.2",
            "1.2.826.0.1.3680043.8.498.3"));

        Assert.Equal(FakeCustomApiServer.Payload(0x10), result.Bytes);
        Assert.Equal("1.2.826.0.1.3680043.8.498.3", result.Header.SopInstanceUid);
        Assert.Empty(result.Header.Diagnostics);
        Assert.Equal(FakeCustomApiServer.ChecksumOf(result.Bytes), result.Summary.ChecksumSha256);
    }

    [Fact]
    public async Task Fetch_resolves_same_origin_content_url()
    {
        var payload = FakeCustomApiServer.Payload(0x11);
        var manifest = FakeCustomApiServer.Manifest(
            "1.2.826.0.1.3680043.8.498.5",
            "1.2.826.0.1.3680043.8.498.2",
            "1.2.826.0.1.3680043.8.498.1",
            "1.2.826.0.1.3680043.8.498.4",
            payload)
            with
        {
            ContentBase64 = null,
            ContentUrl = FakeCustomApiServer.BaseUrl + "/blobs/1.2.826.0.1.3680043.8.498.5",
        };
        _handler.OverrideResponse(
            "/objects/1.2.826.0.1.3680043.8.498.5",
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(FakeCustomApiServer.Serialize(manifest), Encoding.UTF8, "application/json"),
            });
        _handler.SetBlob("/blobs/1.2.826.0.1.3680043.8.498.5", payload);

        var connector = new CustomApiSourceConnector(Options(), _client);
        var result = await connector.FetchAsync(new DicomFetchRequest(
            "1.2.826.0.1.3680043.8.498.1", "1.2.826.0.1.3680043.8.498.2", "1.2.826.0.1.3680043.8.498.5"));

        Assert.Equal(payload, result.Bytes);
        Assert.Equal(FakeCustomApiServer.BaseUrl + "/blobs/1.2.826.0.1.3680043.8.498.5", result.Header.SourceLocation);
        Assert.Contains("/blobs/", _handler.Requests[^1].RequestUri!.AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cross_origin_content_url_is_refused()
    {
        var payload = FakeCustomApiServer.Payload(0x12);
        var manifest = FakeCustomApiServer.Manifest(
            "1.2.826.0.1.3680043.8.498.6",
            "1.2.826.0.1.3680043.8.498.2",
            "1.2.826.0.1.3680043.8.498.1",
            "1.2.826.0.1.3680043.8.498.4",
            payload)
            with { ContentBase64 = null, ContentUrl = "https://evil.example.org/blobs/secret" };
        _handler.OverrideResponse(
            "/objects/1.2.826.0.1.3680043.8.498.6",
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(FakeCustomApiServer.Serialize(manifest), Encoding.UTF8, "application/json"),
            });

        var connector = new CustomApiSourceConnector(Options(), _client);
        await Assert.ThrowsAsync<ConnectorFailureException>(() => connector.FetchAsync(new DicomFetchRequest(
            "1.2.826.0.1.3680043.8.498.1", "1.2.826.0.1.3680043.8.498.2", "1.2.826.0.1.3680043.8.498.6")));
    }

    [Theory]
    [InlineData("bearer")]
    [InlineData("basic")]
    [InlineData("api-key")]
    public async Task Authentication_modes_are_applied_to_every_request(string mode)
    {
        var options = Options(o =>
        {
            switch (mode)
            {
                case "bearer":
                    o.BearerToken = "token-1";
                    break;
                case "basic":
                    o.BasicUserName = "user";
                    o.BasicPassword = "pass";
                    break;
                default:
                    o.ApiKeyHeaderName = "X-Api-Key";
                    o.ApiKeyHeaderValue = "key-1";
                    break;
            }
        });
        var connector = new CustomApiSourceConnector(options, _client);
        await connector.GetStatusAsync();

        var request = _handler.Requests.Single();
        if (mode == "bearer")
        {
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("token-1", request.Headers.Authorization?.Parameter);
        }
        else if (mode == "basic")
        {
            Assert.Equal("Basic", request.Headers.Authorization?.Scheme);
            Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes("user:pass")), request.Headers.Authorization?.Parameter);
        }
        else
        {
            Assert.Null(request.Headers.Authorization);
            Assert.Equal("key-1", request.Headers.GetValues("X-Api-Key").Single());
        }
    }

    [Fact]
    public async Task Unauthorized_and_missing_resources_map_to_typed_failures()
    {
        // GetStatus degrades typed transport failures into an Error state snapshot (by design,
        // mirroring the DICOMweb connector); the 401 mapping is observed on a data path.
        _handler.OverrideResponse("/status", new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var statusConnector = new CustomApiSourceConnector(Options(o => o.MaxRetries = 0), _client);
        var status = await statusConnector.GetStatusAsync();
        Assert.Equal("Error", status.State);

        _handler.OverrideResponse("/objects", new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var discoverConnector = new CustomApiSourceConnector(Options(o => o.MaxRetries = 0), _client);
        await Assert.ThrowsAsync<ConnectorAuthenticationException>(() => ConsumeAsync(discoverConnector));

        var fetchConnector = new CustomApiSourceConnector(Options(), _client);
        await Assert.ThrowsAsync<ConnectorNotFoundException>(() => fetchConnector.FetchAsync(new DicomFetchRequest(
            "1.2.826.0.1.3680043.8.498.1", "1.2.826.0.1.3680043.8.498.2", "1.2.999.9")));
    }

    [Fact]
    public async Task Transient_failures_are_retried_then_surface_typed()
    {
        _handler.EnqueueResponse(
            new HttpResponseMessage(HttpStatusCode.TooManyRequests),
            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var connector = new CustomApiSourceConnector(Options(), _client);

        await Assert.ThrowsAsync<ConnectorTransientException>(() => connector.FetchAsync(new DicomFetchRequest(
            "1.2.826.0.1.3680043.8.498.1", "1.2.826.0.1.3680043.8.498.2", "1.2.826.0.1.3680043.8.498.3")));
        Assert.Equal(2, _handler.Requests.Count); // one initial + one retry, then typed failure
    }

    [Fact]
    public async Task Timeout_surfaces_as_typed_timeout_failure()
    {
        var connector = new CustomApiSourceConnector(
            Options(o =>
            {
                o.RequestTimeoutSeconds = 1;
                o.MaxRetries = 0;
            }),
            _client);
        var gate = _handler.GateNextResponse();
        await Assert.ThrowsAsync<ConnectorTimeoutException>(() => connector.FetchAsync(new DicomFetchRequest(
            "1.2.826.0.1.3680043.8.498.1", "1.2.826.0.1.3680043.8.498.2", "1.2.826.0.1.3680043.8.498.3")));
        gate.TrySetResult();
    }

    [Fact]
    public void Plaintext_endpoints_are_rejected_unless_explicitly_allowed()
    {
        Assert.Throws<ConnectorConfigurationException>(() => new CustomApiSourceConnector(
            Options(o => o.BaseUrl = "http://rhis.test.example/api/v1"), _client));
        Assert.Throws<ConnectorConfigurationException>(() => new CustomApiSourceConnector(
            Options(o => o.BaseUrl = "not-a-url"), _client));
        Assert.Throws<ConnectorConfigurationException>(() => new CustomApiSourceConnector(
            Options(o => o.BaseUrl = "ftp://rhis.test.example"), _client));

        // Explicit opt-in allows http (deployment escape hatch, isolated lab networks only).
        var lax = new CustomApiSourceConnector(
            Options(o =>
            {
                o.BaseUrl = "http://rhis.test.example/api/v1";
                o.AllowInsecureHttp = true;
            }), _client);
        Assert.Equal(SourceKind.CustomApi, lax.Kind);
    }

    [Fact]
    public async Task Push_is_not_a_declared_capability()
    {
        var connector = new CustomApiSourceConnector(Options(), _client);
        await Assert.ThrowsAsync<ConnectorNotSupportedException>(() => connector.ImportAsync(
            new DicomImportRequest([new DicomImportPayload("src-1", [1, 2, 3])])));
    }

    [Fact]
    public async Task Malformed_manifest_json_surfaces_typed()
    {
        _handler.OverrideResponse("/objects", new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("not-json", Encoding.UTF8, "application/json"),
        });
        var connector = new CustomApiSourceConnector(Options(o => o.MaxRetries = 0), _client);
        // Containment: a malformed remote body becomes a typed connector failure (never a raw
        // JsonException escaping the boundary) and is not retried as if it were transient.
        var failure = await Assert.ThrowsAsync<ConnectorFailureException>(() => ConsumeAsync(connector));
        Assert.IsType<JsonException>(failure.InnerException);
    }

    [Fact]
    public async Task A_manifest_for_a_different_sop_uid_is_refused()
    {
        // The server answers /objects/{uid} with a manifest describing ANOTHER object: mapping it
        // would silently substitute a wrong object under the requested identity.
        var wrong = FakeCustomApiServer.Manifest(
            "1.2.826.0.1.3680043.8.498.99",
            "1.2.826.0.1.3680043.8.498.2",
            "1.2.826.0.1.3680043.8.498.1",
            "1.2.826.0.1.3680043.8.498.4",
            FakeCustomApiServer.Payload(0x13));
        _handler.OverrideResponse(
            "/objects/1.2.826.0.1.3680043.8.498.3",
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(FakeCustomApiServer.Serialize(wrong), Encoding.UTF8, "application/json"),
            });

        var connector = new CustomApiSourceConnector(Options(o => o.MaxRetries = 0), _client);
        var failure = await Assert.ThrowsAsync<ConnectorFailureException>(() => connector.FetchAsync(new DicomFetchRequest(
            "1.2.826.0.1.3680043.8.498.1", "1.2.826.0.1.3680043.8.498.2", "1.2.826.0.1.3680043.8.498.3")));
        Assert.Contains("different SOP Instance UID", failure.Message, StringComparison.Ordinal);
    }

    private static async Task ConsumeAsync(CustomApiSourceConnector connector)
    {
        await foreach (var _ in connector.DiscoverAsync(new SourceDiscoveryRequest()))
        {
        }
    }
}
