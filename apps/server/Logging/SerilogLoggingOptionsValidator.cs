using Microsoft.Extensions.Options;
using Serilog.Events;

namespace RadPlan.Server.Logging;

/// <summary>
/// Validates <see cref="SerilogLoggingOptions"/> at startup (fail closed): unknown levels,
/// invalid overrides, a file sink without a path and a configuration with no sink at all
/// prevent the host from starting instead of silently degrading diagnostics.
/// </summary>
public sealed class SerilogLoggingOptionsValidator : IValidateOptions<SerilogLoggingOptions>
{
    public ValidateOptionsResult Validate(string? name, SerilogLoggingOptions options)
    {
        var problems = new List<string>();

        if (string.IsNullOrWhiteSpace(options.MinimumLevel) ||
            !Enum.TryParse<LogEventLevel>(options.MinimumLevel, ignoreCase: true, out _))
        {
            problems.Add($"Serilog:MinimumLevel '{options.MinimumLevel}' is not a valid log level.");
        }

        foreach (var (source, level) in options.MinimumLevelOverrides)
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                problems.Add("Serilog:MinimumLevelOverrides contains an empty source name.");
            }

            if (!Enum.TryParse<LogEventLevel>(level, ignoreCase: true, out _))
            {
                problems.Add($"Serilog:MinimumLevelOverrides['{source}'] value '{level}' is not a valid log level.");
            }
        }

        if (options.FileEnabled && string.IsNullOrWhiteSpace(options.FilePath))
        {
            problems.Add("Serilog:File must be disabled or Serilog:FilePath must be set when the file sink is enabled.");
        }

        if (options.FileEnabled && options.FileRetainedFileCountLimit < 0)
        {
            problems.Add("Serilog:FileRetainedFileCountLimit must not be negative.");
        }

        if (!options.ConsoleEnabled && !options.FileEnabled)
        {
            problems.Add("At least one sink must be enabled (Serilog:Console.Enabled or Serilog:File.Enabled); a configuration with no sink silently discards diagnostics.");
        }

        return problems.Count > 0 ? ValidateOptionsResult.Fail(problems) : ValidateOptionsResult.Success;
    }
}
