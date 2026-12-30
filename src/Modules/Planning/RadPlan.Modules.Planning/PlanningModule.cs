using RadPlan.Contracts.Modules;
using RadPlan.Modules.Planning.Contracts;

namespace RadPlan.Modules.Planning;

/// <summary>
/// Composition entry point for the Planning module. Business capabilities are added by later work
/// items; this type publishes the module identity and satisfies the boundary contract.
/// </summary>
public sealed class PlanningModule : IPlanningModule
{
    /// <summary>Module identity metadata.</summary>
    public static readonly ModuleDescriptor ModuleInfo = new(
        "Planning",
        "RadPlan.Modules.Planning",
        "Owns prescription, beam and machine models, plan intent and planning workflow.");

    /// <inheritdoc />
    public ModuleDescriptor Descriptor => ModuleInfo;
}
