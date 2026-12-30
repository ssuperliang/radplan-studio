namespace RadPlan.Contracts.Modules;

/// <summary>
/// Root marker for a module's public application boundary. Each module exposes exactly one
/// <c>I&lt;Module&gt;Module</c> interface (in <c>RadPlan.Modules.&lt;Module&gt;.Contracts</c>) that
/// derives from this type; other modules may depend on that contract but never on the
/// implementation project.
/// </summary>
public interface IModule
{
    /// <summary>Gets the descriptor identifying the module that implements this contract.</summary>
    ModuleDescriptor Descriptor { get; }
}
