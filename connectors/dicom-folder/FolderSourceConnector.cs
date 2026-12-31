using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RadPlan.Connectors.DicomCommon;
using RadPlan.Modules.Interoperability.Contracts.Connectors;

namespace RadPlan.Connectors.DicomFolder;

/// <summary>
/// Folder source adapter implementing the unified <see cref="ISourceConnector"/> port (ADR-012).
/// Discovers DICOM Part 10 files under a root folder, parses them, registers them by SOP Instance
/// UID with content hashing and UID-collision flagging, and fetches raw bytes on demand. Returns
/// source metadata and byte streams only — no database access.
/// </summary>
public sealed class FolderSourceConnector : ISourceConnector
{
    // SOP classes in scope for this feature (architecture v0.3 §4.1). CT covers CBCT; registration
    // objects are imported for reference-frame validation.
    private static readonly string[] FolderSopClasses =
    [
        "1.2.840.10008.5.1.4.1.1.2",     // CT Image Storage
        "1.2.840.10008.5.1.4.1.1.2.1",   // Enhanced CT Image Storage
        "1.2.840.10008.5.1.4.1.1.4",     // MR Image Storage
        "1.2.840.10008.5.1.4.1.1.4.1",   // Enhanced MR Image Storage
        "1.2.840.10008.5.1.4.1.1.128",   // Positron Emission Tomography Image Storage
        "1.2.840.10008.5.1.4.1.1.481.1", // RT Image Storage
        "1.2.840.10008.5.1.4.1.1.481.2", // RT Dose Storage
        "1.2.840.10008.5.1.4.1.1.481.3", // RT Structure Set Storage
        "1.2.840.10008.5.1.4.1.1.481.5", // RT Plan Storage
        "1.2.840.10008.5.1.4.1.1.66.1",  // Spatial Registration Storage
    ];

    // Uncompressed transfer syntaxes the parser reads. Compressed pixel data requires the fo-dicom
    // codecs package (deferred); compressed instances are still discoverable metadata-only.
    private static readonly string[] FolderTransferSyntaxes =
    [
        "1.2.840.10008.1.2",       // Implicit VR Little Endian
        "1.2.840.10008.1.2.1",     // Explicit VR Little Endian
        "1.2.840.10008.1.2.2",     // Explicit VR Big Endian
        "1.2.840.10008.1.2.1.99",  // Deflated Explicit VR Little Endian
    ];

    private readonly DicomFolderOptions _options;
    private readonly DicomInstanceParser _parser;
    private readonly DicomInstanceRegistry _registry = new();
    private readonly ILogger<FolderSourceConnector> _logger;
    private readonly ISourceConnectorAudit _audit;

    public FolderSourceConnector(
        DicomFolderOptions options,
        ILogger<FolderSourceConnector>? logger = null,
        ISourceConnectorAudit? audit = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? NullLogger<FolderSourceConnector>.Instance;
        _audit = audit ?? NoopSourceConnectorAudit.Instance;
        _parser = new DicomInstanceParser();
    }

    public SourceKind Kind => SourceKind.Folder;

    public Task<SourceCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new SourceCapabilities(
            Kind: SourceKind.Folder,
            SupportedSopClasses: FolderSopClasses,
            SupportedTransferSyntaxes: FolderTransferSyntaxes,
            SupportsQuery: false,
            SupportsRetrieve: true,
            SupportsStore: false,
            SupportsPush: false,
            Protocols: ["folder-scan"],
            SdkVersion: ConnectorSdkContracts.Version,
            Provenance: FolderConformance.Provenance));
    }

    public Task<SourceStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var state = Directory.Exists(_options.RootPath) ? "Ready" : "Error";
        var detail = Directory.Exists(_options.RootPath) ? null : "folder.root_not_found";
        return Task.FromResult(new SourceStatus(SourceKind.Folder, state, detail, DateTimeOffset.UtcNow));
    }

    public async IAsyncEnumerable<DicomObjectSummary> DiscoverAsync(
        SourceDiscoveryRequest? request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        DicomConnectorBootstrap.EnsureInitialized();

        var root = string.IsNullOrWhiteSpace(request?.Scope) ? _options.RootPath : request.Scope;
        var scanner = new DicomFolderScanner();
        var operationId = Guid.NewGuid().ToString("N");
        _audit.RecordOperation(new SourceAuditEvent(DateTimeOffset.UtcNow, SourceKind.Folder, "Discover", operationId, "Started", null, null));

        var discovered = 0;
        var skipped = 0;
        var failed = 0;
        var collisions = 0;

        await foreach (var entry in scanner.ScanAsync(root, _options.Recursive, _options.SearchPattern, cancellationToken).ConfigureAwait(false))
        {
            if (entry.Outcome != ScanOutcome.Accepted)
            {
                if (entry.Outcome == ScanOutcome.Failed)
                {
                    failed++;
                    _logger.LogWarning("Folder scan failed for {RelativePath}: {Detail}", entry.RelativePath, entry.Detail);
                }
                else
                {
                    skipped++;
                }

                continue;
            }

            var fullPath = Path.Combine(Path.GetFullPath(root), entry.RelativePath);
            byte[] bytes;
            try
            {
                bytes = await File.ReadAllBytesAsync(fullPath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed++;
                _logger.LogWarning("Folder scan could not read {RelativePath}: {ExceptionType}", entry.RelativePath, ex.GetType().Name);
                continue;
            }

            var sourceId = Guid.NewGuid().ToString("N");
            var header = _parser.Parse(sourceId, SourceKind.Folder, entry.RelativePath, bytes);
            var summary = ToSummary(header);

            var result = _registry.Register(new RegistryEntry(summary, fullPath, header.SopInstanceUid ?? string.Empty, header.ChecksumSha256));
            switch (result.Outcome)
            {
                case RegistryOutcome.Registered:
                    _logger.LogDebug("Registered {SourceId} modality {Modality}", summary.SourceId, summary.Modality);
                    break;
                case RegistryOutcome.Duplicate:
                    _logger.LogDebug("Duplicate instance {SourceId} sop {SopInstanceUid}", summary.SourceId, summary.SopInstanceUid);
                    break;
                case RegistryOutcome.Collision:
                    collisions++;
                    // UIDs and hashes are opaque; no PHI is logged.
                    _logger.LogWarning("UID collision flagged for sop {SopInstanceUid}: {Detail}", summary.SopInstanceUid, result.Diagnostic?.Message);
                    break;
            }

            discovered++;
            yield return summary;
        }

        _audit.RecordOperation(new SourceAuditEvent(
            DateTimeOffset.UtcNow, SourceKind.Folder, "Discover", operationId, "Succeeded", null,
            $"discovered={discovered}; skipped={skipped}; failed={failed}; collisions={collisions}"));
    }

    public IAsyncEnumerable<DicomObjectSummary> QueryAsync(
        SourceQuery query,
        CancellationToken cancellationToken = default)
    {
        // Folder sources are local and have no server-side query; discovery already filters locally.
        throw new ConnectorNotSupportedException("Folder sources do not support server-side query; use DiscoverAsync.");
    }

    public async Task<DicomFetchResult> FetchAsync(DicomFetchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        DicomConnectorBootstrap.EnsureInitialized();

        var entry = _registry.FindFirst(request.StudyInstanceUid, request.SeriesInstanceUid, request.SopInstanceUid);
        if (entry is null)
        {
            throw new ConnectorNotFoundException(
                $"No discovered instance matches study {request.StudyInstanceUid} / series {request.SeriesInstanceUid} / sop {request.SopInstanceUid}; run DiscoverAsync first.");
        }

        var bytes = await File.ReadAllBytesAsync(entry.FilePath, cancellationToken).ConfigureAwait(false);
        var header = _parser.Parse(entry.Summary.SourceId, SourceKind.Folder, entry.FilePath, bytes);

        if (_options.VerifyChecksumOnFetch && !string.Equals(header.ChecksumSha256, entry.ChecksumSha256, StringComparison.Ordinal))
        {
            throw new ConnectorIntegrityException(
                $"Content hash changed since discovery for sop {entry.SopInstanceUid}: {entry.ChecksumSha256} vs {header.ChecksumSha256}.");
        }

        return new DicomFetchResult(entry.Summary, header, bytes);
    }

    public Task<DicomImportResult> ImportAsync(DicomImportRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        // A local folder is read-only; pushing is unsupported (capability mismatch is rejected up front).
        throw new ConnectorNotSupportedException("Folder sources are read-only and do not support import/push.");
    }

    public Task CancelAsync(string operationId, CancellationToken cancellationToken = default)
    {
        // Folder discovery is driven by the caller-supplied CancellationToken; there is no long-lived
        // operation handle to cancel. No-op that still observes cancellation.
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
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
}
