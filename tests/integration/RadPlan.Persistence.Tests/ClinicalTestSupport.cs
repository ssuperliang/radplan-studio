using RadPlan.Persistence.Clinical;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// Shared clinical test helpers. Centralises the current plan content schema marker so every
/// approval-path test stays in lockstep with <see cref="HistoricalPlanRules"/> (review fix F4).
/// </summary>
public static class ClinicalTestSupport
{
    /// <summary>
    /// Provenance draft marking a revision as authored against the CURRENT plan content schema —
    /// required for direct approval (a revision without it, or with an outdated marker, is legacy
    /// and must be migrated first).
    /// </summary>
    public static RevisionProvenanceDraft SchemaMarker() =>
        new(ClinicalProvenanceEntryType.SchemaVersion, ExternalReference: HistoricalPlanRules.CurrentPlanContentSchemaVersion);
}
