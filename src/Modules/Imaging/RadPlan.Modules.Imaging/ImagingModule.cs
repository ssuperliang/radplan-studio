using RadPlan.Contracts.Modules;
using RadPlan.Modules.Imaging.Contracts;

namespace RadPlan.Modules.Imaging;

/// <summary>
/// Composition entry point for the Imaging module. Business capabilities are added by later work
/// items; this type publishes the module identity and satisfies the boundary contract.
/// </summary>
public sealed class ImagingModule : IImagingModule
{
    /// <summary>Module identity metadata.</summary>
    public static readonly ModuleDescriptor ModuleInfo = new(
        "Imaging",
        "RadPlan.Modules.Imaging",
        "Owns imaging series, DICOM instances, registration and image geometry.");

    /// <inheritdoc />
    public ModuleDescriptor Descriptor => ModuleInfo;
}
