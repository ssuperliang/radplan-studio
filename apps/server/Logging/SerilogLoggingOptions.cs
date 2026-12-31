using System.ComponentModel.DataAnnotations;

namespace RadPlan.Server.Logging;

/// <summary>
/// Fail-closed configuration for the structured logging pipeline (ADR-009 / T1.5.1).
/// Bound from the <c>Serilog</c> configuration section and validated at startup: an invalid
/// level, an enabled file sink without a path, or a configuration with no sink at all must
/// prevent startup instead of silently degrading diagnostics.
/// </summary>
public sealed class SerilogLoggingOptions
{
    public const string SectionName = "Serilog";

    /// <summary>Default minimum level for all components (Information by default).</summary>
    [Required]
    public string MinimumLevel { get; set; } = "Information";

    /// <summary>Per-source minimum-level overrides, e.g. <c>Microsoft.AspNetCore: Warning</c>.</summary>
    public Dictionary<string, string> MinimumLevelOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Structured JSON console sink (the default and only sink enabled out of the box).</summary>
    public bool ConsoleEnabled { get; set; } = true;

    /// <summary>Optional rolling JSON file sink for deployments that collect local files. Off by default.</summary>
    public bool FileEnabled { get; set; }

    /// <summary>File path for the optional file sink; required when <see cref="FileEnabled"/> is true.</summary>
    public string FilePath { get; set; } = string.Empty;

    /// <summary>Retained file count for the rolling file sink (0 keeps every file).</summary>
    public int FileRetainedFileCountLimit { get; set; } = 31;
}
