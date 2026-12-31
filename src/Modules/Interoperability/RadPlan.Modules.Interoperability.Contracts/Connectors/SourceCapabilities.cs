namespace RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// Declared capabilities of a source connector. Capabilities are reported before transfer so that
/// unsupported features are rejected up front (TPS-FR-144), never discovered as a mid-transfer
/// failure.
/// </summary>
public sealed record SourceCapabilities(
    SourceKind Kind,

    /// <summary>Supported DICOM SOP Class UIDs for query/retrieve/store.</summary>
    IReadOnlyList<string> SupportedSopClasses,

    /// <summary>Supported DICOM Transfer Syntax UIDs.</summary>
    IReadOnlyList<string> SupportedTransferSyntaxes,

    /// <summary>Whether server-side query is supported (C-FIND / QIDO-RS).</summary>
    bool SupportsQuery,

    /// <summary>Whether object retrieval is supported (C-MOVE/C-GET / WADO-RS / folder read).</summary>
    bool SupportsRetrieve,

    /// <summary>Whether the connector can receive/persist objects locally (C-STORE receiver / STOW-RS).</summary>
    bool SupportsStore,

    /// <summary>Whether the connector can push objects to a remote (C-STORE SCU / STOW-RS).</summary>
    bool SupportsPush,

    /// <summary>Protocol/profile labels (e.g. "C-FIND", "C-MOVE", "QIDO-RS", "WADO-RS", "STOW-RS").</summary>
    IReadOnlyList<string> Protocols,

    /// <summary>SDK contract version this adapter was built against; null for legacy adapters (conformance flags it).</summary>
    string? SdkVersion = null,

    /// <summary>Adapter provenance (implementation name/version); null for legacy adapters (conformance flags it).</summary>
    ConnectorProvenance? Provenance = null);
