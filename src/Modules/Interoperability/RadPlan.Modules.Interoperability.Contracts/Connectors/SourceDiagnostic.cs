namespace RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// One structured, actionable diagnostic produced by a source connector. Diagnostics are returned
/// with results (never as bare strings) so the import pipeline can branch on the stable
/// <see cref="Code"/> while <see cref="Message"/> carries human-readable detail. Messages must be
/// PHI-free: connectors log and report opaque identifiers or hashes only.
/// </summary>
public sealed record SourceDiagnostic(string Code, string Message)
{
    public override string ToString() => $"{Code}: {Message}";
}
