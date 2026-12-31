namespace RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// Unified source-adapter port (ADR-012, architecture v0.3 §4.2). Adapters return source metadata
/// and byte streams only — never privileged database access. Authorization, timeouts, cancellation,
/// retries, rate limits, certificate validation and audit are enforced at this boundary.
///
/// <para>Implementations live under <c>connectors/</c>; the port and its DTOs live here in the
/// Interoperability module contract so the module (T2.2.4 import pipeline) and the composition root
/// can depend on it without referencing any <c>connectors/</c> implementation.</para>
/// </summary>
public interface ISourceConnector
{
    SourceKind Kind { get; }

    /// <summary>Declared capabilities (SOP classes, transfer syntaxes, supported operations).</summary>
    Task<SourceCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default);

    /// <summary>Liveness/readiness snapshot.</summary>
    Task<SourceStatus> GetStatusAsync(CancellationToken cancellationToken = default);

    /// <summary>Enumerate available objects (folder scan / broad C-FIND / QIDO-RS at study level).</summary>
    IAsyncEnumerable<DicomObjectSummary> DiscoverAsync(SourceDiscoveryRequest? request, CancellationToken cancellationToken = default);

    /// <summary>Server-side search by keys (C-FIND / QIDO-RS).</summary>
    IAsyncEnumerable<DicomObjectSummary> QueryAsync(SourceQuery query, CancellationToken cancellationToken = default);

    /// <summary>Retrieve one object's raw bytes plus parsed header.</summary>
    Task<DicomFetchResult> FetchAsync(DicomFetchRequest request, CancellationToken cancellationToken = default);

    /// <summary>Push objects to a remote (C-STORE SCU / STOW-RS). Unsupported connectors return a rejected result.</summary>
    Task<DicomImportResult> ImportAsync(DicomImportRequest request, CancellationToken cancellationToken = default);

    /// <summary>Cancel an in-flight operation by its operation id.</summary>
    Task CancelAsync(string operationId, CancellationToken cancellationToken = default);
}
