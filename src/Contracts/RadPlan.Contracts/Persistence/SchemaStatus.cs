namespace RadPlan.Contracts.Persistence;

/// <summary>
/// Persistence schema state reported by the server: which migrations are applied, whether the
/// database matches this server build, and actionable detail when it does not. When the database
/// carries migrations unknown to the server (a newer deployment) or is missing migrations
/// (pending upgrade), <see cref="Compatible"/> is <c>false</c> and startup/readiness fails closed.
/// </summary>
public sealed record SchemaStatus(
    string Provider,
    bool Configured,
    bool Reachable,
    bool Compatible,
    string CurrentVersion,
    string LatestVersion,
    string? CurrentMigration,
    string? LatestMigration,
    IReadOnlyList<string> AppliedMigrations,
    IReadOnlyList<string> PendingMigrations,
    IReadOnlyList<string> UnknownMigrations,
    string? Detail);
