namespace RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// Progress of a long-running connector operation (retrieve/store). State is a stable token
/// (<c>Running</c>, <c>Completed</c>, <c>Failed</c>, <c>Cancelled</c>). Counts and diagnostics
/// are PHI-free.
/// </summary>
public sealed record SourceOperationProgress(
    string OperationId,
    string State,
    long Total,
    long Completed,
    IReadOnlyList<SourceDiagnostic> Diagnostics);
