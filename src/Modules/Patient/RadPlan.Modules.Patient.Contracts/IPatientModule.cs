using RadPlan.Contracts.Modules;

namespace RadPlan.Modules.Patient.Contracts;

/// <summary>
/// Application boundary for the Patient module. Other modules may depend on this contract assembly
/// but never on the Patient implementation assembly.
/// </summary>
/// <remarks>Owns patient, course and task identity and reconciliation.</remarks>
public interface IPatientModule : IModule
{
}
