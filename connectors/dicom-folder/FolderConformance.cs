namespace RadPlan.Connectors.DicomFolder;

using RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// Declared folder-source conformance (TPS-FR-138): the SOP classes and transfer syntaxes the
/// folder adapter accepts, plus the SDK provenance it declares (T2.3.1). Exposed through
/// <see cref="ISourceConnector.GetCapabilitiesAsync"/> so unsupported transfers are rejected up
/// front, never discovered mid-retrieve.
/// </summary>
public static class FolderConformance
{
    /// <summary>SDK provenance declared by this adapter (T2.3.1).</summary>
    public static readonly ConnectorProvenance Provenance =
        new("RadPlan.Connectors.DicomFolder", "1.0.0", ConnectorSdkContracts.Version, SourceKind.Folder);
}
