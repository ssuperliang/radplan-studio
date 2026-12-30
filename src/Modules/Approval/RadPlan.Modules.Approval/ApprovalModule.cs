using RadPlan.Contracts.Modules;
using RadPlan.Modules.Approval.Contracts;

namespace RadPlan.Modules.Approval;

/// <summary>
/// Composition entry point for the Approval module. Business capabilities are added by later work
/// items; this type publishes the module identity and satisfies the boundary contract.
/// </summary>
public sealed class ApprovalModule : IApprovalModule
{
    /// <summary>Module identity metadata.</summary>
    public static readonly ModuleDescriptor ModuleInfo = new(
        "Approval",
        "RadPlan.Modules.Approval",
        "Owns plan evaluation, QA, approval gates and release decisions.");

    /// <inheritdoc />
    public ModuleDescriptor Descriptor => ModuleInfo;
}
