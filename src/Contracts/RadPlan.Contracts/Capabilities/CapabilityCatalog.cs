namespace RadPlan.Contracts.Capabilities;

/// <summary>Static description of a capability that can be enabled for a site.</summary>
/// <param name="Key">Stable key from <see cref="CapabilityKeys"/>.</param>
/// <param name="DisplayName">Short human-readable name (UI label).</param>
/// <param name="Category">Grouping used by navigation and read models.</param>
/// <param name="Summary">One-line statement of what the capability unlocks.</param>
/// <param name="RequiresRegionalAuthorization">
/// When <c>true</c>, the deployment region must explicitly authorize the capability in addition to
/// a valid license and commissioning record.
/// </param>
public sealed record CapabilityDefinition(
    string Key,
    string DisplayName,
    string Category,
    string Summary,
    bool RequiresRegionalAuthorization);

/// <summary>
/// The catalog of gated capabilities. Definitions are code-owned so keys and categories stay
/// stable across deployments; whether a capability is usable is decided per site by the registry
/// from licenses, commissioning records and regional authorization.
/// </summary>
public static class CapabilityCatalog
{
    public static IReadOnlyList<CapabilityDefinition> All { get; } =
    [
        new(CapabilityKeys.ModalityPhoton, "Photon planning", "Modality", "Photon external-beam planning (3D conformal, IMRT and arc).", RequiresRegionalAuthorization: false),
        new(CapabilityKeys.ModalityElectron, "Electron planning", "Modality", "Electron external-beam planning.", RequiresRegionalAuthorization: false),
        new(CapabilityKeys.ModalityProton, "Proton planning", "Modality", "Proton pencil-beam and intensity-modulated planning.", RequiresRegionalAuthorization: true),
        new(CapabilityKeys.ModalityCarbon, "Carbon-ion planning", "Modality", "Carbon-ion planning including biological dose models.", RequiresRegionalAuthorization: true),
        new(CapabilityKeys.EngineDoseCalculation, "Dose calculation engine", "Engine", "Production dose calculation engines and commissioned beam models.", RequiresRegionalAuthorization: false),
        new(CapabilityKeys.EngineOptimization, "Optimization engine", "Engine", "Inverse treatment-plan optimization engines.", RequiresRegionalAuthorization: false),
        new(CapabilityKeys.EngineRegistration, "Image registration engine", "Engine", "Deformable and rigid image registration engines.", RequiresRegionalAuthorization: false),
        new(CapabilityKeys.WorkflowArc, "Arc planning workflow", "Workflow", "Arc delivery planning with delivery-feasibility checks.", RequiresRegionalAuthorization: false),
        new(CapabilityKeys.WorkflowAdaptive, "Adaptive planning workflow", "Workflow", "Online and offline adaptive planning workflows.", RequiresRegionalAuthorization: true),
        new(CapabilityKeys.InteropDimse, "DIMSE network interface", "Interoperability", "DIMSE query/retrieve and send against external DICOM nodes.", RequiresRegionalAuthorization: false),
        new(CapabilityKeys.InteropDicomWeb, "DICOMweb interface", "Interoperability", "DICOMweb (QIDO-RS, WADO-RS, STOW-RS) integration profiles.", RequiresRegionalAuthorization: false),
    ];

    private static readonly IReadOnlyDictionary<string, CapabilityDefinition> ByKey =
        All.ToDictionary(definition => definition.Key, StringComparer.Ordinal);

    /// <summary>Looks up a definition by exact key.</summary>
    public static bool TryGet(string? key, out CapabilityDefinition definition)
    {
        if (key is not null && ByKey.TryGetValue(key, out var found))
        {
            definition = found;
            return true;
        }

        definition = null!;
        return false;
    }
}
