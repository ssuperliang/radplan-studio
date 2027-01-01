namespace RadPlan.Connectors.CustomApi;

using RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// Declared custom API conformance (TPS-FR-138/144): the SOP classes and transfer syntaxes this
/// adapter accepts from site manifests, plus the SDK provenance it declares (T2.3.1). The custom
/// API speaks a site-specific JSON manifest protocol, mapped onto the same
/// <see cref="DicomInstanceHeader"/> contract as the DICOM connectors so one pipeline serves all
/// sources.
/// </summary>
public static class CustomApiConformance
{
    public static readonly IReadOnlyList<string> SopClasses =
    [
        "1.2.840.10008.5.1.4.1.1.2",     // CT Image Storage
        "1.2.840.10008.5.1.4.1.1.4",     // MR Image Storage
        "1.2.840.10008.5.1.4.1.1.128",   // Positron Emission Tomography Image Storage
        "1.2.840.10008.5.1.4.1.1.481.2", // RT Dose Storage
        "1.2.840.10008.5.1.4.1.1.481.3", // RT Structure Set Storage
        "1.2.840.10008.5.1.4.1.1.481.5", // RT Plan Storage
        "1.2.840.10008.5.1.4.1.1.66.1",  // Spatial Registration Storage
    ];

    public static readonly IReadOnlyList<string> TransferSyntaxes =
    [
        "1.2.840.10008.1.2",   // Implicit VR Little Endian
        "1.2.840.10008.1.2.1", // Explicit VR Little Endian
    ];

    public static readonly IReadOnlyList<string> Protocols =
    [
        "custom-json/1",
    ];

    /// <summary>SDK provenance declared by this adapter (T2.3.1).</summary>
    public static readonly ConnectorProvenance Provenance =
        new("RadPlan.Connectors.CustomApi", "1.0.0", ConnectorSdkContracts.Version, SourceKind.CustomApi);
}
