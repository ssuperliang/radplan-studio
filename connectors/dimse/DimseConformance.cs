namespace RadPlan.Connectors.Dimse;

using RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// Declared DIMSE conformance (TPS-FR-138): the exact SOP classes and transfer syntaxes this
/// connector offers/accepts. Exposed through <see cref="ISourceConnector.GetCapabilitiesAsync"/> so
/// unsupported transfers are rejected up front, never discovered mid-retrieve.
/// </summary>
public static class DimseConformance
{
    public static readonly IReadOnlyList<string> SopClasses =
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

    public static readonly IReadOnlyList<string> TransferSyntaxes =
    [
        "1.2.840.10008.1.2",       // Implicit VR Little Endian
        "1.2.840.10008.1.2.1",     // Explicit VR Little Endian
        "1.2.840.10008.1.2.2",     // Explicit VR Big Endian
    ];

    public static readonly IReadOnlyList<string> Protocols =
    [
        "C-ECHO",
        "C-FIND",
        "C-MOVE",
        "C-GET",
        "C-STORE",
    ];

    /// <summary>SDK provenance declared by this adapter (T2.3.1).</summary>
    public static readonly ConnectorProvenance Provenance =
        new("RadPlan.Connectors.Dimse", "1.0.0", ConnectorSdkContracts.Version, SourceKind.Dimse);
}
