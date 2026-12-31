using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace RadPlan.Persistence.Clinical;

/// <summary>
/// Historical plan compatibility service (F2.1 T2.1.6). Two adapters over the immutable revision
/// store: a read-only adapter (<see cref="DescribeRevisionAsync"/> — legacy revisions load
/// read-only, never edited in place) and a migration adapter
/// (<see cref="MigrateLegacyPlanAsync"/> — legacy content moves into a NEW draft revision of the
/// same object; the original revision stays untouched). Unsupported plan features are reported
/// explicitly as <see cref="ClinicalProvenanceEntryType.UnsupportedFeature"/> manifest entries and
/// block approval until the revision has been re-migrated without them — nothing is silently
/// dropped or approximated.
/// </summary>
public sealed class PlanCompatibilityService
{
    private readonly ClinicalRevisionService _revisions;
    private readonly IDbContextFactory<RadPlanDbContext> _contextFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PlanCompatibilityService> _logger;

    public PlanCompatibilityService(
        ClinicalRevisionService revisions,
        IDbContextFactory<RadPlanDbContext> contextFactory,
        TimeProvider timeProvider,
        ILogger<PlanCompatibilityService> logger)
    {
        _revisions = revisions ?? throw new ArgumentNullException(nameof(revisions));
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Read-only adapter: classifies a revision for consumers. Legacy revisions report
    /// <see cref="RevisionCompatibilityReport.ReadOnly"/> and the exact unsupported features of
    /// their manifest; current-schema revisions are editable.
    /// </summary>
    public async Task<RevisionCompatibilityReport> DescribeRevisionAsync(
        Guid revisionId,
        CancellationToken cancellationToken = default)
    {
        var (revision, provenance) = await LoadRevisionAsync(revisionId, cancellationToken).ConfigureAwait(false);
        return BuildReport(revision, provenance);
    }

    /// <summary>
    /// Read-only enforcement helper for edit paths: refuses with an actionable diagnostic when the
    /// revision is historical (no current schema marker). Editing a legacy plan must go through
    /// <see cref="MigrateLegacyPlanAsync"/> — copy into a new draft revision — so the legacy
    /// original never changes clinical meaning.
    /// </summary>
    public async Task EnsureEditableAsync(
        Guid revisionId,
        CancellationToken cancellationToken = default)
    {
        var (revision, provenance) = await LoadRevisionAsync(revisionId, cancellationToken).ConfigureAwait(false);
        if (HistoricalPlanRules.IsLegacy(provenance))
        {
            throw new ClinicalConflictException(
                RadPlan.Contracts.Errors.RadPlanErrorCodes.LegacyRevisionReadOnly,
                HistoricalPlanRules.DescribeLegacyReadOnly(revisionId, HistoricalPlanRules.FindSchemaVersionMarker(provenance)).Message);
        }
    }

    /// <summary>
    /// Migration adapter: copies a legacy revision into a NEW draft revision of the same object
    /// under the current plan content schema. The migration manifest (the new revision's
    /// append-only provenance manifest) records the source revision, the target schema version and
    /// every unsupported feature reported by the caller's converter — blocking approval until they
    /// are resolved by a re-migration without them. Idempotent per idempotency key.
    /// </summary>
    public async Task<PlanMigrationResult> MigrateLegacyPlanAsync(
        ClinicalActor actor,
        Guid sourceRevisionId,
        string migratedContentHash,
        IReadOnlyList<UnsupportedFeatureReport> unsupportedFeatures,
        string? justification = null,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(unsupportedFeatures);

        // Trust boundary (review fix F6): the unsupported-feature report is client-supplied and
        // the server cannot verify content semantics here — it is therefore size-bounded and
        // audit-logged; a closed feature catalog lands with F3.x (docs/architecture/api-contract-conventions.md).
        if (unsupportedFeatures.Count > HistoricalPlanRules.MaxReportedUnsupportedFeatures)
        {
            throw new ArgumentException(
                $"At most {HistoricalPlanRules.MaxReportedUnsupportedFeatures} unsupported features can be reported per migration; got {unsupportedFeatures.Count}. " +
                "Report only features the converter could not express, or split the migration.",
                nameof(unsupportedFeatures));
        }

        foreach (var feature in unsupportedFeatures)
        {
            HistoricalPlanRules.RequireFeatureCode(feature.FeatureCode, nameof(unsupportedFeatures));
            if (feature.Detail is { Length: > HistoricalPlanRules.MaxUnsupportedFeatureDetailLength })
            {
                throw new ArgumentException(
                    $"The explanation for unsupported feature '{feature.FeatureCode}' exceeds {HistoricalPlanRules.MaxUnsupportedFeatureDetailLength} characters; shorten it.",
                    nameof(unsupportedFeatures));
            }
        }

        var (_, sourceProvenance) = await LoadRevisionAsync(sourceRevisionId, cancellationToken).ConfigureAwait(false);
        if (!HistoricalPlanRules.IsLegacy(sourceProvenance))
        {
            return new PlanMigrationResult(
                PlanMigrationOutcome.NotLegacy,
                sourceRevisionId,
                null,
                null,
                [new ClinicalDiagnostic(
                    "clinical_compatibility.not_legacy",
                    $"Revision {sourceRevisionId} already carries the current plan content schema marker ({HistoricalPlanRules.CurrentPlanContentSchemaVersion}); migration applies to historical revisions only.")]);
        }

        var sourceRevision = await _revisions.GetRevisionAsync(sourceRevisionId, cancellationToken).ConfigureAwait(false);

        // Migration manifest: source reference + schema version marker + every unsupported feature
        // (append-only, covered by the manifest hash — the report can never be rewritten away).
        var manifest = new List<RevisionProvenanceDraft>
        {
            new(
                ClinicalProvenanceEntryType.ClinicalRevision,
                ReferencedRevisionId: sourceRevisionId,
                Detail: $"Migrated from historical revision {sourceRevisionId} (#{sourceRevision.RevisionNo}, schema {HistoricalPlanRules.FindSchemaVersionMarker(sourceProvenance) ?? "unmarked"})."),
            new(
                ClinicalProvenanceEntryType.SchemaVersion,
                ExternalReference: HistoricalPlanRules.CurrentPlanContentSchemaVersion,
                Detail: HistoricalPlanRules.SchemaVersionProvenanceDetail),
        };
        foreach (var feature in unsupportedFeatures)
        {
            manifest.Add(new RevisionProvenanceDraft(
                ClinicalProvenanceEntryType.UnsupportedFeature,
                ExternalReference: feature.FeatureCode,
                Detail: feature.Detail));
        }

        var created = await _revisions.CreateDraftAsync(
            actor,
            sourceRevision.ObjectId,
            migratedContentHash,
            manifest,
            idempotencyKey,
            cancellationToken).ConfigureAwait(false);

        if (created.Outcome == RevisionCreationOutcome.IdempotentReplay)
        {
            return new PlanMigrationResult(
                PlanMigrationOutcome.IdempotentReplay,
                created.RevisionId,
                created.RevisionNo,
                created.RevisionToken,
                created.Diagnostics);
        }

        _logger.LogInformation(
            "Migrated historical revision {SourceRevisionId} into draft {RevisionId} for object {ObjectId} by {Actor}; {UnsupportedCount} unsupported feature(s) reported",
            sourceRevisionId, created.RevisionId, sourceRevision.ObjectId, actor.Identity, unsupportedFeatures.Count);

        return new PlanMigrationResult(
            PlanMigrationOutcome.Migrated,
            created.RevisionId,
            created.RevisionNo,
            created.RevisionToken,
            unsupportedFeatures.Count == 0
                ? []
                : [new ClinicalDiagnostic(
                    "clinical_compatibility.unsupported_features_recorded",
                    $"The migrated draft revision {created.RevisionId} reports {unsupportedFeatures.Count} unsupported plan feature(s) ({string.Join(", ", unsupportedFeatures.Select(feature => feature.FeatureCode))}); approval is blocked until a re-migration resolves them.")]);
    }

    private async Task<(ClinicalRevisionRecord Revision, List<RevisionProvenanceRecord> Provenance)> LoadRevisionAsync(
        Guid revisionId,
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var revision = await context.ClinicalRevisions
            .AsNoTracking()
            .SingleOrDefaultAsync(row => row.RevisionId == revisionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ClinicalNotFoundException($"Revision {revisionId} does not exist.");

        var provenance = await context.RevisionProvenance
            .AsNoTracking()
            .Where(row => row.RevisionId == revisionId)
            .OrderBy(row => row.ProvenanceNo)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return (revision, provenance);
    }

    private static RevisionCompatibilityReport BuildReport(
        ClinicalRevisionRecord revision,
        IReadOnlyList<RevisionProvenanceRecord> provenance)
    {
        var marker = HistoricalPlanRules.FindSchemaVersionMarker(provenance);
        var isLegacy = HistoricalPlanRules.IsLegacy(provenance);
        return new RevisionCompatibilityReport(
            revision.RevisionId,
            revision.ObjectId,
            revision.Status,
            marker,
            isLegacy,
            isLegacy,
            provenance
                .Where(entry => entry.EntryType == ClinicalProvenanceEntryType.UnsupportedFeature)
                .Select(entry => new UnsupportedFeatureReport(entry.ExternalReference!, entry.Detail))
                .ToList());
    }
}

/// <summary>Compatibility classification of one revision (read-only adapter output).</summary>
public sealed record RevisionCompatibilityReport(
    Guid RevisionId,
    Guid ObjectId,
    ClinicalRevisionStatus Status,
    string? ContentSchemaVersion,
    bool IsLegacy,
    bool ReadOnly,
    IReadOnlyList<UnsupportedFeatureReport> UnsupportedFeatures);

/// <summary>One explicitly reported unsupported plan feature (code + actionable explanation).</summary>
public sealed record UnsupportedFeatureReport(string FeatureCode, string? Detail);

/// <summary>Outcome of a historical-plan migration attempt.</summary>
public enum PlanMigrationOutcome
{
    /// <summary>A new draft revision was created under the current schema.</summary>
    Migrated,

    /// <summary>An earlier migration with the same idempotency key is returned.</summary>
    IdempotentReplay,

    /// <summary>The source revision already carries the current schema marker.</summary>
    NotLegacy,
}

/// <summary>Result of a historical-plan migration attempt.</summary>
public sealed record PlanMigrationResult(
    PlanMigrationOutcome Outcome,
    Guid RevisionId,
    int? RevisionNo,
    string? RevisionToken,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);
