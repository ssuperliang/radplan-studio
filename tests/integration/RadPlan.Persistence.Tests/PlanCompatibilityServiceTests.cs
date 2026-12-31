using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Contracts.Errors;
using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// PostgreSQL integration tests for the historical plan compatibility adapters (F2.1 T2.1.6):
/// the red line "a legacy plan must never silently change clinical meaning" — legacy revisions
/// are read-only, migration produces a NEW revision while the original stays byte-identical, and
/// unsupported features are reported explicitly and block approval. Skips when
/// <c>RADPLAN_TEST_POSTGRES</c> is not configured (CI always sets it).
/// </summary>
public sealed class PlanCompatibilityServiceTests
{
    private static readonly ClinicalActor Author = new("author@example.org", justification: "authoring");

    public const string ContentHashV1 = "1111111111111111111111111111111111111111111111111111111111111111";
    public const string ContentHashV2 = "2222222222222222222222222222222222222222222222222222222222222222";

    [Fact]
    public async Task A_seeded_revision_without_marker_is_reported_legacy_and_read_only()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var compatibility = provider.GetRequiredService<PlanCompatibilityService>();
        var (_, revisionId, _) = await CreateLegacyRevisionAsync(provider);

        var report = await compatibility.DescribeRevisionAsync(revisionId);

        Assert.True(report.IsLegacy);
        Assert.True(report.ReadOnly);
        Assert.Null(report.ContentSchemaVersion);
        Assert.Empty(report.UnsupportedFeatures);
    }

    [Fact]
    public async Task Migration_creates_a_new_revision_and_the_legacy_original_stays_untouched()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var compatibility = provider.GetRequiredService<PlanCompatibilityService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();
        var (_, sourceId, sourceToken) = await CreateLegacyRevisionAsync(provider);
        var sourceBefore = await revisions.GetRevisionAsync(sourceId);

        var migrated = await compatibility.MigrateLegacyPlanAsync(
            Author, sourceId, ContentHashV2, unsupportedFeatures: [], justification: "upgrade");

        Assert.Equal(PlanMigrationOutcome.Migrated, migrated.Outcome);
        Assert.Equal(2, migrated.RevisionNo);
        Assert.NotEqual(sourceToken, migrated.RevisionToken);
        Assert.Equal($"2:{ContentHashV2[..16]}", migrated.RevisionToken);

        // The migrated draft carries the current schema marker (non-legacy) and the full manifest.
        var report = await compatibility.DescribeRevisionAsync(migrated.RevisionId);
        Assert.False(report.IsLegacy);
        Assert.False(report.ReadOnly);
        Assert.Equal(HistoricalPlanRules.CurrentPlanContentSchemaVersion, report.ContentSchemaVersion);
        Assert.Empty(report.UnsupportedFeatures);

        // The legacy original is byte-identical: same status, hash, token, manifest hash.
        var sourceAfter = await revisions.GetRevisionAsync(sourceId);
        Assert.Equal(sourceBefore.Status, sourceAfter.Status);
        Assert.Equal(sourceBefore.ContentHash, sourceAfter.ContentHash);
        Assert.Equal(sourceBefore.RevisionToken, sourceAfter.RevisionToken);
        Assert.Equal(sourceBefore.ProvenanceManifestHash, sourceAfter.ProvenanceManifestHash);

        // The migration manifest records the source reference and the schema marker.
        var migratedSnapshot = await revisions.GetRevisionAsync(migrated.RevisionId);
        Assert.Contains(migratedSnapshot.Provenance, entry =>
            entry.EntryType == ClinicalProvenanceEntryType.ClinicalRevision && entry.ReferencedRevisionId == sourceId);
        Assert.Contains(migratedSnapshot.Provenance, entry =>
            entry.EntryType == ClinicalProvenanceEntryType.SchemaVersion && entry.ExternalReference == HistoricalPlanRules.CurrentPlanContentSchemaVersion);
    }

    [Fact]
    public async Task Unsupported_features_are_recorded_in_the_manifest_and_block_approval()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var compatibility = provider.GetRequiredService<PlanCompatibilityService>();
        var revisions = provider.GetRequiredService<ClinicalRevisionService>();
        var (_, sourceId, _) = await CreateLegacyRevisionAsync(provider);

        var migrated = await compatibility.MigrateLegacyPlanAsync(
            Author,
            sourceId,
            ContentHashV2,
            [new UnsupportedFeatureReport("mlc.dynamics", "legacy beam model cannot be expressed exactly")]);

        // Structured diagnostics + API-visible manifest entries — never silently dropped.
        Assert.Contains(migrated.Diagnostics, diagnostic => diagnostic.Code == "clinical_compatibility.unsupported_features_recorded");
        var report = await compatibility.DescribeRevisionAsync(migrated.RevisionId);
        var feature = Assert.Single(report.UnsupportedFeatures);
        Assert.Equal("mlc.dynamics", feature.FeatureCode);
        Assert.Equal("legacy beam model cannot be expressed exactly", feature.Detail);

        // Approval is refused while the report is pending, with every pending feature named.
        var refused = await Record.ExceptionAsync(() => revisions.ApproveAsync(Author, migrated.RevisionId, "premature approval"));
        var pendingConflict = Assert.IsType<ClinicalConflictException>(refused);
        Assert.Equal(RadPlanErrorCodes.UnsupportedFeaturesPending, pendingConflict.ProblemCode);
        Assert.Contains("cannot be approved", pendingConflict.Message, StringComparison.Ordinal);
        Assert.Contains("'mlc.dynamics'", pendingConflict.Message, StringComparison.Ordinal);

        // Resolution path: re-migrate the SAME legacy source without the feature → the new draft
        // has no pending report and approves; the legacy original is still untouched.
        var resolved = await compatibility.MigrateLegacyPlanAsync(
            Author, sourceId, ContentHashV2, unsupportedFeatures: [], idempotencyKey: null);
        Assert.Equal(PlanMigrationOutcome.Migrated, resolved.Outcome);
        Assert.Equal(3, resolved.RevisionNo);
        var resolvedReport = await compatibility.DescribeRevisionAsync(resolved.RevisionId);
        Assert.Empty(resolvedReport.UnsupportedFeatures);
        var approved = await revisions.ApproveAsync(Author, resolved.RevisionId, "unsupported features resolved by re-migration");
        Assert.Equal(ClinicalRevisionStatus.Approved, approved.Status);
    }

    [Fact]
    public async Task Migration_refuses_current_schema_revisions_and_replays_idempotency_keys()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await ApplyMigrationsAsync(provider);
        var compatibility = provider.GetRequiredService<PlanCompatibilityService>();
        var (_, legacyId, _) = await CreateLegacyRevisionAsync(provider);

        var migrated = await compatibility.MigrateLegacyPlanAsync(Author, legacyId, ContentHashV2, [], idempotencyKey: "migration-op-1");
        Assert.Equal(PlanMigrationOutcome.Migrated, migrated.Outcome);

        var replay = await compatibility.MigrateLegacyPlanAsync(Author, legacyId, ContentHashV2, [], idempotencyKey: "migration-op-1");
        Assert.Equal(PlanMigrationOutcome.IdempotentReplay, replay.Outcome);
        Assert.Equal(migrated.RevisionId, replay.RevisionId);

        // Migrating an already-current revision is an explicit refusal, not a silent copy.
        var notLegacy = await compatibility.MigrateLegacyPlanAsync(Author, migrated.RevisionId, ContentHashV2, []);
        Assert.Equal(PlanMigrationOutcome.NotLegacy, notLegacy.Outcome);
        Assert.Contains("migration applies to historical revisions only", notLegacy.Diagnostics[0].Message, StringComparison.Ordinal);

        // Invalid feature codes fail closed with an actionable message.
        var invalidCode = await Record.ExceptionAsync(() => compatibility.MigrateLegacyPlanAsync(
            Author, legacyId, ContentHashV2, [new UnsupportedFeatureReport("Bad Code!", null)]));
        Assert.IsType<ArgumentException>(invalidCode);
    }

    private static async Task<(Guid ObjectId, Guid RevisionId, string RevisionToken)> CreateLegacyRevisionAsync(
        ServiceProvider provider)
    {
        var patient = (await provider.GetRequiredService<PatientIdentityService>()
            .RegisterPatientAsync(Author, "HOSP-A", $"P-{Guid.NewGuid():N}")).PatientId!.Value;
        var objectId = (await provider.GetRequiredService<ClinicalGraphService>()
            .RegisterObjectAsync(Author, patient, ClinicalObjectKind.Plan, "Legacy plan")).ObjectId;
        // No SchemaVersion provenance entry: the revision is historical by the fail-safe rule.
        var revision = await provider.GetRequiredService<ClinicalRevisionService>()
            .CreateDraftAsync(
                Author,
                objectId,
                ContentHashV1,
                [new RevisionProvenanceDraft(ClinicalProvenanceEntryType.Artifact, ArtifactSha256: ContentHashV1, Detail: "imported legacy plan content")]);
        return (objectId, revision.RevisionId, revision.RevisionToken);
    }

    private static ServiceProvider BuildProvider(string connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Persistence:ConnectionString"] = connectionString,
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPersistence(configuration);
        return services.BuildServiceProvider();
    }

    private static Task ApplyMigrationsAsync(ServiceProvider provider) =>
        provider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
}
