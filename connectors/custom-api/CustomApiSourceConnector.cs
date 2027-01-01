namespace RadPlan.Connectors.CustomApi;

using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// Custom API source adapter implementing the unified <see cref="ISourceConnector"/> port
/// (ADR-012, F2.3 T2.3.2). Consumes a site-specific HTTPS JSON API and maps object manifests onto
/// the same header contract the DICOM connectors emit, so the staged import pipeline and canonical
/// graph are identical for all sources. Timeouts, cancellation, bounded retries, authentication
/// (bearer/basic/API-key), TLS enforcement (no silent insecure downgrade) and audit stubs are
/// enforced at this boundary; no database access; PHI is never logged.
/// </summary>
public sealed class CustomApiSourceConnector : ISourceConnector
{
    private static readonly HashSet<int> TransientStatusCodes =
    [
        408, // request timeout
        429, // too many requests
        500, 502, 503, 504,
    ];

    private static readonly JsonSerializerOptions ManifestJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly CustomApiConnectorOptions _options;
    private readonly HttpClient _httpClient;
    private readonly ILogger<CustomApiSourceConnector> _logger;
    private readonly ISourceConnectorAudit _audit;

    /// <summary>Base address origin used to scope payload fetch URLs (SSRF containment).</summary>
    private readonly Uri _baseUri;

    public CustomApiSourceConnector(
        CustomApiConnectorOptions options,
        HttpClient httpClient,
        ILogger<CustomApiSourceConnector>? logger = null,
        ISourceConnectorAudit? audit = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _logger = logger ?? NullLogger<CustomApiSourceConnector>.Instance;
        _audit = audit ?? NoopSourceConnectorAudit.Instance;

        if (string.IsNullOrWhiteSpace(options.BaseUrl) || !Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var parsedBase))
        {
            throw new ConnectorConfigurationException("Custom API BaseUrl must be an absolute URL.");
        }

        _baseUri = parsedBase;
        if (_baseUri.Scheme == Uri.UriSchemeHttp && !options.AllowInsecureHttp)
        {
            throw new ConnectorConfigurationException(
                "Custom API endpoints must use HTTPS; set CustomApiConnectorOptions.AllowInsecureHttp to explicitly opt into plaintext HTTP (isolated lab networks only).");
        }

        if (_baseUri.Scheme is not ("https" or "http"))
        {
            throw new ConnectorConfigurationException("Custom API BaseUrl must use the https (or explicitly allowed http) scheme.");
        }
    }

    public SourceKind Kind => SourceKind.CustomApi;

    public Task<SourceCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new SourceCapabilities(
            Kind: SourceKind.CustomApi,
            SupportedSopClasses: CustomApiConformance.SopClasses,
            SupportedTransferSyntaxes: CustomApiConformance.TransferSyntaxes,
            SupportsQuery: true,
            SupportsRetrieve: true,
            SupportsStore: false,
            SupportsPush: false,
            Protocols: CustomApiConformance.Protocols,
            SdkVersion: ConnectorSdkContracts.Version,
            Provenance: CustomApiConformance.Provenance));
    }

    public async Task<SourceStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var operationId = Guid.NewGuid().ToString("N");
        RecordAudit("Status", operationId, "Started");
        try
        {
            var request = new HttpRequestMessage(HttpMethod.Get, _options.BaseUrl + "/status");
            ApplyAuth(request);
            await SendAsync(request, cancellationToken).ConfigureAwait(false);
            RecordAudit("Status", operationId, "Succeeded");
            return new SourceStatus(SourceKind.CustomApi, "Ready", null, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException)
        {
            RecordAudit("Status", operationId, "Failed");
            throw;
        }
        catch (Exception ex)
        {
            RecordAudit("Status", operationId, "Failed");
            _logger.LogWarning(
                "Custom API status check failed against {BaseUrl}: {ExceptionType}",
                _options.BaseUrl, ex.GetType().Name);
            return new SourceStatus(SourceKind.CustomApi, "Error", $"status check failed: {ex.GetType().Name}", DateTimeOffset.UtcNow);
        }
    }

    public async IAsyncEnumerable<DicomObjectSummary> DiscoverAsync(
        SourceDiscoveryRequest? request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var operationId = Guid.NewGuid().ToString("N");
        RecordAudit("Discover", operationId, "Started");

        IReadOnlyList<DicomInstanceHeader> headers;
        try
        {
            headers = await ListObjectsAsync(request?.Query?.Keys, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            RecordAudit("Discover", operationId, "Failed");
            throw;
        }

        RecordAudit("Discover", operationId, "Succeeded", $"count={headers.Count}");
        foreach (var header in headers)
        {
            yield return ToSummary(header);
        }
    }

    public async IAsyncEnumerable<DicomObjectSummary> QueryAsync(
        SourceQuery query,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var operationId = Guid.NewGuid().ToString("N");
        RecordAudit("Query", operationId, "Started");

        IReadOnlyList<DicomInstanceHeader> headers;
        try
        {
            headers = await ListObjectsAsync(query.Keys, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            RecordAudit("Query", operationId, "Failed");
            throw;
        }

        RecordAudit("Query", operationId, "Succeeded", $"count={headers.Count}");
        foreach (var header in headers)
        {
            yield return ToSummary(header);
        }
    }

    public async Task<DicomFetchResult> FetchAsync(DicomFetchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.SopInstanceUid))
        {
            throw new ConnectorNotSupportedException(
                "Custom API retrieval requires the SOP Instance UID of the object manifest.");
        }

        var operationId = Guid.NewGuid().ToString("N");
        RecordAudit("Fetch", operationId, "Started");
        try
        {
            var result = await CustomApiRetryPolicy.ExecuteAsync(
                ct => FetchOneAsync(request.SopInstanceUid, ct),
                _options.MaxRetries, RetryDelay(), cancellationToken).ConfigureAwait(false);
            RecordAudit("Fetch", operationId, "Succeeded", $"sourceId={result.Summary.SourceId}");
            return result;
        }
        catch
        {
            RecordAudit("Fetch", operationId, "Failed");
            throw;
        }
    }

    public Task<DicomImportResult> ImportAsync(DicomImportRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        throw new ConnectorNotSupportedException(
            "The custom API adapter retrieves clinical objects; pushing to a site API is not a declared capability (SupportsPush=false).");
    }

    public Task CancelAsync(string operationId, CancellationToken cancellationToken = default)
    {
        // Custom API operations are single HTTP calls cancelled via the caller-supplied token;
        // there is no long-lived handle to cancel out of band.
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    private async Task<List<DicomInstanceHeader>> ListObjectsAsync(
        IReadOnlyDictionary<string, string>? keys,
        CancellationToken cancellationToken)
    {
        var query = keys is { Count: > 0 }
            ? "?" + string.Join("&", keys.Select(pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"))
            : string.Empty;

        var httpRequest = new HttpRequestMessage(HttpMethod.Get, _options.BaseUrl + "/objects" + query);
        ApplyAuth(httpRequest);
        httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        List<CustomApiObjectManifest> manifests;
        try
        {
            manifests = JsonSerializer.Deserialize<List<CustomApiObjectManifest>>(json, ManifestJsonOptions)
                        ?? throw new ConnectorFailureException("Custom API object list was empty or not a JSON array.");
        }
        catch (JsonException exception)
        {
            throw new ConnectorFailureException(
                "Custom API object list response is not a valid manifest array.", exception);
        }

        return manifests
            .Select(manifest => MapManifest(manifest, sourceLocation: null, bytes: [], verifyChecksum: false, cancellationToken: cancellationToken))
            .ToList();
    }

    private async Task<DicomFetchResult> FetchOneAsync(string sopInstanceUid, CancellationToken cancellationToken)
    {
        var httpRequest = new HttpRequestMessage(
            HttpMethod.Get,
            _options.BaseUrl + "/objects/" + Uri.EscapeDataString(sopInstanceUid));
        ApplyAuth(httpRequest);
        httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        CustomApiObjectManifest manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<CustomApiObjectManifest>(json, ManifestJsonOptions)
                       ?? throw new ConnectorFailureException(
                           $"Custom API manifest for object {sopInstanceUid} could not be parsed.");
        }
        catch (JsonException exception)
        {
            throw new ConnectorFailureException(
                $"Custom API manifest for object {sopInstanceUid} is not valid JSON.", exception);
        }

        // Wrong-object substitution guard: the manifest served for /objects/{uid} must describe
        // that same object. A mismatched manifest is refused, never mapped under the requested id.
        if (!string.IsNullOrWhiteSpace(manifest.SopInstanceUid)
            && !string.Equals(manifest.SopInstanceUid.Trim(), sopInstanceUid, StringComparison.Ordinal))
        {
            throw new ConnectorFailureException(
                $"Custom API manifest for object {sopInstanceUid} describes a different SOP Instance UID; refusing the substitution.");
        }

        var (bytes, location) = await ResolvePayloadAsync(manifest, cancellationToken).ConfigureAwait(false);
        var header = MapManifest(manifest, sourceLocation: location, bytes: bytes, cancellationToken: cancellationToken);
        return new DicomFetchResult(ToSummary(header), header, bytes);
    }

    private async Task<(byte[] Bytes, string Location)> ResolvePayloadAsync(
        CustomApiObjectManifest manifest,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(manifest.ContentBase64))
        {
            try
            {
                return (Convert.FromBase64String(manifest.ContentBase64), "inline");
            }
            catch (FormatException exception)
            {
                throw new ConnectorFailureException(
                    "Custom API manifest contentBase64 is not valid base64.", exception);
            }
        }

        if (string.IsNullOrWhiteSpace(manifest.ContentUrl))
        {
            throw new ConnectorFailureException(
                "Custom API manifest carries neither contentBase64 nor contentUrl; the payload cannot be resolved.");
        }

        if (!Uri.TryCreate(manifest.ContentUrl, UriKind.Absolute, out var payloadUri)
            || payloadUri.Scheme != _baseUri.Scheme
            || payloadUri.Host != _baseUri.Host
            || payloadUri.Port != _baseUri.Port)
        {
            // SSRF containment: payload URLs must share the configured base origin; a manifest
            // pointing elsewhere is a configuration fault, never a fetch target.
            throw new ConnectorFailureException(
                "Custom API manifest contentUrl does not share the configured base origin; refusing to fetch.");
        }

        var httpRequest = new HttpRequestMessage(HttpMethod.Get, payloadUri);
        ApplyAuth(httpRequest);
        using var response = await SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);

        // Defence in depth against redirect-based SSRF: even if the transport followed a redirect,
        // the payload is only accepted when the resolved response still came from the base origin.
        var finalUri = response.RequestMessage?.RequestUri;
        if (finalUri is not null
            && (finalUri.Scheme != _baseUri.Scheme || finalUri.Host != _baseUri.Host || finalUri.Port != _baseUri.Port))
        {
            throw new ConnectorFailureException(
                "Custom API payload fetch left the configured base origin after a redirect; refusing the payload.");
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        return (bytes, payloadUri.AbsoluteUri);
    }

    private DicomInstanceHeader MapManifest(
        CustomApiObjectManifest manifest,
        string? sourceLocation,
        byte[] bytes,
        bool verifyChecksum = true,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sourceId = manifest.SopInstanceUid ?? Guid.NewGuid().ToString("N");
        return CustomApiSchemaMapper.Map(sourceId, manifest, bytes, sourceLocation, verifyChecksum);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.RequestTimeoutSeconds)));

        HttpResponseMessage response;
        try
        {
            // ResponseContentRead: the configured timeout covers the WHOLE exchange including the
            // response body, so a remote that sends headers then stalls the body is still bounded.
            response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException exception) when (exception.InnerException is System.Security.Authentication.AuthenticationException)
        {
            // Certificate validation failures are terminal configuration/security faults, not
            // transient network blips: surface a typed authentication error and never retry.
            throw new ConnectorAuthenticationException(
                "Custom API TLS certificate validation failed; refusing the insecure connection.", exception);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ConnectorTimeoutException($"Custom API request timed out after {_options.RequestTimeoutSeconds}s.");
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var status = (int)response.StatusCode;
        if (TransientStatusCodes.Contains(status))
        {
            response.Dispose();
            throw new ConnectorTransientException($"Custom API server returned transient HTTP {status}.");
        }

        if (status is 401 or 403)
        {
            response.Dispose();
            throw new ConnectorAuthenticationException($"Custom API authentication failed with HTTP {status}.");
        }

        if (status == 404)
        {
            response.Dispose();
            throw new ConnectorNotFoundException("Custom API resource was not found (HTTP 404).");
        }

        response.Dispose();
        throw new ConnectorFailureException($"Custom API request failed with HTTP {status}.");
    }

    private void ApplyAuth(HttpRequestMessage request)
    {
        if (!string.IsNullOrWhiteSpace(_options.BearerToken))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.BearerToken);
        }
        else if (!string.IsNullOrWhiteSpace(_options.BasicUserName))
        {
            var credentials = Convert.ToBase64String(
                Encoding.UTF8.GetBytes($"{_options.BasicUserName}:{_options.BasicPassword}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        }

        if (!string.IsNullOrWhiteSpace(_options.ApiKeyHeaderName)
            && !string.IsNullOrWhiteSpace(_options.ApiKeyHeaderValue))
        {
            request.Headers.Add(_options.ApiKeyHeaderName, _options.ApiKeyHeaderValue);
        }
    }

    private static DicomObjectSummary ToSummary(DicomInstanceHeader header) => new(
        header.SourceId,
        header.Source,
        header.StudyInstanceUid,
        header.SeriesInstanceUid,
        header.SopInstanceUid,
        header.SopClassUid,
        header.Modality,
        header.TransferSyntaxUid,
        header.ByteLength,
        header.ChecksumSha256);

    private TimeSpan RetryDelay() => TimeSpan.FromMilliseconds(_options.RetryDelayMilliseconds);

    private void RecordAudit(string operation, string operationId, string outcome, string? detail = null)
        => _audit.RecordOperation(new SourceAuditEvent(
            DateTimeOffset.UtcNow, SourceKind.CustomApi, operation, operationId, outcome, _options.BaseUrl, detail));
}
