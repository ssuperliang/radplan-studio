using RadPlan.Contracts.Modules;

namespace RadPlan.Modules.Workspace.Contracts;

/// <summary>
/// Application boundary for the Workspace module. Other modules may depend on this contract assembly
/// but never on the Workspace implementation assembly.
/// </summary>
/// <remarks>Owns workspace navigation, sessions, collaboration and crash recovery.</remarks>
public interface IWorkspaceModule : IModule
{
}
