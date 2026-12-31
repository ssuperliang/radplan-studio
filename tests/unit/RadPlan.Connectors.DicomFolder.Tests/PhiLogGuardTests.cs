using System.Text.RegularExpressions;
using Xunit;

namespace RadPlan.Connectors.DicomFolder.Tests;

/// <summary>
/// Regression guard: connector code must never write PHI (patient name, ID, birth date, sex,
/// issuer) into logs or structured-log message templates. The guard scans connector source files
/// for log-call lines and message-template string literals that reference PHI fields. PHI is
/// permitted only inside the parser's typed <c>DicomInstanceHeader</c> extraction (never logged).
/// The staged import pipeline (T2.2.4) is covered by the same guard: staging rules/services and
/// the import endpoints handle PHI (patient identifier/name/birth date/sex) and must log counts
/// and opaque GUIDs only.
/// </summary>
public sealed partial class PhiLogGuardTests
{
    private static readonly string[] PhiTokens =
    [
        "PatientName",
        "PatientID",
        "PatientId",
        "PatientBirthDate",
        "PatientSex",
        "PatientIdentifier",
        "IssuerOfPatientID",
        "IssuerOfPatientId",
    ];

    private static readonly string[] PipelineDirectories =
    [
        "src/BuildingBlocks/RadPlan.Persistence/Clinical/Staging",
        "apps/server/Import",
    ];

    [Fact]
    public void Connector_log_calls_and_templates_never_reference_phi_fields()
    {
        var violations = ScanDirectory(Path.Combine(FindRepositoryRoot(), "connectors"));
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Staged_import_pipeline_log_calls_and_templates_never_reference_phi_fields()
    {
        var root = FindRepositoryRoot();
        var violations = PipelineDirectories
            .Select(directory => Path.Combine(root, directory.Replace('/', Path.DirectorySeparatorChar)))
            .SelectMany(ScanDirectory)
            .ToList();
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    private static List<string> ScanDirectory(string directory)
    {
        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
        {
            var lineNumber = 0;
            foreach (var line in File.ReadLines(file))
            {
                lineNumber++;
                if (IsLogCall(line) && ContainsPhiToken(line))
                {
                    violations.Add($"{file}:{lineNumber}: log call references a PHI field");
                }

                foreach (var match in MessageTemplateLiterals().EnumerateMatches(line))
                {
                    var template = line.Substring(match.Index, match.Length);
                    if (ContainsPhiToken(template))
                    {
                        violations.Add($"{file}:{lineNumber}: log message template references a PHI field");
                    }
                }
            }
        }

        return violations;
    }

    private static bool IsLogCall(string line) =>
        line.Contains("LogInformation", StringComparison.Ordinal)
        || line.Contains("LogWarning", StringComparison.Ordinal)
        || line.Contains("LogError", StringComparison.Ordinal)
        || line.Contains("LogDebug", StringComparison.Ordinal)
        || line.Contains("LogTrace", StringComparison.Ordinal)
        || line.Contains("LogCritical", StringComparison.Ordinal)
        || line.Contains("LoggerMessage", StringComparison.Ordinal)
        || line.Contains("_logger", StringComparison.Ordinal);

    private static bool ContainsPhiToken(string text) =>
        PhiTokens.Any(token => text.Contains(token, StringComparison.Ordinal));

    /// <summary>Matches double-quoted string literals that contain a <c>{Name}</c> placeholder (log message templates).</summary>
    [GeneratedRegex("\"[^\"]*\\{[A-Za-z][A-Za-z0-9]*\\}[^\"]*\"", RegexOptions.Compiled)]
    private static partial Regex MessageTemplateLiterals();

    private static string FindRepositoryRoot()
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

        throw new InvalidOperationException("Could not locate RadPlanStudio.slnx.");
    }
}
