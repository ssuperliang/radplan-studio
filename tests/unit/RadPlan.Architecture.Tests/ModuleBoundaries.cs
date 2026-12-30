namespace RadPlan.Architecture.Tests;

/// <summary>
/// Declares one module boundary: the projects that expose and implement the module, and the
/// other modules whose contracts this module may reference. This table is the executable form
/// of <c>docs/architecture/module-boundaries.md</c>.
/// </summary>
internal sealed record ModuleBoundary(string Name, IReadOnlyList<string> DependsOn)
{
    public string ContractsProject => $"RadPlan.Modules.{Name}.Contracts";

    public string ImplementationProject => $"RadPlan.Modules.{Name}";
}

internal static class ModuleBoundaries
{
    /// <summary>The approved module set and allowed contract-level dependency direction.</summary>
    public static IReadOnlyList<ModuleBoundary> All { get; } =
    [
        new("Patient", []),
        new("Imaging", ["Patient"]),
        new("Structures", ["Patient", "Imaging"]),
        new("Planning", ["Patient", "Structures"]),
        new("Dose", ["Patient", "Planning"]),
        new("Approval", ["Patient", "Planning", "Dose"]),
        new("Interoperability", ["Patient", "Imaging", "Structures", "Planning", "Dose", "Approval"]),
        new("Workspace", ["Patient", "Imaging", "Structures", "Planning", "Dose", "Approval"]),
    ];

    /// <summary>Builds the reference graph implied by <see cref="All"/>, used as a known-good baseline.</summary>
    public static Dictionary<string, IReadOnlyList<string>> ExpectedGraph()
    {
        var graph = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var module in All)
        {
            var dependencyContracts = module.DependsOn
                .Select(dependency => $"RadPlan.Modules.{dependency}.Contracts")
                .ToList();

            graph[module.ContractsProject] = new[] { "RadPlan.Contracts" }
                .Concat(dependencyContracts)
                .ToList();
            graph[module.ImplementationProject] = new[] { "RadPlan.Contracts", module.ContractsProject }
                .Concat(dependencyContracts)
                .ToList();
        }

        return graph;
    }
}
