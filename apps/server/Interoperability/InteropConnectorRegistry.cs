namespace RadPlan.Server.Interoperability;

using Microsoft.Extensions.Options;
using RadPlan.Connectors.CustomApi;
using RadPlan.Connectors.DicomFolder;
using RadPlan.Connectors.DicomWeb;
using RadPlan.Connectors.Dimse;
using RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// Composition-root registry wiring configured interoperability sources behind the unified
/// <see cref="ISourceConnector"/> port (ADR-012 rule 4, F2.3 T2.3.3). Sources come from
/// configuration (<c>Interop:Sources</c>): kind, label and connector options. Secrets are
/// supplied by configuration at runtime — never logged. At construction every adapter's
/// provenance is validated against the SDK contract (major-version compatibility, T2.3.1); an
/// incompatible adapter refuses to wire and the source stays unavailable.
/// </summary>
public sealed class InteropConnectorRegistry
{
    /// <summary>One configured source from <c>Interop:Sources</c>.</summary>
    public sealed class ConfiguredSource
    {
        public string Kind { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public string? BaseUrl { get; set; }
        public string? RootPath { get; set; }
        public string? RemoteHost { get; set; }
        public int RemotePort { get; set; }
        public string? RemoteAeTitle { get; set; }
        public string? CallingAeTitle { get; set; }
        public string? BearerToken { get; set; }
        public string? BasicUserName { get; set; }
        public string? BasicPassword { get; set; }
        public string? ApiKeyHeaderName { get; set; }
        public string? ApiKeyHeaderValue { get; set; }
        public bool AllowInsecureHttp { get; set; }
        public bool Pinned { get; set; }
    }

    public sealed record RegisteredSource(ConfiguredSource Config, ISourceConnector Connector, string Diagnostics);

    private readonly IReadOnlyDictionary<string, RegisteredSource> _sources;

    public InteropConnectorRegistry(IOptions<List<ConfiguredSource>> sources, IHttpClientFactory httpClientFactory, ILogger<InteropConnectorRegistry> logger)
    {
        var map = new Dictionary<string, RegisteredSource>(StringComparer.OrdinalIgnoreCase);
        foreach (var config in sources.Value ?? [])
        {
            if (string.IsNullOrWhiteSpace(config.Kind) || string.IsNullOrWhiteSpace(config.Label))
            {
                logger.LogWarning("Interop source configuration skipped: kind and label are required.");
                continue;
            }

            try
            {
                var connector = BuildConnector(config, httpClientFactory);
                // SDK conformance pre-wiring: incompatible adapters never enter the registry.
                var diagnostics = new List<ConnectorSdkDiagnostic>();
                var capabilities = connector.GetCapabilitiesAsync().GetAwaiter().GetResult();
                diagnostics.AddRange(ConnectorSdkConformance.ValidateProvenance(capabilities.Provenance, connector.Kind));
                diagnostics.AddRange(ConnectorSdkConformance.ValidateCapabilities(capabilities));
                if (diagnostics.Any(d => d.Severity == ConnectorSdkDiagnosticSeverity.Error))
                {
                    logger.LogError(
                        "Interop source {Label} ({Kind}) failed SDK conformance: {Diagnostics}",
                        config.Label, config.Kind, string.Join("; ", diagnostics));
                    continue;
                }

                map[Key(config.Kind, config.Label)] = new RegisteredSource(config, connector, string.Join("; ", diagnostics.Select(d => d.ToString())));
                logger.LogInformation(
                    "Wired interoperability source {Label} ({Kind}) with SDK {SdkVersion}",
                    config.Label, config.Kind, capabilities.SdkVersion);
            }
            catch (Exception exception)
            {
                logger.LogError(
                    "Interop source {Label} ({Kind}) could not be wired: {ExceptionType}",
                    config.Label, config.Kind, exception.GetType().Name);
            }
        }

        _sources = map;
    }

    public static string Key(string kind, string label) => $"{kind.Trim().ToLowerInvariant()}:{label.Trim()}";

    /// <summary>Resolves a configured source connector; null when not wired.</summary>
    public RegisteredSource? TryResolve(string kind, string label) =>
        _sources.TryGetValue(Key(kind, label), out var source) ? source : null;

    /// <summary>All wired sources (PHI-free; labels and kinds only).</summary>
    public IReadOnlyCollection<RegisteredSource> Sources => _sources.Values.ToList();

    private static ISourceConnector BuildConnector(ConfiguredSource config, IHttpClientFactory httpClientFactory)
    {
        var kind = config.Kind.Trim().ToLowerInvariant();
        return kind switch
        {
            "folder" => new FolderSourceConnector(new DicomFolderOptions
            {
                RootPath = config.RootPath ?? throw new ConnectorConfigurationException(
                    $"Interop folder source {config.Label} requires a rootPath."),
            }),
            "dimse" => new DimseSourceConnector(new DimseConnectorOptions
            {
                RemoteHost = config.RemoteHost ?? string.Empty,
                RemotePort = config.RemotePort,
                RemoteAeTitle = config.RemoteAeTitle ?? string.Empty,
                CallingAeTitle = config.CallingAeTitle ?? "RADPLAN",
            }),
            "dicomweb" => new DicomWebSourceConnector(
                new DicomWebConnectorOptions
                {
                    BaseUrl = config.BaseUrl ?? string.Empty,
                    BearerToken = config.BearerToken ?? string.Empty,
                    BasicUserName = config.BasicUserName ?? string.Empty,
                    BasicPassword = config.BasicPassword ?? string.Empty,
                },
                httpClientFactory.CreateClient("InteropSource")),
            "custom-api" => new CustomApiSourceConnector(
                new CustomApiConnectorOptions
                {
                    BaseUrl = config.BaseUrl ?? string.Empty,
                    BearerToken = config.BearerToken ?? string.Empty,
                    BasicUserName = config.BasicUserName ?? string.Empty,
                    BasicPassword = config.BasicPassword ?? string.Empty,
                    ApiKeyHeaderName = config.ApiKeyHeaderName ?? string.Empty,
                    ApiKeyHeaderValue = config.ApiKeyHeaderValue ?? string.Empty,
                    AllowInsecureHttp = config.AllowInsecureHttp,
                },
                httpClientFactory.CreateClient("InteropSource")),
            _ => throw new ConnectorConfigurationException(
                $"Unknown interoperability source kind '{config.Kind}'."),
        };
    }
}
