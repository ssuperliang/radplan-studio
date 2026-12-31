using System.ComponentModel.DataAnnotations;

namespace RadPlan.Server.Configuration;

/// <summary>
/// Server host settings bound from the <c>Server</c> configuration section.
/// Bound and validated at startup by <c>ValidateOnStart</c>.
/// </summary>
public sealed class ServerOptions
{
    public const string SectionName = "Server";

    [Required(AllowEmptyStrings = false)]
    [StringLength(128, MinimumLength = 1)]
    public string Name { get; set; } = "RadPlan.Server";

    [Url]
    public string? PublicBaseUrl { get; set; }

    [Required(AllowEmptyStrings = false)]
    [RegularExpression(@"^\d+\.\d+\.\d+$")]
    public string Version { get; set; } = "0.1.0";

    [Required(AllowEmptyStrings = false)]
    [RegularExpression(@"^\d+\.\d+\.\d+$")]
    public string MinimumClientVersion { get; set; } = "0.1.0";

    [Required(AllowEmptyStrings = false)]
    [RegularExpression(@"^\d+\.\d+\.\d+$")]
    public string MinimumServerVersion { get; set; } = "0.1.0";
}
