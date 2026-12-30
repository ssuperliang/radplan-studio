using RadPlan.Contracts.Modules;

namespace RadPlan.Modules.Dose.Contracts;

/// <summary>
/// Application boundary for the Dose module. Other modules may depend on this contract assembly
/// but never on the Dose implementation assembly.
/// </summary>
/// <remarks>Owns dose calculation, optimization and calculation provenance.</remarks>
public interface IDoseModule : IModule
{
}
