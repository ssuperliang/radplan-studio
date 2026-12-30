using RadPlan.Contracts.Modules;

namespace RadPlan.Modules.Imaging.Contracts;

/// <summary>
/// Application boundary for the Imaging module. Other modules may depend on this contract assembly
/// but never on the Imaging implementation assembly.
/// </summary>
/// <remarks>Owns imaging series, DICOM instances, registration and image geometry.</remarks>
public interface IImagingModule : IModule
{
}
