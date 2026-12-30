using RadPlan.Contracts.Modules;
using RadPlan.Modules.Structures.Contracts;

namespace RadPlan.Modules.Structures;

/// <summary>
/// Composition entry point for the Structures module. Business capabilities are added by later work
/// items; this type publishes the module identity and satisfies the boundary contract.
/// </summary>
public sealed class StructuresModule : IStructuresModule
{
    /// <summary>Module identity metadata.</summary>
    public static readonly ModuleDescriptor ModuleInfo = new(
        "Structures",
        "RadPlan.Modules.Structures",
        "Owns structure sets, contour definitions and derived geometry.");

    /// <inheritdoc />
    public ModuleDescriptor Descriptor => ModuleInfo;
}
