using RadPlan.Contracts.Modules;
using RadPlan.Modules.Interoperability.Contracts;

namespace RadPlan.Modules.Interoperability;

/// <summary>
/// Composition entry point for the Interoperability module. Business capabilities are added by later work
/// items; this type publishes the module identity and satisfies the boundary contract.
/// </summary>
public sealed class InteroperabilityModule : IInteroperabilityModule
{
    /// <summary>Module identity metadata.</summary>
    public static readonly ModuleDescriptor ModuleInfo = new(
        "Interoperability",
        "RadPlan.Modules.Interoperability",
        "Owns import/export (DICOM folder, DIMSE, DICOMweb, custom API) mapped onto clinical contracts.");

    /// <inheritdoc />
    public ModuleDescriptor Descriptor => ModuleInfo;
}
