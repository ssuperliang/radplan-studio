namespace RadPlan.Contracts.Capabilities;

/// <summary>
/// Stable capability keys used to gate modalities, engines, workflows and interfaces by site
/// licensing, commissioning and regulatory authorization. Keys are part of the v1 contract:
/// never rename or reuse a key. See <c>docs/architecture/capability-registry.md</c>.
/// </summary>
public static class CapabilityKeys
{
    // Modalities
    public const string ModalityPhoton = "modality.photon";
    public const string ModalityElectron = "modality.electron";
    public const string ModalityProton = "modality.proton";
    public const string ModalityCarbon = "modality.carbon";

    // Calculation and processing engines
    public const string EngineDoseCalculation = "engine.dose-calculation";
    public const string EngineOptimization = "engine.optimization";
    public const string EngineRegistration = "engine.registration";

    // Workflows
    public const string WorkflowArc = "workflow.arc";
    public const string WorkflowAdaptive = "workflow.adaptive";

    // Interoperability interfaces
    public const string InteropDimse = "interop.dimse";
    public const string InteropDicomWeb = "interop.dicomweb";
}
