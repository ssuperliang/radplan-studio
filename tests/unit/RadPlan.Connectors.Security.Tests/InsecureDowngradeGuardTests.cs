using System.Text.RegularExpressions;
using RadPlan.Connectors.CustomApi;
using RadPlan.Modules.Interoperability.Contracts.Connectors;
using Xunit;

namespace RadPlan.Connectors.Security.Tests;

/// <summary>
/// Static security guard (TPS-FR-145): connector and composition-root source must never disable
/// TLS certificate validation, and HTTPS enforcement must not be removable by configuration
/// defaults. A silent insecure downgrade is a clinical-safety and regulatory failure.
/// </summary>
public sealed partial class InsecureDowngradeGuardTests
{
    [GeneratedRegex("DangerousAcceptAnyServerCertificateValidator|ServerCertificateCustomValidationCallback|RemoteCertificateValidationCallback|CheckCertificateRevocationList\\s*=\\s*false|SslPolicyErrors\\s*==\\s*SslPolicyErrors\\.None", RegexOptions.Compiled)]
    private static partial Regex DangerousPatterns();

    private static readonly string[] GuardedDirectories =
    [
        "connectors",
        "apps/server/Interoperability",
        "apps/server/Import",
    ];

    [Fact]
    public void Connector_sources_never_disable_certificate_validation()
    {
        var root = FindRepositoryRoot();
        var violations = GuardedDirectories
            .Select(directory => Path.Combine(root, directory.Replace('/', Path.DirectorySeparatorChar)))
            .SelectMany(ScanDirectory)
            .ToList();

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Adapters_reject_plaintext_endpoints_unless_explicitly_opted_in()
    {
        var client = new HttpClient(new HttpClientHandler());

        // custom-api: http refuses at construction time (before any transfer).
        Assert.Throws<ConnectorConfigurationException>(() => new CustomApiSourceConnector(
            new CustomApiConnectorOptions { BaseUrl = "http://rhis.example/api/v1" }, client));
        Assert.Throws<ConnectorConfigurationException>(() => new CustomApiSourceConnector(
            new CustomApiConnectorOptions { BaseUrl = "gopher://rhis.example" }, client));

        // The explicit opt-in is possible (documented escape hatch for isolated lab networks) but
        // is never the default.
        var optedIn = new CustomApiSourceConnector(
            new CustomApiConnectorOptions { BaseUrl = "http://rhis.example/api/v1", AllowInsecureHttp = true }, client);
        Assert.Equal(SourceKind.CustomApi, optedIn.Kind);
    }

    private static List<string> ScanDirectory(string directory)
    {
        var violations = new List<string>();
        if (!Directory.Exists(directory))
        {
            return violations;
        }

        foreach (var file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
        {
            var lineNumber = 0;
            foreach (var line in File.ReadLines(file))
            {
                lineNumber++;
                if (DangerousPatterns().IsMatch(line))
                {
                    violations.Add($"{file}:{lineNumber}: disables or bypasses TLS certificate validation");
                }
            }
        }

        return violations;
    }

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
