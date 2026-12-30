using RadPlan.Contracts.Modules;

namespace RadPlan.Modules.Planning.Contracts;

/// <summary>
/// Application boundary for the Planning module. Other modules may depend on this contract assembly
/// but never on the Planning implementation assembly.
/// </summary>
/// <remarks>Owns prescription, beam and machine models, plan intent and planning workflow.</remarks>
public interface IPlanningModule : IModule
{
}
