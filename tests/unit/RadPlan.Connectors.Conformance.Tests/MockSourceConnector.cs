namespace RadPlan.Connectors.Conformance.Tests;

using RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// In-memory mock provider for the connector SDK conformance kit (T2.3.1). Implements the full
/// seven-method port against payload/summary fixtures supplied by the test. Acceptance criterion
/// for T2.3.1: the mock passes the conformance suite without network, filesystem or database
/// access. Bytes are only ever held in memory; nothing is logged.
/// </summary>
public sealed class MockSourceConnector : ISourceConnector
{
    private readonly Dictionary<string, DicomObjectSummary> _summaries;
    private readonly Dictionary<string, (DicomInstanceHeader Header, byte[] Bytes)> _objects;
    private readonly SourceCapabilities _capabilities;
    private readonly List<string> _cancelledOperations = [];
    private readonly List<DicomImportRequest> _imports = [];

    public MockSourceConnector(
        SourceCapabilities? capabilities = null,
        IReadOnlyDictionary<string, (DicomInstanceHeader Header, byte[] Bytes)>? objects = null)
    {
        _capabilities = capabilities ?? DefaultCapabilities();
        _objects = objects is null
            ? []
            : new Dictionary<string, (DicomInstanceHeader, byte[])>(objects, StringComparer.Ordinal);
        _summaries = _objects.ToDictionary(
            pair => pair.Key,
            pair => FromHeader(pair.Value.Header),
            StringComparer.Ordinal);
    }

    /// <summary>Operations cancelled through <see cref="CancelAsync"/>.</summary>
    public IReadOnlyList<string> CancelledOperations => _cancelledOperations;

    /// <summary>Import (push) requests received through <see cref="ImportAsync"/>.</summary>
    public IReadOnlyList<DicomImportRequest> Imports => _imports;

    public SourceKind Kind => _capabilities.Kind;

    public Task<SourceCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_capabilities);
    }

    public Task<SourceStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new SourceStatus(_capabilities.Kind, "Ready", null, DateTimeOffset.UtcNow));
    }

    public async IAsyncEnumerable<DicomObjectSummary> DiscoverAsync(
        SourceDiscoveryRequest? request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var summary in _summaries.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return summary;
        }
    }

    public async IAsyncEnumerable<DicomObjectSummary> QueryAsync(
        SourceQuery query,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var summary in _summaries.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            if (Matches(summary, query))
            {
                yield return summary;
            }
        }
    }

    public Task<DicomFetchResult> FetchAsync(DicomFetchRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = request.SopInstanceUid
                  ?? throw new ArgumentException("The mock provider fetches by SOP Instance UID.", nameof(request));
        if (!_objects.TryGetValue(key, out var obj))
        {
            throw new ConnectorNotFoundException($"Mock provider holds no object {key}.");
        }

        return Task.FromResult(new DicomFetchResult(
            FromHeader(obj.Header),
            obj.Header,
            obj.Bytes));
    }

    public Task<DicomImportResult> ImportAsync(DicomImportRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _imports.Add(request);
        // The mock accepts nothing: pushes are exercised by real adapters; conformance only needs
        // a well-formed rejection with diagnostics.
        var result = new DicomImportResult(
            OperationId: $"mock-{Guid.NewGuid():N}",
            AcceptedSourceIds: [],
            RejectedSourceIds: request.Objects.Select(o => o.SourceId).ToList(),
            Diagnostics: [new SourceDiagnostic("sdk.mock_push_unsupported", "The mock provider does not push.")]);
        return Task.FromResult(result);
    }

    public Task CancelAsync(string operationId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _cancelledOperations.Add(operationId);
        return Task.CompletedTask;
    }

    private static DicomObjectSummary FromHeader(DicomInstanceHeader header) => new(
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

    private static bool Matches(DicomObjectSummary summary, SourceQuery query)
    {
        foreach (var (key, value) in query.Keys)
        {
            var actual = key switch
            {
                "StudyInstanceUID" => summary.StudyInstanceUid,
                "SeriesInstanceUID" => summary.SeriesInstanceUid,
                "SOPInstanceUID" => summary.SopInstanceUid,
                "Modality" => summary.Modality,
                _ => null,
            };
            if (actual is null || !string.Equals(actual, value, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static SourceCapabilities DefaultCapabilities() => new(
        Kind: SourceKind.CustomApi,
        SupportedSopClasses: ["1.2.840.10008.5.1.4.1.1.2"],
        SupportedTransferSyntaxes: ["1.2.840.10008.1.2.1"],
        SupportsQuery: true,
        SupportsRetrieve: true,
        SupportsStore: false,
        SupportsPush: false,
        Protocols: ["mock-json"],
        SdkVersion: ConnectorSdkContracts.Version,
        Provenance: new ConnectorProvenance("RadPlan.Connectors.Conformance.Mock", "1.0.0", ConnectorSdkContracts.Version, SourceKind.CustomApi));
}
