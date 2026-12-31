namespace RadPlan.Connectors.DicomWeb;

using RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// Declared DICOMweb conformance (TPS-FR-138/145): the exact SOP classes and transfer syntaxes
/// this connector offers/accepts, plus the DICOMweb profiles it speaks. Exposed through
/// <see cref="ISourceConnector.GetCapabilitiesAsync"/> so unsupported transfers are rejected up
/// front, never discovered mid-transfer.
/// </summary>
public static class DicomWebConformance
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
        "1.2.840.10008.1.2.1.99",  // Deflated Explicit VR Little Endian
    ];

    public static readonly IReadOnlyList<string> Protocols =
    [
        "QIDO-RS",
        "WADO-RS",
        "STOW-RS",
    ];

    /// <summary>DICOM JSON media type used by QIDO-RS and STOW-RS responses.</summary>
    public const string DicomJsonMediaType = "application/dicom+json";

    /// <summary>Part 10 binary media type used by WADO-RS and STOW-RS request bodies.</summary>
    public const string DicomMediaType = "application/dicom";

    /// <summary>STOW-RS request body multipart subtype (the full media type is <c>multipart/related</c>).</summary>
    public const string StowRsSubtype = "related";

    /// <summary>SDK provenance declared by this adapter (T2.3.1).</summary>
    public static readonly ConnectorProvenance Provenance =
        new("RadPlan.Connectors.DicomWeb", "1.0.0", ConnectorSdkContracts.Version, SourceKind.DicomWeb);
}
