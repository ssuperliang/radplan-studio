using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace RadPlan.Persistence.Clinical;

/// <summary>One planned/published canonical object of a staged import (PHI-free view).</summary>
public sealed record ImportObjectView(
    string Kind,
    string? DicomUid,
    Guid ObjectId,
    Guid RevisionId,
    int RevisionNo,
    string RevisionToken);

/// <summary>Per-instance preview line (PHI-free: identity outcome token + planned object only).</summary>
public sealed record ImportPreviewItem(
    Guid StagedInstanceId,
    StagedObjectState ObjectState,
    string IdentityOutcome,
    bool Publishable,
    string? PlannedObjectKind,
    string? PlannedObjectUid,
    IReadOnlyList<StagedDiagnostic> Diagnostics);

/// <summary>Read-only import preview (T2.2.4): what publish would do, without any mutation.</summary>
public sealed record ImportPreviewResult(
    Guid BatchId,
    ImportBatchStatus Status,
    bool Publishable,
    IReadOnlyList<ImportPreviewItem> Items);

/// <summary>Refusal detail for a rejected publish attempt (acceptance red line surfaced by type).</summary>
public sealed record ImportPublishRefusal(
    Guid StagedInstanceId,
    StagedObjectState ObjectState,
    string Reason);

public sealed record ImportPublishResult(
    Guid BatchId,
    bool Published,
    bool Replayed,
    IReadOnlyList<ImportObjectView> Objects,
    IReadOnlyList<ImportPublishRefusal> Refusals,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);

/// <summary>
/// Atomic staged-import publisher (T2.2.4, architecture v0.3 §4 publish step). Publishes
/// <see cref="StagedObjectState.Complete"/> instances into the canonical graph in ONE transaction:
/// patient identity (never merging ambiguous identity), imaging study/series anchors, canonical
/// objects, typed reference edges (validated, never silently dropped) and immutable draft
/// revisions with explicit DICOM provenance. Any failure rolls the whole publish back; incomplete
/// references are refused up front and stay flagged and non-releasable.
/// </summary>
public sealed class ImportPublishService
{
    private readonly IDbContextFactory<RadPlanDbContext> _contextFactory;
    private readonly PatientIdentityService _identityService;
    private readonly ClinicalGraphService _graphService;
    private readonly ClinicalRevisionService _revisionService;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ImportPublishService> _logger;

    public ImportPublishService(
        IDbContextFactory<RadPlanDbContext> contextFactory,
        PatientIdentityService identityService,
        ClinicalGraphService graphService,
        ClinicalRevisionService revisionService,
        TimeProvider timeProvider,
        ILogger<ImportPublishService> logger)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _identityService = identityService ?? throw new ArgumentNullException(nameof(identityService));
        _graphService = graphService ?? throw new ArgumentNullException(nameof(graphService));
        _revisionService = revisionService ?? throw new ArgumentNullException(nameof(revisionService));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Builds the publish preview without any mutation.</summary>
    public async Task<ImportPreviewResult> PreviewAsync(
        Guid batchId,
        IReadOnlyList<Guid>? instanceIds,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var batch = await LoadBatchAsync(context, batchId, cancellationToken).ConfigureAwait(false);
        var selected = SelectInstances(batch, instanceIds);

        var items = new List<ImportPreviewItem>(selected.Count);
        foreach (var instance in selected)
        {
            var (identityOutcome, plannedKind, plannedUid) = DescribeOutcome(instance);
            items.Add(new ImportPreviewItem(
                instance.StagedInstanceId,
                instance.ObjectState,
                identityOutcome,
                ImportStagingRules.IsPublishable(instance.ObjectState),
                plannedKind,
                plannedUid,
                instance.Diagnostics));
        }

        return new ImportPreviewResult(
            batch.BatchId,
            batch.Status,
            items.Count > 0 && items.All(item => item.Publishable),
            items);
    }

    /// <summary>
    /// Publishes the selected staged instances atomically. An incomplete selection is refused
    /// before any mutation (red line); an already-published batch replays when the same
    /// idempotency key is presented and conflicts otherwise.
    /// </summary>
    public async Task<ImportPublishResult> PublishAsync(
        ClinicalActor actor,
        Guid batchId,
        IReadOnlyList<Guid>? instanceIds,
        string? idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var normalizedKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var batch = await LoadBatchAsync(context, batchId, cancellationToken).ConfigureAwait(false);

        if (batch.Status == ImportBatchStatus.Published)
        {
            return await ReplayAsync(context, batch, normalizedKey, cancellationToken).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(batch.PublishIdempotencyKey))
        {
            throw new ClinicalConflictException(
                RadPlan.Contracts.Errors.RadPlanErrorCodes.Conflict,
                $"Import batch {batchId} carries a different publish idempotency key; a batch can only be published under one key.");
        }

        var selected = SelectInstances(batch, instanceIds);
        if (selected.Count == 0)
        {
            throw new ClinicalNotFoundException(
                $"Import batch {batchId} has no staged instances matching the publish request.");
        }

        // Red line: only complete instances are releasable. The refusal happens before any
        // mutation, and the incomplete instances keep their flagged state.
        var refusals = selected
            .Where(instance => !ImportStagingRules.IsPublishable(instance.ObjectState))
            .Select(instance => new ImportPublishRefusal(
                instance.StagedInstanceId,
                instance.ObjectState,
                "Only instances in state 'complete' are releasable; resolve or quarantine the flagged dependencies first."))
            .ToList();
        if (refusals.Count > 0)
        {
            _logger.LogWarning(
                "Refused publish of import batch {BatchId}: {RefusalCount} instance(s) not releasable by {Actor}",
                batch.BatchId, refusals.Count, actor.Identity);
            return new ImportPublishResult(batch.BatchId, Published: false, Replayed: false, [], refusals, []);
        }

        // ---- Atomic publish: every canonical mutation below shares one context/transaction. ----
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var publishedObjects = await PublishOnContextAsync(actor, batch, selected, context, cancellationToken).ConfigureAwait(false);

            foreach (var instance in selected)
            {
                instance.ObjectState = StagedObjectState.Published;
                instance.UpdatedAt = _timeProvider.GetUtcNow();
            }

            batch.Status = ImportBatchStatus.Published;
            batch.PublishIdempotencyKey = normalizedKey;
            batch.PublishedAt = _timeProvider.GetUtcNow();
            batch.UpdatedAt = _timeProvider.GetUtcNow();
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            // PHI redaction: counts and opaque GUIDs only — never patient identifiers or names.
            _logger.LogInformation(
                "Published import batch {BatchId}: objects={Objects} by {Actor}",
                batch.BatchId, publishedObjects.Count, actor.Identity);
            return new ImportPublishResult(batch.BatchId, Published: true, Replayed: false, publishedObjects, [], []);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                "Rolled back publish of import batch {BatchId}: {ExceptionType} by {Actor}",
                batch.BatchId, exception.GetType().Name, actor.Identity);
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<IReadOnlyList<ImportObjectView>> PublishOnContextAsync(
        ClinicalActor actor,
        ImportBatchRecord batch,
        IReadOnlyList<StagedInstanceRecord> selected,
        RadPlanDbContext context,
        CancellationToken cancellationToken)
    {
        // ---- 1. Patient identity: matched → existing patient; unmatched → explicit registration.
        // Ambiguous identity is never merged silently and fails closed (should already be
        // quarantined by resolution; the publish path re-checks on the same transaction context).
        var patientByInstance = new Dictionary<Guid, Guid>(selected.Count);
        foreach (var instance in selected)
        {
            if (instance.MatchedPatientId is { } matched)
            {
                patientByInstance[instance.StagedInstanceId] = matched;
                continue;
            }

            var identity = await _identityService
                .ResolveIdentityOnContextAsync(instance.PatientIdentifierIssuer, instance.PatientIdentifier, context, cancellationToken)
                .ConfigureAwait(false);
            var patientId = identity.Outcome switch
            {
                IdentityLookupOutcome.Matched => identity.PatientId!.Value,
                IdentityLookupOutcome.Unmatched => (await _identityService
                    .RegisterPatientOnContextAsync(
                        actor,
                        instance.PatientIdentifierIssuer,
                        instance.PatientIdentifier,
                        displayLabel: null,
                        context,
                        cancellationToken).ConfigureAwait(false)).PatientId!.Value,
                _ => throw new ClinicalConflictException(
                    RadPlan.Contracts.Errors.RadPlanErrorCodes.Conflict,
                    $"Staged instance {instance.StagedInstanceId} has an ambiguous patient identity; resolve the identity conflict before publishing."),
            };
            patientByInstance[instance.StagedInstanceId] = patientId;
        }

        // ---- 2. Imaging anchors: one study per (patient, study UID), one series per series UID. ----
        var seriesByUid = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var studyByUid = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var group in selected.GroupBy(instance => instance.SeriesInstanceUid, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(group.Key))
            {
                continue;
            }

            var representative = group.First();
            var patientId = patientByInstance[representative.StagedInstanceId];
            if (!studyByUid.TryGetValue(group.Key, out _))
            {
                var studyKey = representative.StudyInstanceUid ?? throw new ClinicalConflictException(
                    RadPlan.Contracts.Errors.RadPlanErrorCodes.Conflict,
                    $"Staged series {group.Key} carries no Study Instance UID; imaging anchors require the full study/series path.");
                if (!studyByUid.TryGetValue(studyKey, out var studyId))
                {
                    studyId = (await _identityService
                        .CreateStudyOnContextAsync(actor, patientId, studyKey, studyDate: null, description: null, context, cancellationToken)
                        .ConfigureAwait(false)).StudyId;
                    studyByUid[studyKey] = studyId;
                }

                var seriesId = (await _identityService
                    .CreateSeriesOnContextAsync(
                        actor, studyId, group.Key,
                        representative.Modality ?? "OT",
                        representative.FrameOfReferenceUid,
                        context, cancellationToken).ConfigureAwait(false)).SeriesId;
                seriesByUid[group.Key] = seriesId;
                studyByUid.TryAdd(studyKey, studyId);
            }
        }

        // ---- 3. Canonical objects: one ImageSeries per staged IMAGE series; one object per RT
        // instance (RT series carry no ImageSeries object of their own — the RT instance IS the
        // canonical object; its series/study anchors above remain imaging display data). ----
        var objectIds = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var createdObjects = 0;
        var existingObjects = 0;

        foreach (var seriesUid in seriesByUid.Keys)
        {
            var representative = selected.First(instance => instance.SeriesInstanceUid == seriesUid);
            if (CanonicalKindFor(representative.Modality) is not null)
            {
                continue;
            }

            var patientId = patientByInstance[representative.StagedInstanceId];
            var registration = await _graphService
                .RegisterObjectOnContextAsync(actor, patientId, ClinicalObjectKind.ImageSeries, logicalName: null, dicomUid: seriesUid, courseId: null, context, cancellationToken)
                .ConfigureAwait(false);
            TrackRegistration(registration, ref createdObjects, ref existingObjects);
            objectIds[seriesUid] = registration.ObjectId;
        }

        foreach (var instance in selected)
        {
            var kind = CanonicalKindFor(instance.Modality);
            if (kind is null || string.IsNullOrWhiteSpace(instance.SopInstanceUid))
            {
                continue;
            }

            var registration = await _graphService
                .RegisterObjectOnContextAsync(actor, patientByInstance[instance.StagedInstanceId], kind.Value, logicalName: null, dicomUid: instance.SopInstanceUid, courseId: null, context, cancellationToken)
                .ConfigureAwait(false);
            TrackRegistration(registration, ref createdObjects, ref existingObjects);
            objectIds[instance.SopInstanceUid] = registration.ObjectId;
        }

        // ---- 4. Typed reference edges (validated: the targets were explicitly resolved here). ----
        // Only image-like instances map a SOP Instance UID to its series: an RT object's own SOP
        // UID must never be mistaken for an image reference (plan → structure set would otherwise
        // resolve to the structure set's series and break the closed reference matrix).
        var seriesUidBySopUid = selected
            .Where(instance => CanonicalKindFor(instance.Modality) is null
                && !string.IsNullOrWhiteSpace(instance.SopInstanceUid)
                && !string.IsNullOrWhiteSpace(instance.SeriesInstanceUid))
            .GroupBy(instance => instance.SopInstanceUid!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().SeriesInstanceUid!, StringComparer.Ordinal);

        foreach (var instance in selected)
        {
            var kind = CanonicalKindFor(instance.Modality);
            if (kind is null)
            {
                continue;
            }

            switch (kind.Value)
            {
                case ClinicalObjectKind.StructureSet when objectIds.TryGetValue(instance.SopInstanceUid!, out var structureSetId):
                    await AddResolvedReferencesAsync(
                        actor, structureSetId, ClinicalReferenceType.ContourReferencesImageSeries,
                        instance, selected, seriesUidBySopUid, objectIds, seriesByUid, context, cancellationToken).ConfigureAwait(false);
                    break;

                case ClinicalObjectKind.Plan when objectIds.TryGetValue(instance.SopInstanceUid!, out var planId):
                    await AddResolvedReferencesAsync(
                        actor, planId, ClinicalReferenceType.PlanUsesStructureSet,
                        instance, selected, seriesUidBySopUid, objectIds, seriesByUid, context, cancellationToken).ConfigureAwait(false);
                    break;

                case ClinicalObjectKind.Dose when objectIds.TryGetValue(instance.SopInstanceUid!, out var doseId):
                    await AddResolvedReferencesAsync(
                        actor, doseId, ClinicalReferenceType.DoseForPlan,
                        instance, selected, seriesUidBySopUid, objectIds, seriesByUid, context, cancellationToken).ConfigureAwait(false);
                    break;

                case ClinicalObjectKind.Registration when objectIds.TryGetValue(instance.SopInstanceUid!, out var registrationId):
                    await AddResolvedReferencesAsync(
                        actor, registrationId, ClinicalReferenceType.RegistrationLinksSeries,
                        instance, selected, seriesUidBySopUid, objectIds, seriesByUid, context, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }

        // ---- 5. Immutable draft revisions with explicit DICOM provenance. ----
        var views = new List<ImportObjectView>();
        foreach (var (seriesUid, objectId) in objectIds)
        {
            // Member instances: image instances of the series, or the single RT instance itself.
            var members = selected
                .Where(instance => instance.SeriesInstanceUid == seriesUid
                    || instance.SopInstanceUid == seriesUid)
                .ToList();
            if (members.Count == 0)
            {
                continue;
            }

            var contentHash = ComputeContentHash(members);
            var provenance = members
                .Select(member => new RevisionProvenanceDraft(
                    ClinicalProvenanceEntryType.DicomInstance,
                    ExternalReference: member.SopInstanceUid,
                    ArtifactSha256: member.ChecksumSha256,
                    Detail: $"imported via {member.SourceKind} ({member.SourceLocation ?? "unspecified location"})"))
                .ToList();

            var kind = ResolveViewKind(members, seriesUid);
            var revision = await _revisionService
                .CreateDraftOnContextAsync(actor, objectId, contentHash, provenance, idempotencyKey: null, context, cancellationToken)
                .ConfigureAwait(false);
            views.Add(new ImportObjectView(kind, seriesUid, objectId, revision.RevisionId, revision.RevisionNo, revision.RevisionToken));
        }

        return views;
    }

    private async Task AddResolvedReferencesAsync(
        ClinicalActor actor,
        Guid sourceObjectId,
        ClinicalReferenceType relationType,
        StagedInstanceRecord instance,
        IReadOnlyList<StagedInstanceRecord> selected,
        Dictionary<string, string> seriesUidBySopUid,
        Dictionary<string, Guid> objectIds,
        Dictionary<string, Guid> seriesByUid,
        RadPlanDbContext context,
        CancellationToken cancellationToken)
    {
        // Targets are resolved to concrete canonical object ids: an image reference maps through
        // its series, an RT reference (structure set / plan) through the target's SOP Instance UID.
        // Unresolvable references are never silently dropped here — resolution already flagged
        // them, and only complete instances reach publish.
        var targetIds = new List<Guid>();
        foreach (var referencedUid in instance.ReferencedSopInstanceUids)
        {
            if (seriesUidBySopUid.TryGetValue(referencedUid, out var seriesUid)
                && objectIds.TryGetValue(seriesUid, out var seriesObjectId))
            {
                targetIds.Add(seriesObjectId);
                continue;
            }

            if (objectIds.TryGetValue(referencedUid, out var directObjectId))
            {
                targetIds.Add(directObjectId);
            }
        }

        // Frame-of-reference fallback: an object without resolvable SOP-level references but whose
        // frame-of-reference matches a staged IMAGE series' frame exactly still links to that
        // series. The match is on the recorded UID only — frames are never merged.
        if (targetIds.Count == 0
            && !string.IsNullOrWhiteSpace(instance.FrameOfReferenceUid))
        {
            var targetSeriesUids = selected
                .Where(row => CanonicalKindFor(row.Modality) is null
                    && string.Equals(row.FrameOfReferenceUid, instance.FrameOfReferenceUid, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(row.SeriesInstanceUid)
                    && row.SeriesInstanceUid != instance.SeriesInstanceUid)
                .Select(row => row.SeriesInstanceUid!)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            foreach (var seriesUid in targetSeriesUids)
            {
                if (objectIds.TryGetValue(seriesUid, out var seriesObjectId))
                {
                    targetIds.Add(seriesObjectId);
                    continue;
                }

                var canonical = await ResolveCanonicalSeriesObjectIdAsync(context, seriesUid, cancellationToken).ConfigureAwait(false);
                if (canonical is { } canonicalId)
                {
                    targetIds.Add(canonicalId);
                }
            }
        }

        foreach (var targetId in targetIds.Distinct())
        {
            if (targetId == sourceObjectId)
            {
                continue;
            }

            var reference = await _graphService
                .AddReferenceOnContextAsync(actor, sourceObjectId, targetId, relationType, ClinicalReferenceRole.Unspecified, context, cancellationToken)
                .ConfigureAwait(false);
            await _graphService
                .ValidateReferenceOnContextAsync(actor, reference.ReferenceId, ClinicalReferenceValidationState.Validated, context, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static async Task<Guid?> ResolveCanonicalSeriesObjectIdAsync(RadPlanDbContext context, string seriesUid, CancellationToken cancellationToken)
    {
        var objectId = await context.ClinicalObjects
            .AsNoTracking()
            .Where(record => record.Kind == ClinicalObjectKind.ImageSeries && record.DicomUid == seriesUid)
            .Select(record => (Guid?)record.ObjectId)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return objectId;
    }

    private async Task<ImportPublishResult> ReplayAsync(
        RadPlanDbContext context,
        ImportBatchRecord batch,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(idempotencyKey)
            && string.Equals(batch.PublishIdempotencyKey, idempotencyKey, StringComparison.Ordinal))
        {
            // Idempotent replay: recompute the published object views from the canonical graph.
            var uids = batch.Instances
                .SelectMany(instance => new[] { instance.SeriesInstanceUid, instance.SopInstanceUid })
                .Where(uid => !string.IsNullOrWhiteSpace(uid))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var objects = await context.ClinicalObjects
                .AsNoTracking()
                .Where(record => record.DicomUid != null && uids.Contains(record.DicomUid))
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            var views = new List<ImportObjectView>(objects.Count);
            foreach (var record in objects)
            {
                var latest = await context.ClinicalRevisions
                    .AsNoTracking()
                    .Where(row => row.ObjectId == record.ObjectId)
                    .OrderByDescending(row => row.RevisionNo)
                    .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
                if (latest is not null)
                {
                    views.Add(new ImportObjectView(record.Kind.ToString(), record.DicomUid, record.ObjectId, latest.RevisionId, latest.RevisionNo, latest.RevisionToken));
                }
            }

            return new ImportPublishResult(
                batch.BatchId, Published: true, Replayed: true, views, [],
                [new ClinicalDiagnostic("import.already_published", $"Import batch {batch.BatchId} was already published under this idempotency key; returning the published objects.")]);
        }

        throw new ClinicalConflictException(
            RadPlan.Contracts.Errors.RadPlanErrorCodes.Conflict,
            $"Import batch {batch.BatchId} is already published; present the original publish idempotency key to replay the result.");
    }

    private static IReadOnlyList<StagedInstanceRecord> SelectInstances(ImportBatchRecord batch, IReadOnlyList<Guid>? instanceIds)
    {
        if (instanceIds is null || instanceIds.Count == 0)
        {
            return batch.Instances.ToList();
        }

        var wanted = instanceIds.ToHashSet();
        return batch.Instances.Where(instance => wanted.Contains(instance.StagedInstanceId)).ToList();
    }

    private static (string IdentityOutcome, string? PlannedKind, string? PlannedUid) DescribeOutcome(StagedInstanceRecord instance)
    {
        var planned = CanonicalKindFor(instance.Modality);
        var plannedUid = planned is null ? instance.SeriesInstanceUid : instance.SopInstanceUid;
        var kindName = planned?.ToString() ?? (instance.SeriesInstanceUid is null ? null : nameof(ClinicalObjectKind.ImageSeries));
        var identityOutcome = instance.ObjectState switch
        {
            StagedObjectState.Quarantined when instance.Diagnostics.Any(d => d.Code == "import.identity_ambiguous") => "ambiguous",
            StagedObjectState.Quarantined => "quarantined",
            _ => instance.MatchedPatientId is null ? "unmatched" : "matched",
        };
        return (identityOutcome, kindName, plannedUid);
    }

    private static ClinicalObjectKind? CanonicalKindFor(string? modality) => modality?.Trim().ToUpperInvariant() switch
    {
        "RTSTRUCT" => ClinicalObjectKind.StructureSet,
        "RTPLAN" => ClinicalObjectKind.Plan,
        "RTDOSE" => ClinicalObjectKind.Dose,
        "REG" => ClinicalObjectKind.Registration,
        _ => null,
    };

    private static void TrackRegistration(ObjectRegistrationResult registration, ref int created, ref int existing)
    {
        switch (registration.Outcome)
        {
            case ObjectRegistrationOutcome.Created:
                created++;
                break;
            case ObjectRegistrationOutcome.Existing:
                existing++;
                break;
        }
    }

    private static string ResolveViewKind(IReadOnlyList<StagedInstanceRecord> members, string uid)
    {
        var owner = members.FirstOrDefault(member => member.SopInstanceUid == uid)
            ?? members.FirstOrDefault();
        if (owner is null)
        {
            return ClinicalObjectKind.ImageSeries.ToString();
        }

        return CanonicalKindFor(owner.Modality)?.ToString() ?? ClinicalObjectKind.ImageSeries.ToString();
    }

    /// <summary>Deterministic content hash over the member instances (ordered SOP UID + checksum).</summary>
    private static string ComputeContentHash(IReadOnlyList<StagedInstanceRecord> members)
    {
        var payload = string.Join("\n", members
            .OrderBy(member => member.SopInstanceUid, StringComparer.Ordinal)
            .Select(member => $"{member.SopInstanceUid ?? "<no-uid>"}:{member.ChecksumSha256}"));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    private static async Task<ImportBatchRecord> LoadBatchAsync(RadPlanDbContext context, Guid batchId, CancellationToken cancellationToken)
    {
        var batch = await context.ImportBatches
            .Include(record => record.Instances)
            .SingleOrDefaultAsync(record => record.BatchId == batchId, cancellationToken).ConfigureAwait(false)
            ?? throw new ClinicalNotFoundException($"Import batch {batchId} does not exist.");
        return batch;
    }
}
