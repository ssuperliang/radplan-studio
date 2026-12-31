namespace RadPlan.Server.Telemetry;

/// <summary>
/// Fail-closed configuration for OpenTelemetry traces/metrics (ADR-009 / T1.5.2). OTLP export is
/// opt-in: when enabled it requires an absolute HTTP(S) endpoint, a supported protocol and a sane
/// timeout, and invalid configuration fails startup instead of silently dropping telemetry.
/// </summary>
public sealed class TelemetryOptions
{
    public const string SectionName = "Telemetry";

    /// <summary>Emit distributed traces (ASP.NET Core + HttpClient + <see cref="RadPlanTelemetry.ActivitySourceName"/>).</summary>
    public bool TracesEnabled { get; set; } = true;

    /// <summary>Emit metrics (ASP.NET Core request duration + <see cref="RadPlanTelemetry.MeterName"/>).</summary>
    public bool MetricsEnabled { get; set; } = true;

    /// <summary>ASP.NET Core hosting instrumentation (request duration metric, server spans).</summary>
    public bool AspNetCoreInstrumentation { get; set; } = true;

    /// <summary>HttpClient instrumentation (outbound dependency spans).</summary>
    public bool HttpClientInstrumentation { get; set; } = true;

    /// <summary>OTLP exporter settings. Disabled by default; no collector is required locally or in CI.</summary>
    public TelemetryOtlpOptions Otlp { get; set; } = new();

    /// <summary>Prometheus scrape endpoint (/metrics) settings (T1.5.4). On by default so operations can scrape aggregates; the payload carries no PHI.</summary>
    public TelemetryPrometheusOptions Prometheus { get; set; } = new();
}

public sealed class TelemetryOtlpOptions
{
    /// <summary>Enable OTLP export for traces and metrics.</summary>
    public bool Enabled { get; set; }

    /// <summary>Absolute OTLP endpoint (http/https), e.g. http://collector:4317.</summary>
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>OTLP protocol: <c>grpc</c> (default) or <c>http/protobuf</c>.</summary>
    public string Protocol { get; set; } = "grpc";

    /// <summary>Export timeout in seconds (1–300).</summary>
    public int TimeoutSeconds { get; set; } = 10;
}

public sealed class TelemetryPrometheusOptions
{
    /// <summary>Serve the /metrics Prometheus scrape endpoint.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Require an authenticated principal for the /metrics scrape endpoint. Default
    /// <c>false</c> (anonymous, like the health probes: the payload carries aggregate counters
    /// only — never PHI — and is guarded at the network boundary). Set to <c>true</c> in
    /// deployments that cannot restrict /metrics at the network layer: the endpoint then drops its
    /// anonymous opt-out and the host's authenticated-by-default fallback policy applies.
    /// </summary>
    public bool RequireAuthentication { get; set; }
}
