using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace RadPlan.Persistence.Clinical;

/// <summary>
/// Server-side extract of one parsed DICOM instance handed to <see cref="ImportStagingService"/>.
/// The values come from parsing the actual Part 10 bytes inside the trust boundary (never from
/// client-claimed metadata). PHI fields are used for identity matching only and are never logged.
/// </summary>
public sealed record StagedInstanceDraft(
    string? SourceLocation,
    string? StudyInstanceUid,
    string? SeriesInstanceUid,
    string? SopInstanceUid,
    string? SopClassUid,
    string? Modality,
    string? TransferSyntaxUid,
    string? FrameOfReferenceUid,
    string? PatientIdentifier,
    string? PatientIdentifierIssuer,
    string? PatientName,
    string? PatientBirthDate,
    string? PatientSex,
    string? InstanceNumber,
    IReadOnlyList<string> ReferencedSopInstanceUids,
    long ByteLength,
    string ChecksumSha256,
    IReadOnlyList<StagedDiagnostic> ParseDiagnostics);

/// <summary>Outcome of staging one instance into the quarantine area.</summary>
public enum StagingOutcome
{
    /// <summary>The instance was quarantined as a new staged row.</summary>
    Staged,

    /// <summary>Identical content under the same SOP Instance UID was already staged; absorbed.</summary>
    DuplicateAbsorbed,

    /// <summary>The same SOP Instance UID was staged with differing bytes; the row is flagged conflicting.</summary>
    CollisionFlagged,
}

public sealed record StageResult(
    Guid BatchId,
    ImportBatchStatus Status,
    int Staged,
    int DuplicatesAbsorbed,
    int Collisions,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);

public sealed record ResolutionResult(
    Guid BatchId,
    ImportBatchStatus Status,
    int Resolved,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);

/// <summary>PHI-free view of one staged instance (logs/API payloads; identity fields are never included).</summary>
public sealed record StagedInstanceView(
    Guid StagedInstanceId,
    string SourceKind,
    string? SourceLocation,
    string? StudyInstanceUid,
    string? SeriesInstanceUid,
    string? SopInstanceUid,
    string? SopClassUid,
    string? Modality,
    string? TransferSyntaxUid,
    string? FrameOfReferenceUid,
    long ByteLength,
    string ChecksumSha256,
    StagedObjectState ObjectState,
    IReadOnlyList<StagedDiagnostic> Diagnostics,
    DateTimeOffset CreatedAt);

/// <summary>PHI-free batch view: rollup counts plus the per-instance states (T2.2.5 status data).</summary>
public sealed record ImportBatchView(
    Guid BatchId,
    string SourceKind,
    string? SourceLabel,
    ImportBatchStatus Status,
    int Total,
    int Complete,
    int Partial,
    int Unresolved,
    int Conflicting,
    int Quarantined,
    int Published,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PublishedAt,
    IReadOnlyList<StagedInstanceView> Instances);

/// <summary>
/// Staged import quarantine area (T2.2.4). Stages parsed DICOM instances (dedupe by identity and
/// content, UID collisions flagged never overwritten), resolves patient identity through
/// <see cref="PatientIdentityService"/> and reference dependencies through the pure staging rules,
/// and produces the publishability verdict. No canonical mutation happens here — publishing is
/// owned by <see cref="ImportPublishService"/>.
/// </summary>
public sealed class ImportStagingService
{
    private readonly IDbContextFactory<RadPlanDbContext> _contextFactory;
    private readonly PatientIdentityService _identityService;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ImportStagingService> _logger;

    public ImportStagingService(
        IDbContextFactory<RadPlanDbContext> contextFactory,
        PatientIdentityService identityService,
        TimeProvider timeProvider,
        ILogger<ImportStagingService> logger)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _identityService = identityService ?? throw new ArgumentNullException(nameof(identityService));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Creates a batch and stages the parsed instances into quarantine. Duplicate content under a
    /// known SOP Instance UID is absorbed; a UID collision (same UID, differing bytes) is staged as
    /// its own flagged row — never silently overwritten (architecture v0.3 §4.1).
    /// </summary>
    public async Task<StageResult> StageAsync(
        ClinicalActor actor,
        string sourceKind,
        string? sourceLabel,
        IReadOnlyList<StagedInstanceDraft> instances,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(instances);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceKind);
        var now = _timeProvider.GetUtcNow();

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var batch = new ImportBatchRecord
        {
            BatchId = Guid.NewGuid(),
            SourceKind = sourceKind.Trim(),
            SourceLabel = string.IsNullOrWhiteSpace(sourceLabel) ? null : sourceLabel.Trim(),
            Status = ImportBatchStatus.Staging,
            CreatedByIdentity = actor.Identity,
            CreatedAt = now,
            UpdatedAt = now,
        };
        context.ImportBatches.Add(batch);

        var staged = 0;
        var duplicates = 0;
        var collisions = 0;
        var diagnostics = new List<ClinicalDiagnostic>();
        var checksumBySopUid = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var draft in instances)
        {
            ArgumentNullException.ThrowIfNull(draft);
            if (string.IsNullOrWhiteSpace(draft.ChecksumSha256))
            {
                throw new InvalidOperationException("A staged instance draft must carry the SHA-256 of its parsed bytes.");
            }

            var rowDiagnostics = draft.ParseDiagnostics.ToList();
            var parseFailed = draft.ParseDiagnostics.Any(d => d.Code.StartsWith("dicom.", StringComparison.Ordinal));
            var objectState = StagedObjectState.Quarantined;

            if (!string.IsNullOrWhiteSpace(draft.SopInstanceUid)
                && checksumBySopUid.TryGetValue(draft.SopInstanceUid, out var knownChecksum)
                && ImportStagingRules.CompareUid(knownChecksum, draft.ChecksumSha256) == ImportStagingRules.UidComparison.Collision)
            {
                // Same SOP Instance UID, differing bytes: staged as its own flagged row — the
                // original is never overwritten (architecture v0.3 §4.1).
                collisions++;
                objectState = StagedObjectState.Conflicting;
                rowDiagnostics.Add(new StagedDiagnostic(
                    "import.uid_collision",
                    $"SOP Instance UID {draft.SopInstanceUid} was staged with differing bytes; kept as a flagged conflict."));
                diagnostics.Add(new ClinicalDiagnostic(
                    "import.uid_collision",
                    $"SOP Instance UID {draft.SopInstanceUid} was submitted with differing bytes; flagged as conflicting, never overwritten."));
            }
            else if (!string.IsNullOrWhiteSpace(draft.SopInstanceUid)
                && checksumBySopUid.ContainsKey(draft.SopInstanceUid))
            {
                duplicates++;
                diagnostics.Add(new ClinicalDiagnostic(
                    "import.duplicate_content",
                    $"SOP Instance UID {draft.SopInstanceUid} was submitted again with identical content; absorbed."));
                continue;
            }

            if (parseFailed)
            {
                rowDiagnostics.Add(new StagedDiagnostic(
                    "import.parse_diagnostic",
                    "The parser reported diagnostics; the instance is quarantined until an operator resolves them."));
            }

            var row = new StagedInstanceRecord
            {
                StagedInstanceId = Guid.NewGuid(),
                BatchId = batch.BatchId,
                SourceKind = batch.SourceKind,
                SourceLocation = string.IsNullOrWhiteSpace(draft.SourceLocation) ? null : draft.SourceLocation.Trim(),
                StudyInstanceUid = draft.StudyInstanceUid,
                SeriesInstanceUid = draft.SeriesInstanceUid,
                SopInstanceUid = draft.SopInstanceUid,
                SopClassUid = draft.SopClassUid,
                Modality = draft.Modality,
                TransferSyntaxUid = draft.TransferSyntaxUid,
                FrameOfReferenceUid = draft.FrameOfReferenceUid,
                PatientIdentifier = (draft.PatientIdentifier ?? string.Empty).Trim(),
                PatientIdentifierIssuer = (draft.PatientIdentifierIssuer ?? string.Empty).Trim(),
                PatientName = draft.PatientName,
                PatientBirthDate = draft.PatientBirthDate,
                PatientSex = draft.PatientSex,
                InstanceNumber = draft.InstanceNumber,
                ReferencedSopInstanceUids = draft.ReferencedSopInstanceUids.ToList(),
                ByteLength = draft.ByteLength,
                ChecksumSha256 = draft.ChecksumSha256.Trim().ToLowerInvariant(),
                ObjectState = objectState,
                Diagnostics = rowDiagnostics,
                CreatedAt = now,
                UpdatedAt = now,
            };
            context.StagedInstances.Add(row);
            staged++;
            if (!string.IsNullOrWhiteSpace(draft.SopInstanceUid))
            {
                checksumBySopUid[draft.SopInstanceUid] = draft.ChecksumSha256;
            }
        }

        batch.Status = ImportStagingRules.Rollup([.. context.StagedInstances.Local
            .Where(instance => instance.BatchId == batch.BatchId)
            .Select(instance => instance.ObjectState)]);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // PHI redaction: logs carry opaque batch/instance counts only — no identifiers, no UIDs.
        _logger.LogInformation(
            "Staged import batch {BatchId}: staged={Staged} duplicates={Duplicates} collisions={Collisions} by {Actor}",
            batch.BatchId, staged, duplicates, collisions, actor.Identity);
        return new StageResult(batch.BatchId, batch.Status, staged, duplicates, collisions, diagnostics);
    }

    /// <summary>
    /// Re-runs identity matching and reference resolution over a batch and recomputes every
    /// instance state plus the batch rollup. Read-only for canonical data except the staging rows
    /// themselves. A published batch is immutable and refuses re-resolution.
    /// </summary>
    public async Task<ResolutionResult> ResolveAsync(
        ClinicalActor actor,
        Guid batchId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var batch = await context.ImportBatches
            .Include(record => record.Instances)
            .SingleOrDefaultAsync(record => record.BatchId == batchId, cancellationToken).ConfigureAwait(false)
            ?? throw new ClinicalNotFoundException($"Import batch {batchId} does not exist.");

        if (batch.Status == ImportBatchStatus.Published)
        {
            throw new ClinicalConflictException(
                RadPlan.Contracts.Errors.RadPlanErrorCodes.Conflict,
                $"Import batch {batchId} is already published; staged provenance is immutable.");
        }

        // Reference resolution index: SOP Instance UID → target kind from staged rows, plus the
        // frame-of-reference fallback (series frame → ImageSeries target), plus already-canonical
        // objects (re-import scenario: an RT plan referencing a structure set published earlier).
        var resolvableTargets = await BuildResolutionIndex(context, batch.Instances, cancellationToken).ConfigureAwait(false);

        var resolved = 0;
        var ambiguousIdentities = 0;
        foreach (var instance in batch.Instances)
        {
            // UID collisions keep their flagged state — they are never silently re-evaluated into
            // a publishable state and never overwritten (architecture v0.3 §4.1).
            if (instance.ObjectState == StagedObjectState.Conflicting)
            {
                continue;
            }

            // Re-resolution starts from the parse diagnostics only, so stale verdicts from a
            // previous run never accumulate.
            var diagnostics = instance.Diagnostics
                .Where(d => d.Code.StartsWith("dicom.", StringComparison.Ordinal))
                .ToList();

            if (diagnostics.Any(d => d.Code.StartsWith("dicom.", StringComparison.Ordinal)))
            {
                // Parse-failed rows stay quarantined: there is no trustworthy identity to match.
                instance.ObjectState = StagedObjectState.Quarantined;
                instance.Diagnostics = diagnostics;
                instance.UpdatedAt = _timeProvider.GetUtcNow();
                continue;
            }

            // Identity match: ambiguous identity is never merged silently — the instance is
            // quarantined with the conflict id in the diagnostics for operator resolution.
            var identity = await _identityService
                .ResolveIdentityOnContextAsync(instance.PatientIdentifierIssuer, instance.PatientIdentifier, context, cancellationToken)
                .ConfigureAwait(false);
            switch (identity.Outcome)
            {
                case IdentityLookupOutcome.Matched:
                    instance.MatchedPatientId = identity.PatientId;
                    break;

                case IdentityLookupOutcome.Ambiguous:
                    ambiguousIdentities++;
                    instance.MatchedPatientId = null;
                    diagnostics.Add(new StagedDiagnostic(
                        "import.identity_ambiguous",
                        identity.Diagnostics.Count > 0
                            ? identity.Diagnostics[0].Message
                            : "Patient identity is ambiguous; resolve the identity conflict before publishing."));
                    instance.ObjectState = StagedObjectState.Quarantined;
                    instance.Diagnostics = diagnostics;
                    instance.UpdatedAt = _timeProvider.GetUtcNow();
                    continue;

                default:
                    // Unmatched: a new patient will be registered at publish time (preview states
                    // this explicitly); resolution can proceed.
                    instance.MatchedPatientId = null;
                    diagnostics.Add(new StagedDiagnostic(
                        "import.identity_unmatched",
                        "Patient identity is not registered yet; publishing will register it as a new patient."));
                    break;
            }

            var requirement = ImportStagingRules.RequirementFor(instance.Modality);
            var (referenceState, referenceDiagnostics) = ImportStagingRules.EvaluateReferences(
                requirement,
                instance.FrameOfReferenceUid,
                instance.ReferencedSopInstanceUids,
                resolvableTargets);
            diagnostics.AddRange(referenceDiagnostics);

            instance.ObjectState = referenceState;
            instance.Diagnostics = diagnostics;
            instance.UpdatedAt = _timeProvider.GetUtcNow();
            resolved++;
        }

        batch.Status = ImportStagingRules.Rollup([.. batch.Instances.Select(instance => instance.ObjectState)]);
        batch.UpdatedAt = _timeProvider.GetUtcNow();
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // PHI redaction: counts only — identity outcomes never name patients.
        _logger.LogInformation(
            "Resolved import batch {BatchId}: resolved={Resolved} ambiguous={Ambiguous} status={Status} by {Actor}",
            batch.BatchId, resolved, ambiguousIdentities, batch.Status, actor.Identity);
        return new ResolutionResult(batch.BatchId, batch.Status, resolved, []);
    }

    public async Task<ImportBatchView> GetBatchAsync(Guid batchId, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var batch = await LoadBatchAsync(context, batchId, cancellationToken).ConfigureAwait(false);
        return ToView(batch);
    }

    public async Task<IReadOnlyList<ImportBatchView>> ListBatchesAsync(int limit, CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Batch list limit must be between 1 and 100.");
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var batchIds = await context.ImportBatches
            .AsNoTracking()
            .OrderByDescending(record => record.CreatedAt)
            .Take(limit)
            .Select(record => record.BatchId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var batches = new List<ImportBatchView>(batchIds.Count);
        foreach (var id in batchIds)
        {
            batches.Add(ToView(await LoadBatchAsync(context, id, cancellationToken).ConfigureAwait(false)));
        }

        return batches;
    }

    private static async Task<ImportBatchRecord> LoadBatchAsync(RadPlanDbContext context, Guid batchId, CancellationToken cancellationToken)
    {
        var batch = await context.ImportBatches
            .Include(record => record.Instances)
            .AsNoTracking()
            .SingleOrDefaultAsync(record => record.BatchId == batchId, cancellationToken).ConfigureAwait(false)
            ?? throw new ClinicalNotFoundException($"Import batch {batchId} does not exist.");
        return batch;
    }

    private static ImportBatchView ToView(ImportBatchRecord batch) => new(
        batch.BatchId,
        batch.SourceKind,
        batch.SourceLabel,
        batch.Status,
        batch.Instances.Count,
        batch.Instances.Count(instance => instance.ObjectState == StagedObjectState.Complete),
        batch.Instances.Count(instance => instance.ObjectState == StagedObjectState.Partial),
        batch.Instances.Count(instance => instance.ObjectState == StagedObjectState.Unresolved),
        batch.Instances.Count(instance => instance.ObjectState == StagedObjectState.Conflicting),
        batch.Instances.Count(instance => instance.ObjectState == StagedObjectState.Quarantined),
        batch.Instances.Count(instance => instance.ObjectState == StagedObjectState.Published),
        batch.CreatedAt,
        batch.PublishedAt,
        batch.Instances
            .OrderBy(instance => instance.CreatedAt)
            .Select(instance => new StagedInstanceView(
                instance.StagedInstanceId,
                instance.SourceKind,
                instance.SourceLocation,
                instance.StudyInstanceUid,
                instance.SeriesInstanceUid,
                instance.SopInstanceUid,
                instance.SopClassUid,
                instance.Modality,
                instance.TransferSyntaxUid,
                instance.FrameOfReferenceUid,
                instance.ByteLength,
                instance.ChecksumSha256,
                instance.ObjectState,
                instance.Diagnostics,
                instance.CreatedAt))
            .ToList());

    /// <summary>
    /// Builds the resolution index. Staged rows contribute SOP UID → target kind (structure set /
    /// plan) and image SOP UIDs → series target; each distinct known series frame of reference
    /// contributes its frame as an ImageSeries key; canonical objects contribute their DICOM UID.
    /// </summary>
    private async Task<Dictionary<string, ImportStagingRules.ReferenceTarget>> BuildResolutionIndex(
        RadPlanDbContext context,
        IReadOnlyCollection<StagedInstanceRecord> stagedInstances,
        CancellationToken cancellationToken)
    {
        var index = new Dictionary<string, ImportStagingRules.ReferenceTarget>(StringComparer.Ordinal);

        foreach (var instance in stagedInstances)
        {
            if (!string.IsNullOrWhiteSpace(instance.SopInstanceUid))
            {
                var target = ImportStagingRules.TargetKindFor(instance.Modality);
                index.TryAdd(instance.SopInstanceUid, target ?? ImportStagingRules.ReferenceTarget.ImageSeries);
            }

            // Series-level frame fallback: image-like rows declare the frame of their series.
            if (!string.IsNullOrWhiteSpace(instance.FrameOfReferenceUid)
                && ImportStagingRules.TargetKindFor(instance.Modality) is null)
            {
                index.TryAdd(instance.FrameOfReferenceUid, ImportStagingRules.ReferenceTarget.ImageSeries);
            }
        }

        // Canonical structure sets and plans keep their SOP Instance UID as the object DICOM UID,
        // so re-imported dependent objects (dose → published plan) still resolve.
        var canonicalTargets = await context.ClinicalObjects
            .AsNoTracking()
            .Where(record => record.Kind == ClinicalObjectKind.StructureSet
                || record.Kind == ClinicalObjectKind.Plan
                || record.Kind == ClinicalObjectKind.ImageSeries)
            .Select(record => new { record.Kind, record.DicomUid })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var row in canonicalTargets)
        {
            if (string.IsNullOrWhiteSpace(row.DicomUid))
            {
                continue;
            }

            var target = row.Kind switch
            {
                ClinicalObjectKind.StructureSet => ImportStagingRules.ReferenceTarget.StructureSet,
                ClinicalObjectKind.Plan => ImportStagingRules.ReferenceTarget.Plan,
                _ => (ImportStagingRules.ReferenceTarget?)ImportStagingRules.ReferenceTarget.ImageSeries,
            };
            index.TryAdd(row.DicomUid, target!.Value);
        }

        return index;
    }
}
