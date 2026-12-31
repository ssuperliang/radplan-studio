namespace RadPlan.Persistence.Clinical;

public enum DependencyRecordingOutcome
{
    /// <summary>A new dependency edge was recorded.</summary>
    Recorded,

    /// <summary>An identical edge already existed with the same pinned revision (idempotent).</summary>
    AlreadyRecorded,

    /// <summary>The edge for this (dependent, kind, upstream object) was re-pinned to a newer upstream revision.</summary>
    Repinned,
}

public sealed record DependencyRecordingResult(
    DependencyRecordingOutcome Outcome,
    Guid DependencyId,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);

public sealed record InvalidationApplicationResult(
    Guid? TriggerRevisionId,
    int NewlyStaleCount,
    int RestoredCurrentCount,
    int Waves,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);
