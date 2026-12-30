using RadPlan.Contracts.Modules;
using RadPlan.Modules.Dose.Contracts;

namespace RadPlan.Modules.Dose;

/// <summary>
/// Composition entry point for the Dose module. Business capabilities are added by later work
/// items; this type publishes the module identity and satisfies the boundary contract.
/// </summary>
public sealed class DoseModule : IDoseModule
{
    /// <summary>Module identity metadata.</summary>
    public static readonly ModuleDescriptor ModuleInfo = new(
        "Dose",
        "RadPlan.Modules.Dose",
        "Owns dose calculation, optimization and calculation provenance.");

    /// <inheritdoc />
    public ModuleDescriptor Descriptor => ModuleInfo;
}
