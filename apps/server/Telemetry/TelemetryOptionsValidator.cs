using Microsoft.Extensions.Options;

namespace RadPlan.Server.Telemetry;

/// <summary>
/// Validates <see cref="TelemetryOptions"/> at startup (fail closed): OTLP export enabled without a
/// valid absolute endpoint, an unsupported protocol or an out-of-range timeout prevents the host
/// from starting instead of silently discarding telemetry.
/// </summary>
public sealed class TelemetryOptionsValidator : IValidateOptions<TelemetryOptions>
{
    public ValidateOptionsResult Validate(string? name, TelemetryOptions options)
    {
        var problems = new List<string>();

        if (options.Otlp.Enabled)
        {
            if (string.IsNullOrWhiteSpace(options.Otlp.Endpoint))
            {
                problems.Add("Telemetry:Otlp:Endpoint is required when Telemetry:Otlp:Enabled is true.");
            }
            else if (!Uri.TryCreate(options.Otlp.Endpoint, UriKind.Absolute, out var endpoint) ||
                     (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
            {
                problems.Add($"Telemetry:Otlp:Endpoint '{options.Otlp.Endpoint}' must be an absolute HTTP(S) URI.");
            }

            if (!string.Equals(options.Otlp.Protocol, "grpc", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(options.Otlp.Protocol, "http/protobuf", StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"Telemetry:Otlp:Protocol '{options.Otlp.Protocol}' must be 'grpc' or 'http/protobuf'.");
            }

            if (options.Otlp.TimeoutSeconds is < 1 or > 300)
            {
                problems.Add("Telemetry:Otlp:TimeoutSeconds must be between 1 and 300.");
            }

            if (!options.TracesEnabled && !options.MetricsEnabled)
            {
                problems.Add("Telemetry:Otlp:Enabled requires TracesEnabled or MetricsEnabled; there is nothing to export.");
            }
        }

        return problems.Count > 0 ? ValidateOptionsResult.Fail(problems) : ValidateOptionsResult.Success;
    }
}
