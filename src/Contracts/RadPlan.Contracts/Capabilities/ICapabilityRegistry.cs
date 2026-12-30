namespace RadPlan.Contracts.Capabilities;

/// <summary>
/// Server-side evaluation of the site capability registry. Modules and endpoint gates depend on
/// this abstraction only; the implementation lives in <c>src/BuildingBlocks/RadPlan.Capabilities</c>.
/// </summary>
public interface ICapabilityRegistry
{
    /// <summary>Evaluates every capability in <see cref="CapabilityCatalog"/> in catalog order.</summary>
    IReadOnlyList<CapabilityStatus> EvaluateAll();

    /// <summary>
    /// Evaluates one capability key. Unknown keys never throw: they return a disabled status with
    /// a <see cref="CapabilityBlockerCodes.UnknownCapability"/> blocker so gates fail closed.
    /// </summary>
    CapabilityStatus Evaluate(string capabilityKey);
}
