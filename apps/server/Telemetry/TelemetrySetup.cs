using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace RadPlan.Server.Telemetry;

/// <summary>
/// Registers the OpenTelemetry pipeline (ADR-009 / T1.5.2): ASP.NET Core and HttpClient
/// instrumentation, the first-party <see cref="RadPlanTelemetry"/> activity source and meter, the
/// audit and artifact meters (T1.5.4), the service resource identity, an opt-in OTLP exporter and
/// the optional Prometheus exporter behind the /metrics scrape endpoint (T1.5.4). No collector or
/// external process is required locally or in CI; tests attach their own
/// <see cref="System.Diagnostics.ActivityListener"/> and metric listeners without configuration.
/// </summary>
public static class TelemetrySetup
{
    /// <summary>First-party meters included in the exported metric set (documented catalog).</summary>
    public static readonly IReadOnlyList<string> MeterNames =
    [
        RadPlanTelemetry.MeterName,
        "RadPlan.Artifacts",
        "RadPlan.Audit",
    ];

    public static IServiceCollection AddRadPlanTelemetry(this IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<TelemetryOptions>()
            .Bind(configuration.GetSection(TelemetryOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<TelemetryOptions>, TelemetryOptionsValidator>();

        // Review fix: the pipeline is configured from IOptions<TelemetryOptions> resolved from the
        // service provider when the OpenTelemetry providers are built (host start, after
        // ValidateOnStart has validated the same options instance). The previous registration-time
        // snapshot of IConfiguration could drift from the validated options (double-read); there
        // is now exactly one options source. Only the resource identity (Server:Name/Version) is
        // still read from IConfiguration directly — it is not part of TelemetryOptions.
        var serviceName = configuration["Server:Name"];
        var serviceVersion = configuration["Server:Version"];

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(
                    serviceName: string.IsNullOrWhiteSpace(serviceName) ? "RadPlan.Server" : serviceName,
                    serviceVersion: string.IsNullOrWhiteSpace(serviceVersion) ? null : serviceVersion))
            .WithTracing((serviceProvider, tracing) =>
            {
                var options = serviceProvider.GetRequiredService<IOptions<TelemetryOptions>>().Value;
                if (!options.TracesEnabled)
                {
                    return;
                }

                if (options.AspNetCoreInstrumentation)
                {
                    tracing.AddAspNetCoreInstrumentation();
                }

                if (options.HttpClientInstrumentation)
                {
                    tracing.AddHttpClientInstrumentation();
                }

                tracing.AddSource(RadPlanTelemetry.ActivitySourceName);

                if (options.Otlp.Enabled)
                {
                    tracing.AddOtlpExporter(exporter => ConfigureOtlp(options.Otlp, exporter));
                }
            })
            .WithMetrics((serviceProvider, metrics) =>
            {
                var options = serviceProvider.GetRequiredService<IOptions<TelemetryOptions>>().Value;
                if (!options.MetricsEnabled)
                {
                    return;
                }

                if (options.AspNetCoreInstrumentation)
                {
                    metrics.AddAspNetCoreInstrumentation();
                }

                if (options.HttpClientInstrumentation)
                {
                    metrics.AddHttpClientInstrumentation();
                }

                foreach (var meterName in MeterNames)
                {
                    metrics.AddMeter(meterName);
                }

                if (options.Otlp.Enabled)
                {
                    metrics.AddOtlpExporter(exporter => ConfigureOtlp(options.Otlp, exporter));
                }

                // Prometheus scrape endpoint (T1.5.4): serves /metrics with the collected metrics
                // (counters, histograms, observable gauges). Opt-out via Telemetry:Prometheus:
                // Enabled; Program.cs maps the endpoint.
                if (options.Prometheus.Enabled)
                {
                    metrics.AddPrometheusExporter();
                }
            });

        return services;
    }

    private static void ConfigureOtlp(TelemetryOtlpOptions options, OtlpExporterOptions exporter)
    {
        exporter.Endpoint = new Uri(options.Endpoint);
        exporter.Protocol = string.Equals(options.Protocol, "http/protobuf", StringComparison.OrdinalIgnoreCase)
            ? OtlpExportProtocol.HttpProtobuf
            : OtlpExportProtocol.Grpc;
        exporter.TimeoutMilliseconds = options.TimeoutSeconds * 1000;
    }
}
