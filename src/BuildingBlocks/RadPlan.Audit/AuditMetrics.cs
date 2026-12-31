using System.Diagnostics.Metrics;

namespace RadPlan.Audit;

/// <summary>
/// First-party audit metrics (T1.5.4): one meter with a stable documented instrument catalog
/// (docs/architecture/observability.md). Counters carry outcome tags only — no actor identities,
/// event actions or payload content.
/// </summary>
public static class AuditAuditMetrics
{
    public const string MeterName = "RadPlan.Audit";

    /// <summary>Full audit chain verification runs, by outcome (ok/error).</summary>
    public static readonly Counter<long> ChainVerifications =
        new Meter(MeterName).CreateCounter<long>(
            "radplan.audit.chain.verifications",
            unit: "{verification}",
            description: "Audit chain verification runs, by outcome (ok/error).");

    public static void RecordVerification(string outcome) =>
        ChainVerifications.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
}
