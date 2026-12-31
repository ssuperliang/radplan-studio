using System.Diagnostics.Metrics;

namespace RadPlan.Artifacts;

/// <summary>
/// First-party artifact metrics (T1.5.4): one meter with a stable documented instrument catalog
/// (docs/architecture/observability.md). Counters carry outcome/reason tags only — no artifact
/// content or patient identifiers.
/// </summary>
public static class ArtifactMetrics
{
    public const string MeterName = "RadPlan.Artifacts";

    /// <summary>Stored artifacts quarantined after failed integrity verification, by reason.</summary>
    public static readonly Counter<long> Quarantined =
        new Meter(MeterName).CreateCounter<long>(
            "radplan.artifacts.quarantined",
            unit: "{artifact}",
            description: "Artifacts quarantined after failed integrity verification, by reason.");

    public const string ReasonIntegrity = "integrity";

    public static void RecordQuarantine(string reason) =>
        Quarantined.Add(1, new KeyValuePair<string, object?>("reason", reason));
}
