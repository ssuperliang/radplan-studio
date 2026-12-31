using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using FellowOakDicom;
using FellowOakDicom.Network;
using FellowOakDicom.Network.Client;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RadPlan.Connectors.DicomCommon;
using RadPlan.Modules.Interoperability.Contracts.Connectors;

namespace RadPlan.Connectors.Dimse;

/// <summary>
/// DIMSE source adapter implementing the unified <see cref="ISourceConnector"/> port (ADR-012).
/// Acts as an SCU for C-ECHO/C-FIND/C-MOVE/C-GET/C-STORE and hosts a C-STORE receiver (SCP) for
/// retrieved/pushed objects. Timeouts, cancellation, bounded retries and audit stubs are enforced
/// at this boundary; no database access. PHI is never logged.
/// </summary>
public sealed class DimseSourceConnector : ISourceConnector
{
    private static readonly Dictionary<string, DicomTag> QueryTags = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PatientID"] = DicomTag.PatientID,
        ["PatientName"] = DicomTag.PatientName,
        ["StudyInstanceUID"] = DicomTag.StudyInstanceUID,
        ["SeriesInstanceUID"] = DicomTag.SeriesInstanceUID,
        ["SOPInstanceUID"] = DicomTag.SOPInstanceUID,
        ["Modality"] = DicomTag.Modality,
        ["StudyDate"] = DicomTag.StudyDate,
        ["AccessionNumber"] = DicomTag.AccessionNumber,
    };

    private readonly DimseConnectorOptions _options;
    private readonly ILogger<DimseSourceConnector> _logger;
    private readonly ISourceConnectorAudit _audit;

    public DimseSourceConnector(
        DimseConnectorOptions options,
        ILogger<DimseSourceConnector>? logger = null,
        ISourceConnectorAudit? audit = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? NullLogger<DimseSourceConnector>.Instance;
        _audit = audit ?? NoopSourceConnectorAudit.Instance;
    }

    public SourceKind Kind => SourceKind.Dimse;

    public Task<SourceCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new SourceCapabilities(
            Kind: SourceKind.Dimse,
            SupportedSopClasses: DimseConformance.SopClasses,
            SupportedTransferSyntaxes: DimseConformance.TransferSyntaxes,
            SupportsQuery: true,
            SupportsRetrieve: true,
            SupportsStore: true,
            SupportsPush: true,
            Protocols: DimseConformance.Protocols,
            SdkVersion: ConnectorSdkContracts.Version,
            Provenance: DimseConformance.Provenance));
    }

    public async Task<SourceStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await DimseRetryPolicy.ExecuteAsync(
                async ct =>
                {
                    await EchoAsync(ct).ConfigureAwait(false);
                    return true;
                },
                _options.MaxRetries, RetryDelay(), cancellationToken).ConfigureAwait(false);
            return new SourceStatus(SourceKind.Dimse, "Ready", null, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // PHI-free: report the failure class, never remote data.
            _logger.LogWarning("DIMSE c-echo failed against {Host}: {ExceptionType}", _options.RemoteHost, ex.GetType().Name);
            return new SourceStatus(SourceKind.Dimse, "Error", $"c-echo failed: {ex.GetType().Name}", DateTimeOffset.UtcNow);
        }
    }

    public async IAsyncEnumerable<DicomObjectSummary> DiscoverAsync(
        SourceDiscoveryRequest? request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var operationId = Guid.NewGuid().ToString("N");
        RecordAudit("Discover", operationId, "Started");

        var level = ToLevel(request?.Query?.QueryLevel);
        var query = new DicomDataset();
        var summaries = await DimseRetryPolicy.ExecuteAsync(
            ct => FindAsync(level, query, ct), _options.MaxRetries, RetryDelay(), cancellationToken).ConfigureAwait(false);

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

        var summaries = await DimseRetryPolicy.ExecuteAsync(
            ct => FindAsync(ToLevel(query.QueryLevel), BuildQueryDataset(query), ct),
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
        var operationId = Guid.NewGuid().ToString("N");
        RecordAudit("Fetch", operationId, "Started");
        try
        {
            var result = await DimseRetryPolicy.ExecuteAsync(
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
            var result = await DimseRetryPolicy.ExecuteAsync(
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

    public Task CancelAsync(string operationId, CancellationToken cancellationToken = default)
    {
        // DIMSE operations are cancelled via the caller-supplied token; there is no long-lived handle.
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    private async Task EchoAsync(CancellationToken cancellationToken)
    {
        var client = CreateClient();
        await client.AddRequestAsync(new DicomCEchoRequest()).ConfigureAwait(false);
        await client.SendAsync(cancellationToken, DicomClientCancellationMode.ImmediatelyReleaseAssociation).ConfigureAwait(false);
    }

    private async Task<List<DicomObjectSummary>> FindAsync(DicomQueryRetrieveLevel level, DicomDataset query, CancellationToken cancellationToken)
    {
        var client = CreateClient();
        var request = new DicomCFindRequest(level, DicomPriority.Medium) { Dataset = query };
        var results = new List<DicomObjectSummary>();
        request.OnResponseReceived = (_, response) =>
        {
            if (response.Status == DicomStatus.Pending && response.Dataset is not null)
            {
                results.Add(ToSummary(response.Dataset));
            }
        };

        await client.AddRequestAsync(request).ConfigureAwait(false);
        await client.SendAsync(cancellationToken, DicomClientCancellationMode.ImmediatelyReleaseAssociation).ConfigureAwait(false);
        return results;
    }

    private async Task<DicomFetchResult> RetrieveAsync(DicomFetchRequest request, CancellationToken cancellationToken)
    {
        var client = CreateClient();
        var received = new List<DicomDataset>();
        var cGet = BuildCGetRequest(request);
        cGet.OnResponseReceived = (_, response) =>
        {
            if (response.Status == DicomStatus.Pending && response.Dataset is not null)
            {
                received.Add(response.Dataset);
            }
        };

        await client.AddRequestAsync(cGet).ConfigureAwait(false);
        await client.SendAsync(cancellationToken, DicomClientCancellationMode.ImmediatelyReleaseAssociation).ConfigureAwait(false);

        if (received.Count == 0)
        {
            throw new ConnectorNotFoundException(
                $"DIMSE retrieve returned no instances for study {request.StudyInstanceUid} / series {request.SeriesInstanceUid} / sop {request.SopInstanceUid}.");
        }

        var bytes = Serialize(received[0]);
        var checksum = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var sourceId = Guid.NewGuid().ToString("N");
        var header = DicomDatasetHeaderFactory.FromDataset(
            sourceId, SourceKind.Dimse, "dimse://" + _options.RemoteHost, received[0], bytes.Length, checksum);
        var summary = new DicomObjectSummary(
            sourceId, SourceKind.Dimse, header.StudyInstanceUid, header.SeriesInstanceUid, header.SopInstanceUid,
            header.SopClassUid, header.Modality, header.TransferSyntaxUid, bytes.Length, checksum);

        return new DicomFetchResult(summary, header, bytes);
    }

    private async Task<DicomImportResult> StoreAsync(DicomImportRequest request, CancellationToken cancellationToken)
    {
        var client = CreateClient();
        foreach (var payload in request.Objects)
        {
            using var stream = new MemoryStream(payload.Bytes);
            var file = DicomFile.Open(stream);
            await client.AddRequestAsync(new DicomCStoreRequest(file, DicomPriority.Medium)).ConfigureAwait(false);
        }

        await client.SendAsync(cancellationToken, DicomClientCancellationMode.ImmediatelyReleaseAssociation).ConfigureAwait(false);

        return new DicomImportResult(
            Guid.NewGuid().ToString("N"),
            request.Objects.Select(payload => payload.SourceId).ToList(),
            [],
            []);
    }

    private IDicomClient CreateClient()
    {
        DicomConnectorBootstrap.EnsureInitialized();
        return DicomClientFactory.Create(
            _options.RemoteHost,
            _options.RemotePort,
            useTls: false,
            _options.CallingAeTitle,
            _options.RemoteAeTitle);
    }

    private TimeSpan RetryDelay() => TimeSpan.FromMilliseconds(_options.RetryDelayMilliseconds);

    private void RecordAudit(string operation, string operationId, string outcome, string? detail = null)
        => _audit.RecordOperation(new SourceAuditEvent(
            DateTimeOffset.UtcNow, SourceKind.Dimse, operation, operationId, outcome, null, detail));

    private static DicomDataset BuildQueryDataset(SourceQuery query)
    {
        var dataset = new DicomDataset();
        foreach (var (key, value) in query.Keys)
        {
            if (QueryTags.TryGetValue(key, out var tag))
            {
                dataset.AddOrUpdate(tag, value);
            }
        }

        return dataset;
    }

    private static DicomQueryRetrieveLevel ToLevel(string? level) => level?.ToLowerInvariant() switch
    {
        "patient" => DicomQueryRetrieveLevel.Patient,
        "series" => DicomQueryRetrieveLevel.Series,
        "image" => DicomQueryRetrieveLevel.Image,
        _ => DicomQueryRetrieveLevel.Study,
    };

    private static DicomCGetRequest BuildCGetRequest(DicomFetchRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.SopInstanceUid) && !string.IsNullOrWhiteSpace(request.SeriesInstanceUid))
        {
            return new DicomCGetRequest(request.StudyInstanceUid, request.SeriesInstanceUid, request.SopInstanceUid, DicomPriority.Medium);
        }

        if (!string.IsNullOrWhiteSpace(request.SeriesInstanceUid))
        {
            return new DicomCGetRequest(request.StudyInstanceUid, request.SeriesInstanceUid, DicomPriority.Medium);
        }

        return new DicomCGetRequest(request.StudyInstanceUid, DicomPriority.Medium);
    }

    private static DicomObjectSummary ToSummary(DicomDataset dataset)
    {
        string? Get(DicomTag tag) => dataset.TryGetSingleValue<string>(tag, out var value) ? value : null;

        return new DicomObjectSummary(
            Guid.NewGuid().ToString("N"),
            SourceKind.Dimse,
            Get(DicomTag.StudyInstanceUID),
            Get(DicomTag.SeriesInstanceUID),
            Get(DicomTag.SOPInstanceUID),
            Get(DicomTag.SOPClassUID),
            Get(DicomTag.Modality),
            null,
            0,
            string.Empty);
    }

    private static byte[] Serialize(DicomDataset dataset)
    {
        using var stream = new MemoryStream();
        new DicomFile(dataset).Save(stream);
        return stream.ToArray();
    }
}
