using RadPlan.Contracts.Modules;

namespace RadPlan.Modules.Structures.Contracts;

/// <summary>
/// Application boundary for the Structures module. Other modules may depend on this contract assembly
/// but never on the Structures implementation assembly.
/// </summary>
/// <remarks>Owns structure sets, contour definitions and derived geometry.</remarks>
public interface IStructuresModule : IModule
{
}
