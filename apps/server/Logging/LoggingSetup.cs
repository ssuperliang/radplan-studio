using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using RadPlan.Server.Configuration;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace RadPlan.Server.Logging;

/// <summary>
/// Builds the Serilog pipeline from validated <see cref="SerilogLoggingOptions"/> (ADR-009 / T1.5.1):
/// structured JSON output, service-identity and trace correlation enrichers, pipeline-level PHI/secret
/// redaction and the configured sinks. Any additional <see cref="ILogEventSink"/> registered in the
/// service collection (tests, deployments) also receives every event.
/// </summary>
public static class LoggingSetup
{
    public static LoggerConfiguration Configure(
        LoggerConfiguration configuration,
        IOptions<SerilogLoggingOptions> loggingOptions,
        IOptions<ServerOptions> serverOptions,
        IHostEnvironment environment,
        IServiceProvider services)
    {
        var options = loggingOptions.Value;
        var server = serverOptions.Value;

        if (Enum.TryParse<LogEventLevel>(options.MinimumLevel, ignoreCase: true, out var minimumLevel))
        {
            configuration.MinimumLevel.Is(minimumLevel);
        }

        foreach (var (source, level) in options.MinimumLevelOverrides)
        {
            if (Enum.TryParse<LogEventLevel>(level, ignoreCase: true, out var overrideLevel))
            {
                configuration.MinimumLevel.Override(source, overrideLevel);
            }
        }

        configuration
            .Enrich.With(new ServiceIdentityEnricher(
                string.IsNullOrWhiteSpace(server.Name) ? "RadPlan.Server" : server.Name,
                string.IsNullOrWhiteSpace(server.Version) ? "unknown" : server.Version,
                environment.EnvironmentName))
            .Enrich.With(new TraceIdEnricher())
            .Enrich.With(new PhiRedactionEnricher());

        if (options.ConsoleEnabled)
        {
            configuration.WriteTo.Console(new CompactJsonFormatter());
        }

        if (options.FileEnabled)
        {
            var rolling = options.FileRetainedFileCountLimit > 0;
            configuration.WriteTo.File(
                new CompactJsonFormatter(),
                options.FilePath,
                rollingInterval: rolling ? RollingInterval.Day : RollingInterval.Infinite,
                retainedFileCountLimit: rolling ? options.FileRetainedFileCountLimit : null);
        }

        foreach (var sink in services.GetServices<ILogEventSink>())
        {
            configuration.WriteTo.Sink(sink);
        }

        return configuration;
    }
}
