using RadPlan.Contracts.Modules;
using RadPlan.Modules.Patient.Contracts;

namespace RadPlan.Modules.Patient;

/// <summary>
/// Composition entry point for the Patient module. Business capabilities are added by later work
/// items; this type publishes the module identity and satisfies the boundary contract.
/// </summary>
public sealed class PatientModule : IPatientModule
{
    /// <summary>Module identity metadata.</summary>
    public static readonly ModuleDescriptor ModuleInfo = new(
        "Patient",
        "RadPlan.Modules.Patient",
        "Owns patient, course and task identity and reconciliation.");

    /// <inheritdoc />
    public ModuleDescriptor Descriptor => ModuleInfo;
}
