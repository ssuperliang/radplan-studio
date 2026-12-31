using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace RadPlan.Audit;

/// <summary>
/// Audit-trail configuration (T1.5.3). Validated at startup: invalid configuration fails the host
/// instead of silently disabling the trail. Retention is configuration owned by operations — the
/// application never deletes audit rows; enforcement is an operations task.
/// </summary>
public sealed class AuditTrailOptions
{
    public const string SectionName = "Audit";

    /// <summary>Enable the audit trail. When false the host runs without audit endpoints (contract-only/dev hosts).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Maximum justification length accepted by <see cref="IAuditTrail.AppendAsync"/>.</summary>
    [Range(1, 512)]
    public int MaxJustificationLength { get; set; } = 512;

    /// <summary>
    /// Documented retention period in days (operations responsibility to enforce; informational
    /// only — the application never deletes audit rows).
    /// </summary>
    [Range(1, 36500)]
    public int RetentionDays { get; set; } = 3650;
}

/// <summary>Startup validation for <see cref="AuditTrailOptions"/> (fail closed).</summary>
public sealed class AuditTrailOptionsValidator : IValidateOptions<AuditTrailOptions>
{
    public ValidateOptionsResult Validate(string? name, AuditTrailOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var problems = new List<string>();

        if (options.MaxJustificationLength is < 1 or > 512)
        {
            problems.Add("Audit:MaxJustificationLength must be between 1 and 512.");
        }

        if (options.RetentionDays is < 1 or > 36500)
        {
            problems.Add("Audit:RetentionDays must be between 1 and 36500.");
        }

        return problems.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(string.Join(" ", problems));
    }
}
