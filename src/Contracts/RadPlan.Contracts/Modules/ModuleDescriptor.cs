namespace RadPlan.Contracts.Modules;

/// <summary>
/// Identity metadata published by every RadPlan clinical module implementation through its
/// contract assembly. Used by composition, diagnostics and architecture checks.
/// </summary>
/// <param name="Name">Logical module name (for example <c>Patient</c>).</param>
/// <param name="ImplementationAssembly">Simple name of the module implementation assembly.</param>
/// <param name="Responsibility">One-line statement of the invariant the module owns.</param>
public sealed record ModuleDescriptor(string Name, string ImplementationAssembly, string Responsibility);
