namespace RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// Liveness/readiness snapshot of a source connector. State is a stable token (<c>Ready</c>,
/// <c>Error</c>, <c>Offline</c>, <c>Unsupported</c>); <see cref="Detail"/> is a sanitized,
/// PHI-free human message.
/// </summary>
public sealed record SourceStatus(
    SourceKind Kind,
    string State,
    string? Detail,
    DateTimeOffset CheckedAt);
