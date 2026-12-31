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
/// service resource identity and an opt-in OTLP exporter. No collector or external process is
/// required locally or in CI; tests attach their own <see cref="System.Diagnostics.ActivityListener"/>
/// and <c>MetricCollector</c> instances without configuration.
/// </summary>
public static class TelemetrySetup
{
    public static IServiceCollection AddRadPlanTelemetry(this IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<TelemetryOptions>()
            .Bind(configuration.GetSection(TelemetryOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<TelemetryOptions>, TelemetryOptionsValidator>();

        // The pipeline configuration is captured at registration time from the same configuration
        // source the validated options use; option validation still runs at startup fail-closed.
        var options = configuration.GetSection(TelemetryOptions.SectionName).Get<TelemetryOptions>() ?? new TelemetryOptions();

        var serviceName = configuration["Server:Name"];
        var serviceVersion = configuration["Server:Version"];

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(
                    serviceName: string.IsNullOrWhiteSpace(serviceName) ? "RadPlan.Server" : serviceName,
                    serviceVersion: string.IsNullOrWhiteSpace(serviceVersion) ? null : serviceVersion))
            .WithTracing(tracing =>
            {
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
            .WithMetrics(metrics =>
            {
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

                metrics.AddMeter(RadPlanTelemetry.MeterName);

                if (options.Otlp.Enabled)
                {
                    metrics.AddOtlpExporter(exporter => ConfigureOtlp(options.Otlp, exporter));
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
