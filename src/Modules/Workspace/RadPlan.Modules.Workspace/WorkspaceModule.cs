using RadPlan.Contracts.Modules;
using RadPlan.Modules.Workspace.Contracts;

namespace RadPlan.Modules.Workspace;

/// <summary>
/// Composition entry point for the Workspace module. Business capabilities are added by later work
/// items; this type publishes the module identity and satisfies the boundary contract.
/// </summary>
public sealed class WorkspaceModule : IWorkspaceModule
{
    /// <summary>Module identity metadata.</summary>
    public static readonly ModuleDescriptor ModuleInfo = new(
        "Workspace",
        "RadPlan.Modules.Workspace",
        "Owns workspace navigation, sessions, collaboration and crash recovery.");

    /// <inheritdoc />
    public ModuleDescriptor Descriptor => ModuleInfo;
}
