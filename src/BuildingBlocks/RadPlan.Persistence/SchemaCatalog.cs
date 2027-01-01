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

    /// <summary>Semantic version of the schema expected by this server build (1.15.0 adds the durable workspace command journal).</summary>
    public const string CurrentVersion = "1.15.0";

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
            [ClinicalIdentityMigrationId] = "1.5.0",
            [ClinicalObjectGraphMigrationId] = "1.6.0",
            [ClinicalRevisionsMigrationId] = "1.7.0",
            [RevisionDependenciesMigrationId] = "1.8.0",
            [ClinicalEditLeasesMigrationId] = "1.9.0",
            [ImportStagingMigrationId] = "1.10.0",
            [ConnectorCapabilityProfilesMigrationId] = "1.11.0",
            [OutboundTransferJournalMigrationId] = "1.12.0",
            [WorkspaceSnapshotsMigrationId] = "1.13.0",
            [WorkspaceSnapshotContextSchemaMigrationId] = "1.14.0",
            [WorkspaceCommandJournalMigrationId] = "1.15.0",
        };

    /// <summary>EF migration id of the patient/course identity migration (F2.1 T2.1.1).</summary>
    public const string ClinicalIdentityMigrationId = "20261231100829_AddPatientIdentityAndCourses";

    /// <summary>EF migration id of the typed object/reference graph migration (F2.1 T2.1.2).</summary>
    public const string ClinicalObjectGraphMigrationId = "20261231101330_AddClinicalObjectGraph";

    /// <summary>EF migration id of the immutable clinical revisions migration (F2.1 T2.1.3).</summary>
    public const string ClinicalRevisionsMigrationId = "20261231101957_AddClinicalRevisions";

    /// <summary>EF migration id of the dependency invalidation migration (F2.1 T2.1.4).</summary>
    public const string RevisionDependenciesMigrationId = "20261231102305_AddRevisionDependencies";

    /// <summary>EF migration id of the clinical edit leases migration (F2.1 T2.1.5).</summary>
    public const string ClinicalEditLeasesMigrationId = "20261231103640_AddClinicalEditLeases";

    /// <summary>EF migration id of the staged import pipeline migration (F2.2 T2.2.4).</summary>
    public const string ImportStagingMigrationId = "20261231134024_AddImportStaging";

    /// <summary>EF migration id of the interoperability capability profiles migration (F2.3 T2.3.3).</summary>
    public const string ConnectorCapabilityProfilesMigrationId = "20270101000604_AddConnectorCapabilityProfiles";

    /// <summary>EF migration id of the outbound transfer journal migration (F2.3 T2.3.4).</summary>
    public const string OutboundTransferJournalMigrationId = "20270101001732_AddOutboundTransferJournal";

    /// <summary>EF migration id of the workspace navigation snapshots migration (F2.4 T2.4.5).</summary>
    public const string WorkspaceSnapshotsMigrationId = "20270101054145_AddWorkspaceSnapshots";

    /// <summary>EF migration id of the workspace snapshot context envelope migration (F2.5 T2.5.1).</summary>
    public const string WorkspaceSnapshotContextSchemaMigrationId = "20270101070822_AddWorkspaceSnapshotContextSchema";

    /// <summary>EF migration id of the workspace command journal migration (F2.5 T2.5.2).</summary>
    public const string WorkspaceCommandJournalMigrationId = "20270101071913_AddWorkspaceCommandJournal";

    /// <summary>Returns the schema version associated with a known migration id.</summary>
    public static bool TryGetVersionForMigration(string migrationId, out string version) =>
        VersionByMigration.TryGetValue(migrationId, out version!);
}
