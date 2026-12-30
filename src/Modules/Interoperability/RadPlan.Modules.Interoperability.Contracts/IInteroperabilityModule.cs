using RadPlan.Contracts.Modules;

namespace RadPlan.Modules.Interoperability.Contracts;

/// <summary>
/// Application boundary for the Interoperability module. Other modules may depend on this contract assembly
/// but never on the Interoperability implementation assembly.
/// </summary>
/// <remarks>Owns import/export (DICOM folder, DIMSE, DICOMweb, custom API) mapped onto clinical contracts.</remarks>
public interface IInteroperabilityModule : IModule
{
}
