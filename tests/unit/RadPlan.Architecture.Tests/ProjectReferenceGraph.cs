using System.Xml.Linq;

namespace RadPlan.Architecture.Tests;

/// <summary>Loads the repository's .csproj ProjectReference graph keyed by project (assembly) name.</summary>
internal static class ProjectReferenceGraph
{
    /// <summary>Walks up from the test output directory to the directory containing the solution file.</summary>
    public static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "RadPlanStudio.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            $"Could not locate RadPlanStudio.slnx above '{AppContext.BaseDirectory}'.");
    }

    /// <summary>Reads every .csproj outside build output and maps project name to referenced project names.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Load(string repositoryRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);

        var graph = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        foreach (var projectFile in Directory.EnumerateFiles(repositoryRoot, "*.csproj", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(repositoryRoot, projectFile);
            var segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (segments.Contains("bin", StringComparer.OrdinalIgnoreCase) ||
                segments.Contains("obj", StringComparer.OrdinalIgnoreCase) ||
                segments.Contains("node_modules", StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var projectName = Path.GetFileNameWithoutExtension(projectFile);
            var references = XDocument.Load(projectFile)
                .Descendants()
                .Where(element => element.Name.LocalName == "ProjectReference")
                .Select(element => (string?)element.Attribute("Include"))
                .Where(include => !string.IsNullOrWhiteSpace(include))
                .Select(include => Path.GetFileNameWithoutExtension(include!.Replace('\\', '/')))
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();

            if (!graph.TryAdd(projectName, references))
            {
                throw new InvalidOperationException($"Duplicate project name '{projectName}' in repository.");
            }
        }

        return graph;
    }
}
