using RadPlan.Contracts.Modules;

namespace RadPlan.Modules.Approval.Contracts;

/// <summary>
/// Application boundary for the Approval module. Other modules may depend on this contract assembly
/// but never on the Approval implementation assembly.
/// </summary>
/// <remarks>Owns plan evaluation, QA, approval gates and release decisions.</remarks>
public interface IApprovalModule : IModule
{
}
