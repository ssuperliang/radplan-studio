namespace RadPlan.Persistence;

/// <summary>
/// Known schema-version contract for this server build. The database records its version in
/// <c>platform.schema_versions</c>; the server refuses to report compatible when the database is
/// ahead of the server build, older than the minimum supported version, or has pending/unknown
/// migrations. Update this catalog whenever a migration is added.
/// </summary>
public static class SchemaCatalog
{
    /// <summary>Version recorded by the initial platform/module schema migration (T1.3.1).</summary>
    public const string InitialVersion = "1.0.0";

    /// <summary>Semantic version of the schema expected by this server build (1.4.0 adds the audit trail).</summary>
    public const string CurrentVersion = "1.4.0";

    /// <summary>Oldest database schema version this server can operate against.</summary>
    public const string MinimumSupportedVersion = InitialVersion;

    /// <summary>EF migration id of the initial platform/module schema migration.</summary>
    public const string InitialMigrationId = "20261231020830_InitialPlatformSchema";

    private static readonly IReadOnlyDictionary<string, string> VersionByMigration =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [InitialMigrationId] = InitialVersion,
            ["20261231021240_AddArtifactMetadata"] = "1.1.0",
            ["20261231021541_AddUsersAndRoles"] = "1.2.0",
            ["20261231023144_AddUserScopes"] = "1.3.0",
            ["20261231061118_AddAuditEvents"] = "1.4.0",
        };

    /// <summary>Returns the schema version associated with a known migration id.</summary>
    public static bool TryGetVersionForMigration(string migrationId, out string version) =>
        VersionByMigration.TryGetValue(migrationId, out version!);
}
