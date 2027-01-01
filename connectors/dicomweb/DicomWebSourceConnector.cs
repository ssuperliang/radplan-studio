using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FellowOakDicom;
using FellowOakDicom.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RadPlan.Connectors.DicomCommon;
using RadPlan.Modules.Interoperability.Contracts.Connectors;

namespace RadPlan.Connectors.DicomWeb;

/// <summary>
/// DICOMweb source adapter implementing the unified <see cref="ISourceConnector"/> port (ADR-012).
/// Speaks QIDO-RS (query), WADO-RS (retrieve) and STOW-RS (store) over HTTP(S) with bearer/basic
/// auth. Timeouts, cancellation, bounded retries and audit stubs are enforced at this boundary; no
/// database access. PHI is never logged.
/// </summary>
public sealed class DicomWebSourceConnector : ISourceConnector, ITransferVerificationConnector
{
    private static readonly HashSet<int> TransientStatusCodes =
    [
        StatusCodes.Status408RequestTimeout,
        StatusCodes.Status429TooManyRequests,
        500, 502, 503, 504,
    ];

    private readonly DicomWebConnectorOptions _options;
    private readonly HttpClient _httpClient;
    private readonly ILogger<DicomWebSourceConnector> _logger;
    private readonly ISourceConnectorAudit _audit;

    public DicomWebSourceConnector(
        DicomWebConnectorOptions options,
        HttpClient httpClient,
        ILogger<DicomWebSourceConnector>? logger = null,
        ISourceConnectorAudit? audit = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _logger = logger ?? NullLogger<DicomWebSourceConnector>.Instance;
        _audit = audit ?? NoopSourceConnectorAudit.Instance;
    }

    public SourceKind Kind => SourceKind.DicomWeb;

    public Task<SourceCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new SourceCapabilities(
            Kind: SourceKind.DicomWeb,
            SupportedSopClasses: DicomWebConformance.SopClasses,
            SupportedTransferSyntaxes: DicomWebConformance.TransferSyntaxes,
            SupportsQuery: true,
            SupportsRetrieve: true,
            SupportsStore: true,
            SupportsPush: true,
            Protocols: DicomWebConformance.Protocols,
            SdkVersion: ConnectorSdkContracts.Version,
            Provenance: DicomWebConformance.Provenance));
    }

    public async Task<SourceStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var operationId = Guid.NewGuid().ToString("N");
        RecordAudit("Status", operationId, "Started");
        try
        {
            var request = new HttpRequestMessage(HttpMethod.Get, _options.BaseUrl + "/studies?limit=1");
            ApplyAuth(request);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(DicomWebConformance.DicomJsonMediaType));

            await SendAsync(request, cancellationToken).ConfigureAwait(false);
            RecordAudit("Status", operationId, "Succeeded");
            return new SourceStatus(SourceKind.DicomWeb, "Ready", null, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("DICOMweb status check failed against {BaseUrl}: {ExceptionType}", _options.BaseUrl, ex.GetType().Name);
            return new SourceStatus(SourceKind.DicomWeb, "Error", $"status check failed: {ex.GetType().Name}", DateTimeOffset.UtcNow);
        }
    }

    public async IAsyncEnumerable<DicomObjectSummary> DiscoverAsync(
        SourceDiscoveryRequest? request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var operationId = Guid.NewGuid().ToString("N");
        RecordAudit("Discover", operationId, "Started");

        var query = request?.Query ?? new SourceQuery();
        var level = query.QueryLevel ?? "study";
        var summaries = await DicomWebRetryPolicy.ExecuteAsync(
            ct => QueryAsync(level, query.Keys, ct), _options.MaxRetries, RetryDelay(), cancellationToken).ConfigureAwait(false);

        RecordAudit("Discover", operationId, "Succeeded", $"count={summaries.Count}");
        foreach (var summary in summaries)
        {
            yield return summary;
        }
    }

    public async IAsyncEnumerable<DicomObjectSummary> QueryAsync(
        SourceQuery query,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var operationId = Guid.NewGuid().ToString("N");
        RecordAudit("Query", operationId, "Started");

        var summaries = await DicomWebRetryPolicy.ExecuteAsync(
            ct => QueryAsync(query.QueryLevel ?? "study", query.Keys, ct),
            _options.MaxRetries, RetryDelay(), cancellationToken).ConfigureAwait(false);

        RecordAudit("Query", operationId, "Succeeded", $"count={summaries.Count}");
        foreach (var summary in summaries)
        {
            yield return summary;
        }
    }

    public async Task<DicomFetchResult> FetchAsync(DicomFetchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.SeriesInstanceUid) || string.IsNullOrWhiteSpace(request.SopInstanceUid))
        {
            throw new ConnectorNotSupportedException(
                "DICOMweb WADO-RS single-instance retrieval requires a study, series and SOP instance UID.");
        }

        var operationId = Guid.NewGuid().ToString("N");
        RecordAudit("Fetch", operationId, "Started");
        try
        {
            var result = await DicomWebRetryPolicy.ExecuteAsync(
                ct => RetrieveAsync(request, ct), _options.MaxRetries, RetryDelay(), cancellationToken).ConfigureAwait(false);
            RecordAudit("Fetch", operationId, "Succeeded", $"sourceId={result.Summary.SourceId}");
            return result;
        }
        catch
        {
            RecordAudit("Fetch", operationId, "Failed");
            throw;
        }
    }

    public async Task<DicomImportResult> ImportAsync(DicomImportRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var operationId = Guid.NewGuid().ToString("N");
        RecordAudit("Import", operationId, "Started", $"count={request.Objects.Count}");
        try
        {
            var result = await DicomWebRetryPolicy.ExecuteAsync(
                ct => StoreAsync(request, ct), _options.MaxRetries, RetryDelay(), cancellationToken).ConfigureAwait(false);
            RecordAudit("Import", operationId, "Succeeded", $"accepted={result.AcceptedSourceIds.Count}");
            return result;
        }
        catch
        {
            RecordAudit("Import", operationId, "Failed");
            throw;
        }
    }

    /// <summary>
    /// Destination verification (SDK 1.1): QIDO-RS instance-level probes tell which of the pushed
    /// objects the destination currently holds. Used by outbound reconciliation to derive a fresh
    /// receipt from observed destination state, never from an operator claim. Missing objects are
    /// reported absent; anything the destination cannot be asked about throws a typed connector
    /// failure instead of being assumed present.
    /// </summary>
    public async Task<TransferVerificationResult> VerifyTransferAsync(
        TransferVerificationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var operationId = Guid.NewGuid().ToString("N");
        RecordAudit("Verify", operationId, "Started");
        try
        {
            var result = await DicomWebRetryPolicy.ExecuteAsync(
                ct => VerifyObjectsAsync(operationId, request, ct),
                _options.MaxRetries, RetryDelay(), cancellationToken).ConfigureAwait(false);
            RecordAudit("Verify", operationId, "Succeeded",
                $"present={result.PresentSourceIds.Count};absent={result.AbsentSourceIds.Count}");
            return result;
        }
        catch
        {
            RecordAudit("Verify", operationId, "Failed");
            throw;
        }
    }

    private async Task<TransferVerificationResult> VerifyObjectsAsync(
        string verificationId,
        TransferVerificationRequest request,
        CancellationToken cancellationToken)
    {
        var present = new List<string>();
        var absent = new List<string>();
        var diagnostics = new List<SourceDiagnostic>();

        foreach (var key in request.Objects ?? [])
        {
            if (key is null
                || string.IsNullOrWhiteSpace(key.SourceId)
                || string.IsNullOrWhiteSpace(key.StudyInstanceUid)
                || string.IsNullOrWhiteSpace(key.SeriesInstanceUid)
                || string.IsNullOrWhiteSpace(key.SopInstanceUid))
            {
                if (!string.IsNullOrWhiteSpace(key?.SourceId))
                {
                    absent.Add(key!.SourceId);
                }

                diagnostics.Add(new SourceDiagnostic(
                    "dicomweb.verification_key_incomplete",
                    $"Object {key?.SourceId ?? "<unknown>"} carries no complete study/series/SOP instance identity; treated as absent."));
                continue;
            }

            var uri = _options.BaseUrl
                + $"/studies/{Uri.EscapeDataString(key.StudyInstanceUid)}"
                + $"/series/{Uri.EscapeDataString(key.SeriesInstanceUid)}"
                + $"/instances?SOPInstanceUID={Uri.EscapeDataString(key.SopInstanceUid)}";
            var httpRequest = new HttpRequestMessage(HttpMethod.Get, uri);
            ApplyAuth(httpRequest);
            httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(DicomWebConformance.DicomJsonMediaType));

            string json;
            try
            {
                using var response = await SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
                json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (ConnectorNotFoundException)
            {
                // The destination has no such study/series: the instance is not stored there.
                absent.Add(key.SourceId);
                diagnostics.Add(new SourceDiagnostic(
                    "dicomweb.verification_absent",
                    $"Destination has no series for object {key.SourceId} (HTTP 404)."));
                continue;
            }

            List<DicomDataset> datasets;
            try
            {
                datasets = ParseMetadata(json);
            }
            catch (JsonException exception)
            {
                throw new ConnectorFailureException(
                    "DICOMweb QIDO-RS response during verification is not valid DICOM JSON.", exception);
            }

            var found = datasets.Any(dataset =>
                dataset.TryGetSingleValue<string>(DicomTag.SOPInstanceUID, out var uid)
                && string.Equals(uid, key.SopInstanceUid, StringComparison.Ordinal));
            if (found)
            {
                present.Add(key.SourceId);
            }
            else
            {
                absent.Add(key.SourceId);
                diagnostics.Add(new SourceDiagnostic(
                    "dicomweb.verification_absent",
                    $"Destination does not list SOP Instance {key.SopInstanceUid} for object {key.SourceId}."));
            }
        }

        return new TransferVerificationResult(verificationId, present, absent, diagnostics);
    }

    public Task CancelAsync(string operationId, CancellationToken cancellationToken = default)
    {
        // DICOMweb operations are cancelled via the caller-supplied token; there is no long-lived handle.
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    private async Task<List<DicomObjectSummary>> QueryAsync(string level, IReadOnlyDictionary<string, string> keys, CancellationToken cancellationToken)
    {
        var uri = BuildQidoUri(level, keys);
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        ApplyAuth(request);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(DicomWebConformance.DicomJsonMediaType));

        using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return ParseMetadata(json).Select(ToSummary).ToList();
    }

    private async Task<DicomFetchResult> RetrieveAsync(DicomFetchRequest request, CancellationToken cancellationToken)
    {
        var uri = _options.BaseUrl
            + $"/studies/{Uri.EscapeDataString(request.StudyInstanceUid)}"
            + $"/series/{Uri.EscapeDataString(request.SeriesInstanceUid!)}"
            + $"/instances/{Uri.EscapeDataString(request.SopInstanceUid!)}";

        var httpRequest = new HttpRequestMessage(HttpMethod.Get, uri);
        ApplyAuth(httpRequest);
        httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(DicomWebConformance.DicomMediaType));

        using var response = await SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);

        var checksum = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var sourceId = Guid.NewGuid().ToString("N");
        var parser = new DicomInstanceParser();
        var header = parser.Parse(sourceId, SourceKind.DicomWeb, _options.BaseUrl, bytes);
        var summary = new DicomObjectSummary(
            sourceId, SourceKind.DicomWeb, header.StudyInstanceUid, header.SeriesInstanceUid, header.SopInstanceUid,
            header.SopClassUid, header.Modality, header.TransferSyntaxUid, bytes.Length, checksum);

        return new DicomFetchResult(summary, header, bytes);
    }

    private async Task<DicomImportResult> StoreAsync(DicomImportRequest request, CancellationToken cancellationToken)
    {
        using var content = new MultipartContent(DicomWebConformance.StowRsSubtype);
        content.Headers.ContentType!.Parameters.Add(new NameValueHeaderValue("type", DicomWebConformance.DicomMediaType));

        foreach (var payload in request.Objects)
        {
            var part = new ByteArrayContent(payload.Bytes);
            part.Headers.ContentType = new MediaTypeHeaderValue(DicomWebConformance.DicomMediaType);
            content.Add(part);
        }

        var httpRequest = new HttpRequestMessage(HttpMethod.Post, _options.BaseUrl + "/studies")
        {
            Content = content,
        };
        ApplyAuth(httpRequest);
        httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(DicomWebConformance.DicomJsonMediaType));

        using var response = await SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        var storedSopUids = ParseStoredSopInstanceUids(json);
        var accepted = new List<string>();
        var rejected = new List<string>();
        var diagnostics = new List<SourceDiagnostic>();

        foreach (var payload in request.Objects)
        {
            var sopUid = TryReadSopInstanceUid(payload);
            if (sopUid is not null && storedSopUids.Contains(sopUid))
            {
                accepted.Add(payload.SourceId);
            }
            else
            {
                rejected.Add(payload.SourceId);
                diagnostics.Add(new SourceDiagnostic("dicomweb.stow_rejected",
                    $"Instance {sopUid ?? "<unknown>"} was not acknowledged by the STOW-RS response."));
            }
        }

        return new DicomImportResult(Guid.NewGuid().ToString("N"), accepted, rejected, diagnostics);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(_options.RequestTimeoutSeconds));

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ConnectorTimeoutException($"DICOMweb request timed out after {_options.RequestTimeoutSeconds}s.");
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var status = (int)response.StatusCode;
        if (TransientStatusCodes.Contains(status))
        {
            response.Dispose();
            throw new ConnectorTransientException($"DICOMweb server returned transient HTTP {(int)response.StatusCode}.");
        }

        if (status is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden)
        {
            response.Dispose();
            throw new ConnectorAuthenticationException($"DICOMweb authentication failed with HTTP {(int)response.StatusCode}.");
        }

        if (status == StatusCodes.Status404NotFound)
        {
            response.Dispose();
            throw new ConnectorNotFoundException($"DICOMweb resource was not found (HTTP 404).");
        }

        response.Dispose();
        throw new ConnectorFailureException($"DICOMweb request failed with HTTP {(int)response.StatusCode}.");
    }

    private string BuildQidoUri(string level, IReadOnlyDictionary<string, string> keys)
    {
        var path = level.ToLowerInvariant() switch
        {
            "series" => BuildSeriesPath(keys),
            "instance" => BuildInstancePath(keys),
            _ => "/studies",
        };

        var query = new List<string>();
        foreach (var (key, value) in keys)
        {
            if (string.Equals(key, "QueryLevel", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            query.Add($"{Uri.EscapeDataString(key)}={Uri.EscapeDataString(value)}");
        }

        var uri = _options.BaseUrl + path;
        return query.Count > 0 ? uri + "?" + string.Join("&", query) : uri;
    }

    private static string BuildSeriesPath(IReadOnlyDictionary<string, string> keys)
    {
        var study = GetKey(keys, "StudyInstanceUID")
            ?? throw new ConnectorNotSupportedException("QIDO-RS series-level query requires StudyInstanceUID.");
        return $"/studies/{Uri.EscapeDataString(study)}/series";
    }

    private static string BuildInstancePath(IReadOnlyDictionary<string, string> keys)
    {
        var study = GetKey(keys, "StudyInstanceUID")
            ?? throw new ConnectorNotSupportedException("QIDO-RS instance-level query requires StudyInstanceUID.");
        var series = GetKey(keys, "SeriesInstanceUID")
            ?? throw new ConnectorNotSupportedException("QIDO-RS instance-level query requires SeriesInstanceUID.");
        return $"/studies/{Uri.EscapeDataString(study)}/series/{Uri.EscapeDataString(series)}/instances";
    }

    private void ApplyAuth(HttpRequestMessage request)
    {
        if (!string.IsNullOrWhiteSpace(_options.BearerToken))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.BearerToken);
            return;
        }

        if (!string.IsNullOrWhiteSpace(_options.BasicUserName))
        {
            var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_options.BasicUserName}:{_options.BasicPassword}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        }
    }

    private static List<DicomDataset> ParseMetadata(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var datasets = new List<DicomDataset>();

        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in root.EnumerateArray())
            {
                datasets.Add(DicomJson.ConvertJsonToDicom(element.GetRawText(), autoValidate: false));
            }
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            datasets.Add(DicomJson.ConvertJsonToDicom(json, autoValidate: false));
        }

        return datasets;
    }

    private static HashSet<string> ParseStoredSopInstanceUids(string json)
    {
        var stored = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json))
        {
            return stored;
        }

        foreach (var dataset in ParseMetadata(json))
        {
            if (dataset.TryGetSequence(DicomTag.ReferencedSOPSequence, out var sequence))
            {
                foreach (var item in sequence.Items)
                {
                    if (item.TryGetSingleValue<string>(DicomTag.ReferencedSOPInstanceUID, out var uid) && !string.IsNullOrWhiteSpace(uid))
                    {
                        stored.Add(uid);
                    }
                }
            }
        }

        return stored;
    }

    private static string? TryReadSopInstanceUid(DicomImportPayload payload)
    {
        if (payload.Header?.SopInstanceUid is { Length: > 0 } headerUid)
        {
            return headerUid;
        }

        try
        {
            using var stream = new MemoryStream(payload.Bytes);
            var file = DicomFile.Open(stream);
            return file.Dataset.TryGetSingleValue<string>(DicomTag.SOPInstanceUID, out var uid) ? uid : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static DicomObjectSummary ToSummary(DicomDataset dataset)
    {
        string? Get(DicomTag tag) => dataset.TryGetSingleValue<string>(tag, out var value) ? value : null;

        return new DicomObjectSummary(
            Guid.NewGuid().ToString("N"),
            SourceKind.DicomWeb,
            Get(DicomTag.StudyInstanceUID),
            Get(DicomTag.SeriesInstanceUID),
            Get(DicomTag.SOPInstanceUID),
            Get(DicomTag.SOPClassUID),
            Get(DicomTag.Modality),
            null,
            0,
            string.Empty);
    }

    private static string? GetKey(IReadOnlyDictionary<string, string> keys, string name)
        => keys.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

    private TimeSpan RetryDelay() => TimeSpan.FromMilliseconds(_options.RetryDelayMilliseconds);

    private void RecordAudit(string operation, string operationId, string outcome, string? detail = null)
        => _audit.RecordOperation(new SourceAuditEvent(
            DateTimeOffset.UtcNow, SourceKind.DicomWeb, operation, operationId, outcome, null, detail));
}

internal static class StatusCodes
{
    public const int Status401Unauthorized = 401;
    public const int Status403Forbidden = 403;
    public const int Status404NotFound = 404;
    public const int Status408RequestTimeout = 408;
    public const int Status429TooManyRequests = 429;
}
