namespace RadPlan.Architecture.Tests;

/// <summary>
/// Evaluates a project/assembly reference graph against the module boundary table. The rule set
/// is intentionally pure (graph in, violations out) so it can be exercised with synthetic graphs
/// as well as the real repository.
/// </summary>
internal static class ModuleBoundaryRules
{
    /// <summary>Returns human-readable violations; an empty list means the graph is compliant.</summary>
    public static IReadOnlyList<string> Evaluate(
        IReadOnlyList<ModuleBoundary> boundaries,
        IReadOnlyDictionary<string, IReadOnlyList<string>> references)
    {
        ArgumentNullException.ThrowIfNull(boundaries);
        ArgumentNullException.ThrowIfNull(references);

        var violations = new List<string>();
        var moduleNames = boundaries.Select(boundary => boundary.Name).ToHashSet(StringComparer.Ordinal);

        foreach (var module in boundaries)
        {
            foreach (var dependency in module.DependsOn.Where(name => !moduleNames.Contains(name)))
            {
                violations.Add($"{module.Name}: depends on undeclared module '{dependency}'");
            }

            var dependencyContracts = module.DependsOn
                .Select(dependency => $"RadPlan.Modules.{dependency}.Contracts")
                .ToHashSet(StringComparer.Ordinal);

            // Contracts assemblies are the public surface: shared primitives + declared dependency contracts only.
            var contractsAllowed = new HashSet<string>(dependencyContracts, StringComparer.Ordinal)
            {
                "RadPlan.Contracts",
            };

            if (!references.TryGetValue(module.ContractsProject, out var contractReferences))
            {
                violations.Add($"{module.ContractsProject}: project not found");
            }
            else
            {
                foreach (var reference in contractReferences.Where(reference => !contractsAllowed.Contains(reference)))
                {
                    violations.Add(
                        $"{module.ContractsProject} -> {reference}: contract assemblies may reference only RadPlan.Contracts and declared dependency contracts");
                }
            }

            // Implementation assemblies may add their own contracts but never another implementation.
            var implementationAllowed = new HashSet<string>(contractsAllowed, StringComparer.Ordinal)
            {
                module.ContractsProject,
            };

            if (!references.TryGetValue(module.ImplementationProject, out var implementationReferences))
            {
                violations.Add($"{module.ImplementationProject}: project not found");
            }
            else
            {
                foreach (var reference in implementationReferences.Where(reference => !implementationAllowed.Contains(reference)))
                {
                    violations.Add(
                        $"{module.ImplementationProject} -> {reference}: implementation assemblies may reference only RadPlan.Contracts, their own contracts and declared dependency contracts");
                }
            }
        }

        return violations;
    }
}
