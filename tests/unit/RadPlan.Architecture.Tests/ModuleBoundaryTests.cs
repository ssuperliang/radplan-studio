using System.Reflection;
using RadPlan.Contracts.Modules;
using Xunit;

namespace RadPlan.Architecture.Tests;

public sealed class ModuleBoundaryTests
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> RepositoryGraph =
        ProjectReferenceGraph.Load(ProjectReferenceGraph.FindRepositoryRoot());

    private static readonly IReadOnlyDictionary<string, IModule> ModuleInstances =
        new Dictionary<string, IModule>(StringComparer.Ordinal)
        {
            ["Patient"] = new RadPlan.Modules.Patient.PatientModule(),
            ["Imaging"] = new RadPlan.Modules.Imaging.ImagingModule(),
            ["Structures"] = new RadPlan.Modules.Structures.StructuresModule(),
            ["Planning"] = new RadPlan.Modules.Planning.PlanningModule(),
            ["Dose"] = new RadPlan.Modules.Dose.DoseModule(),
            ["Approval"] = new RadPlan.Modules.Approval.ApprovalModule(),
            ["Interoperability"] = new RadPlan.Modules.Interoperability.InteroperabilityModule(),
            ["Workspace"] = new RadPlan.Modules.Workspace.WorkspaceModule(),
        };

    private static readonly Assembly[] ModuleAssemblies =
    [
        typeof(RadPlan.Modules.Patient.PatientModule).Assembly,
        typeof(RadPlan.Modules.Patient.Contracts.IPatientModule).Assembly,
        typeof(RadPlan.Modules.Imaging.ImagingModule).Assembly,
        typeof(RadPlan.Modules.Imaging.Contracts.IImagingModule).Assembly,
        typeof(RadPlan.Modules.Structures.StructuresModule).Assembly,
        typeof(RadPlan.Modules.Structures.Contracts.IStructuresModule).Assembly,
        typeof(RadPlan.Modules.Planning.PlanningModule).Assembly,
        typeof(RadPlan.Modules.Planning.Contracts.IPlanningModule).Assembly,
        typeof(RadPlan.Modules.Dose.DoseModule).Assembly,
        typeof(RadPlan.Modules.Dose.Contracts.IDoseModule).Assembly,
        typeof(RadPlan.Modules.Approval.ApprovalModule).Assembly,
        typeof(RadPlan.Modules.Approval.Contracts.IApprovalModule).Assembly,
        typeof(RadPlan.Modules.Interoperability.InteroperabilityModule).Assembly,
        typeof(RadPlan.Modules.Interoperability.Contracts.IInteroperabilityModule).Assembly,
        typeof(RadPlan.Modules.Workspace.WorkspaceModule).Assembly,
        typeof(RadPlan.Modules.Workspace.Contracts.IWorkspaceModule).Assembly,
    ];

    [Fact]
    public void Declares_the_eight_approved_modules()
    {
        var names = ModuleBoundaries.All.Select(module => module.Name).ToList();

        Assert.Equal(8, names.Count);
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(ModuleInstances.Keys.OrderBy(name => name, StringComparer.Ordinal), names.OrderBy(name => name, StringComparer.Ordinal));
    }

    [Fact]
    public void Every_declared_module_has_a_contracts_project_and_an_implementation_project()
    {
        foreach (var module in ModuleBoundaries.All)
        {
            Assert.True(RepositoryGraph.ContainsKey(module.ContractsProject), $"Missing project {module.ContractsProject}");
            Assert.True(RepositoryGraph.ContainsKey(module.ImplementationProject), $"Missing project {module.ImplementationProject}");
        }
    }

    [Fact]
    public void Repository_project_references_satisfy_module_boundaries()
    {
        var violations = ModuleBoundaryRules.Evaluate(ModuleBoundaries.All, RepositoryGraph);

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Compiled_module_assemblies_reference_only_allowed_module_assemblies()
    {
        var graph = ModuleAssemblies.ToDictionary(
            assembly => assembly.GetName().Name!,
            assembly => (IReadOnlyList<string>)assembly.GetReferencedAssemblies()
                .Select(reference => reference.Name!)
                .Where(name => name.StartsWith("RadPlan.Modules.", StringComparison.Ordinal))
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList(),
            StringComparer.Ordinal);

        var violations = ModuleBoundaryRules.Evaluate(ModuleBoundaries.All, graph);

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Each_module_implementation_publishes_its_declared_descriptor()
    {
        var declared = ModuleBoundaries.All.ToDictionary(module => module.Name, StringComparer.Ordinal);

        foreach (var (name, module) in ModuleInstances)
        {
            var boundary = declared[name];
            var assemblyName = module.GetType().Assembly.GetName().Name;

            Assert.Equal(name, module.Descriptor.Name);
            Assert.Equal(boundary.ImplementationProject, assemblyName);
            Assert.Equal(boundary.ImplementationProject, module.Descriptor.ImplementationAssembly);
            Assert.False(string.IsNullOrWhiteSpace(module.Descriptor.Responsibility));
        }
    }

    [Fact]
    public void Accepts_the_declared_dependency_graph()
    {
        var violations = ModuleBoundaryRules.Evaluate(ModuleBoundaries.All, ModuleBoundaries.ExpectedGraph());

        Assert.Empty(violations);
    }

    [Fact]
    public void Rejects_contract_referencing_another_contract_outside_the_declared_matrix()
    {
        // Patient is the bottom of the dependency order; it must not reach into Imaging.
        var graph = GraphWith("RadPlan.Modules.Patient.Contracts", "RadPlan.Modules.Imaging.Contracts");

        var violations = ModuleBoundaryRules.Evaluate(ModuleBoundaries.All, graph);

        Assert.Contains(violations, violation =>
            violation.StartsWith("RadPlan.Modules.Patient.Contracts -> RadPlan.Modules.Imaging.Contracts:", StringComparison.Ordinal));
    }

    [Fact]
    public void Rejects_contract_referencing_an_implementation_project()
    {
        var graph = GraphWith("RadPlan.Modules.Planning.Contracts", "RadPlan.Modules.Structures");

        var violations = ModuleBoundaryRules.Evaluate(ModuleBoundaries.All, graph);

        Assert.Contains(violations, violation =>
            violation.StartsWith("RadPlan.Modules.Planning.Contracts -> RadPlan.Modules.Structures:", StringComparison.Ordinal));
    }

    [Fact]
    public void Rejects_implementation_referencing_another_implementation()
    {
        // Dose already may use Planning contracts; referencing the Planning implementation is still forbidden.
        var graph = GraphWith("RadPlan.Modules.Dose", "RadPlan.Modules.Planning");

        var violations = ModuleBoundaryRules.Evaluate(ModuleBoundaries.All, graph);

        Assert.Contains(violations, violation =>
            violation.StartsWith("RadPlan.Modules.Dose -> RadPlan.Modules.Planning:", StringComparison.Ordinal));
    }

    [Fact]
    public void Rejects_implementation_referencing_a_transitively_related_implementation()
    {
        // Approval may reference Dose.Contracts, never the Dose implementation.
        var graph = GraphWith("RadPlan.Modules.Approval", "RadPlan.Modules.Dose");

        var violations = ModuleBoundaryRules.Evaluate(ModuleBoundaries.All, graph);

        Assert.Contains(violations, violation =>
            violation.StartsWith("RadPlan.Modules.Approval -> RadPlan.Modules.Dose:", StringComparison.Ordinal));
    }

    [Fact]
    public void Rejects_implementation_referencing_host_or_infrastructure_projects()
    {
        var graph = GraphWith("RadPlan.Modules.Workspace", "RadPlan.Server");

        var violations = ModuleBoundaryRules.Evaluate(ModuleBoundaries.All, graph);

        Assert.Contains(violations, violation =>
            violation.StartsWith("RadPlan.Modules.Workspace -> RadPlan.Server:", StringComparison.Ordinal));
    }

    [Fact]
    public void Reports_missing_module_projects()
    {
        var graph = ModuleBoundaries.ExpectedGraph()
            .Where(pair => pair.Key != "RadPlan.Modules.Dose")
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

        var violations = ModuleBoundaryRules.Evaluate(ModuleBoundaries.All, graph);

        Assert.Contains("RadPlan.Modules.Dose: project not found", violations);
    }

    private static Dictionary<string, IReadOnlyList<string>> GraphWith(string project, params string[] extraReferences)
    {
        var graph = ModuleBoundaries.ExpectedGraph();
        graph[project] = graph[project].Concat(extraReferences).ToList();
        return graph;
    }
}
