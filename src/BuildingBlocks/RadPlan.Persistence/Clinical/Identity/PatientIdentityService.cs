using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace RadPlan.Persistence.Clinical;

/// <summary>
/// Patient/course identity and reconciliation service (T2.1.1). Owns the <c>patient</c> schema
/// identity tables and the <c>imaging</c> schema study/series anchors. Ambiguous identity is
/// never merged silently: binding collisions produce explicit
/// <see cref="PatientIdentityConflictRecord"/> rows, resolution is a positive actor decision, and
/// every mutation carries an explicit <see cref="ClinicalActor"/>.
/// </summary>
public sealed class PatientIdentityService
{
    private readonly IDbContextFactory<RadPlanDbContext> _contextFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PatientIdentityService> _logger;

    public PatientIdentityService(
        IDbContextFactory<RadPlanDbContext> contextFactory,
        TimeProvider timeProvider,
        ILogger<PatientIdentityService> logger)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Registers a patient identity. Idempotent for a known <c>(issuer, identifier)</c>; refuses
    /// (without any mutation) while an open conflict makes the identity ambiguous.
    /// </summary>
    public async Task<PatientRegistrationResult> RegisterPatientAsync(
        ClinicalActor actor,
        string issuer,
        string identifier,
        string? displayLabel = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await RegisterPatientOnContextAsync(actor, issuer, identifier, displayLabel, context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Caller-context overload (T2.2.4 staged import): runs the registration on the caller's
    /// context so a multi-service clinical mutation can commit atomically in one transaction.
    /// </summary>
    public async Task<PatientRegistrationResult> RegisterPatientOnContextAsync(
        ClinicalActor actor,
        string issuer,
        string identifier,
        string? displayLabel,
        RadPlanDbContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var normalizedIdentifier = PatientIdentityRules.NormalizeIdentifier(identifier);
        var normalizedIssuer = PatientIdentityRules.NormalizeIssuer(issuer);
        var now = _timeProvider.GetUtcNow();

        // An open conflict makes the identity ambiguous regardless of any existing binding:
        // registering must never silently resolve or duplicate an identity under reconciliation.
        var openConflict = await FindOpenConflictAsync(context, normalizedIssuer, normalizedIdentifier, cancellationToken).ConfigureAwait(false);
        if (openConflict is not null)
        {
            // PHI redaction (review fix F1): the (issuer, identifier) pair is an MRN-level direct
            // identifier — logs carry opaque GUIDs only; the full identity stays in the returned
            // diagnostics (they reach the authorized caller, not the log pipeline).
            _logger.LogWarning(
                "Refused patient registration for an ambiguous identity (actor {Actor}); open conflict {ConflictId}",
                actor.Identity, openConflict.ConflictId);
            return new PatientRegistrationResult(
                PatientRegistrationOutcome.Ambiguous,
                null,
                openConflict.ConflictId,
                [new ClinicalDiagnostic(
                    "patient_identity.ambiguous",
                    $"Identity '{FormatIdentity(normalizedIssuer, normalizedIdentifier)}' has an open reconciliation conflict ({openConflict.ConflictId}); resolve the conflict before registering.")]);
        }

        var bound = await context.PatientIdentifiers
            .SingleOrDefaultAsync(row => row.Issuer == normalizedIssuer && row.Identifier == normalizedIdentifier, cancellationToken)
            .ConfigureAwait(false);
        if (bound is not null)
        {
            return new PatientRegistrationResult(
                PatientRegistrationOutcome.Existing,
                bound.PatientId,
                null,
                [new ClinicalDiagnostic("patient_identity.already_registered", $"Identity '{FormatIdentity(normalizedIssuer, normalizedIdentifier)}' is already registered.")]);
        }

        var patient = new PatientRecord
        {
            PatientId = Guid.NewGuid(),
            Status = PatientStatus.Active,
            DisplayLabel = string.IsNullOrWhiteSpace(displayLabel) ? null : displayLabel.Trim(),
            CreatedAt = now,
            UpdatedAt = now,
        };
        context.Patients.Add(patient);
        context.PatientIdentifiers.Add(new PatientIdentifierRecord
        {
            IdentifierId = Guid.NewGuid(),
            PatientId = patient.PatientId,
            Issuer = normalizedIssuer,
            Identifier = normalizedIdentifier,
            CreatedAt = now,
            UpdatedAt = now,
        });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("Registered patient {PatientId} by {Actor}",
            patient.PatientId, actor.Identity);
        return new PatientRegistrationResult(
            PatientRegistrationOutcome.Created,
            patient.PatientId,
            null,
            []);
    }

    /// <summary>
    /// Attaches an additional identifier to a patient. If the identifier is bound to a different
    /// patient, an explicit conflict is recorded and neither patient is modified.
    /// </summary>
    public async Task<IdentifierAttachmentResult> AttachIdentifierAsync(
        ClinicalActor actor,
        Guid patientId,
        string issuer,
        string identifier,
        string? incomingDetail = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var normalizedIdentifier = PatientIdentityRules.NormalizeIdentifier(identifier);
        var normalizedIssuer = PatientIdentityRules.NormalizeIssuer(issuer);
        var now = _timeProvider.GetUtcNow();

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await RequireActivePatientAsync(context, patientId, cancellationToken).ConfigureAwait(false);

        var bound = await context.PatientIdentifiers
            .SingleOrDefaultAsync(row => row.Issuer == normalizedIssuer && row.Identifier == normalizedIdentifier, cancellationToken)
            .ConfigureAwait(false);

        switch (PatientIdentityRules.DecideBinding(bound?.PatientId, patientId))
        {
            case PatientIdentityRules.BindingDecision.AlreadyBound:
                return new IdentifierAttachmentResult(
                    IdentifierAttachmentOutcome.AlreadyAttached,
                    patientId,
                    null,
                    [new ClinicalDiagnostic("patient_identity.already_bound", $"Identity '{FormatIdentity(normalizedIssuer, normalizedIdentifier)}' is already bound to patient {patientId}.")]);

            case PatientIdentityRules.BindingDecision.Ambiguous:
                var conflict = new PatientIdentityConflictRecord
                {
                    ConflictId = Guid.NewGuid(),
                    Issuer = normalizedIssuer,
                    Identifier = normalizedIdentifier,
                    ExistingPatientId = bound!.PatientId,
                    IncomingPatientId = patientId,
                    IncomingDetail = string.IsNullOrWhiteSpace(incomingDetail) ? null : incomingDetail.Trim(),
                    Status = IdentityConflictStatus.Open,
                    CreatedAt = now,
                    UpdatedAt = now,
                };
                context.PatientIdentityConflicts.Add(conflict);
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

                // PHI redaction (review fix F1): opaque IDs only in logs; the identity itself is
                // never an argument and the placeholder text names no identifier value.
                _logger.LogWarning(
                    "Recorded identity conflict {ConflictId}: bound to {ExistingPatientId}, claimed by {IncomingPatientId} (actor {Actor})",
                    conflict.ConflictId, bound.PatientId, patientId, actor.Identity);
                return new IdentifierAttachmentResult(
                    IdentifierAttachmentOutcome.ConflictRecorded,
                    patientId,
                    conflict.ConflictId,
                    [new ClinicalDiagnostic(
                        "patient_identity.conflict_recorded",
                        $"Identity '{FormatIdentity(normalizedIssuer, normalizedIdentifier)}' is already bound to patient {bound.PatientId}; conflict {conflict.ConflictId} was recorded. No binding was changed.")]);

            default:
                context.PatientIdentifiers.Add(new PatientIdentifierRecord
                {
                    IdentifierId = Guid.NewGuid(),
                    PatientId = patientId,
                    Issuer = normalizedIssuer,
                    Identifier = normalizedIdentifier,
                    CreatedAt = now,
                    UpdatedAt = now,
                });
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

                _logger.LogInformation("Attached identity to patient {PatientId} by {Actor}",
                    patientId, actor.Identity);
                return new IdentifierAttachmentResult(IdentifierAttachmentOutcome.Attached, patientId, null, []);
        }
    }

    /// <summary>
    /// Resolves an <c>(issuer, identifier)</c> to a patient. While a conflict for the identity is
    /// open the result is <see cref="IdentityLookupOutcome.Ambiguous"/> — callers must not treat
    /// either candidate as authoritative.
    /// </summary>
    public async Task<IdentityLookupResult> ResolveIdentityAsync(
        string issuer,
        string identifier,
        CancellationToken cancellationToken = default)
    {
        var normalizedIdentifier = PatientIdentityRules.NormalizeIdentifier(identifier);
        var normalizedIssuer = PatientIdentityRules.NormalizeIssuer(issuer);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await ResolveIdentityOnContextAsync(issuer, identifier, context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Caller-context overload (T2.2.4 staged import): identity lookup on the caller's context.</summary>
    public async Task<IdentityLookupResult> ResolveIdentityOnContextAsync(
        string issuer,
        string identifier,
        RadPlanDbContext context,
        CancellationToken cancellationToken = default)
    {
        var normalizedIdentifier = PatientIdentityRules.NormalizeIdentifier(identifier);
        var normalizedIssuer = PatientIdentityRules.NormalizeIssuer(issuer);

        var bound = await context.PatientIdentifiers
            .AsNoTracking()
            .SingleOrDefaultAsync(row => row.Issuer == normalizedIssuer && row.Identifier == normalizedIdentifier, cancellationToken)
            .ConfigureAwait(false);
        var openConflict = await FindOpenConflictAsync(context, normalizedIssuer, normalizedIdentifier, cancellationToken)
            .ConfigureAwait(false);

        return PatientIdentityRules.DecideLookup(bound is not null, openConflict is not null) switch
        {
            IdentityLookupOutcome.Matched => new IdentityLookupResult(IdentityLookupOutcome.Matched, bound!.PatientId, null, []),
            IdentityLookupOutcome.Ambiguous => new IdentityLookupResult(
                IdentityLookupOutcome.Ambiguous,
                null,
                openConflict!.ConflictId,
                [new ClinicalDiagnostic(
                    "patient_identity.ambiguous",
                    $"Identity '{FormatIdentity(normalizedIssuer, normalizedIdentifier)}' has an open reconciliation conflict ({openConflict.ConflictId}); resolve the conflict before clinical use.")]),
            _ => new IdentityLookupResult(IdentityLookupOutcome.Unmatched, null, null, []),
        };
    }

    /// <summary>
    /// Merges a source patient into an active target patient: identifiers and courses are
    /// re-pointed, open conflicts involving the source are resolved and the source is marked
    /// merged. Duplicates on the target are dropped with explicit diagnostics — never silently.
    /// </summary>
    public async Task<PatientMergeResult> MergePatientsAsync(
        ClinicalActor actor,
        Guid sourcePatientId,
        Guid targetPatientId,
        string? justification = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var problems = PatientIdentityRules.ValidateMerge(sourcePatientId, targetPatientId);
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(string.Join(' ', problems));
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var (source, target) = await RequireMergePairAsync(context, sourcePatientId, targetPatientId, cancellationToken).ConfigureAwait(false);

        // Review fix F5 (fail closed): a merge must never orphan clinical graph anchors.
        // Repointing of clinical_objects/studies/series is a dedicated F2.x capability; until it
        // exists, a patient that already anchors clinical objects or imaging studies refuses the
        // merge with an actionable diagnostic instead of leaving them attached to a merged
        // (inactive) patient that can no longer receive clinical data.
        var sourceHasAnchors = await context.ClinicalObjects.AnyAsync(row => row.PatientId == sourcePatientId, cancellationToken).ConfigureAwait(false)
            || await context.Studies.AnyAsync(row => row.PatientId == sourcePatientId, cancellationToken).ConfigureAwait(false);
        var targetHasAnchors = await context.ClinicalObjects.AnyAsync(row => row.PatientId == targetPatientId, cancellationToken).ConfigureAwait(false)
            || await context.Studies.AnyAsync(row => row.PatientId == targetPatientId, cancellationToken).ConfigureAwait(false);
        if (sourceHasAnchors || targetHasAnchors)
        {
            var anchoredSide = sourceHasAnchors && targetHasAnchors
                ? "both the source and the target patient"
                : sourceHasAnchors ? "the source patient" : "the target patient";
            throw new ClinicalConflictException(
                RadPlan.Contracts.Errors.RadPlanErrorCodes.Conflict,
                $"Merge refused: {anchoredSide} anchors clinical objects or imaging studies. " +
                "Merging would leave those anchors attached to an inactive patient; re-point the clinical graph to the surviving patient first (dedicated repoint capability is planned with F2.x), then merge the identity records.");
        }

        var diagnostics = new List<ClinicalDiagnostic>();
        var now = _timeProvider.GetUtcNow();

        var sourceIdentifiers = await context.PatientIdentifiers
            .Where(row => row.PatientId == sourcePatientId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var targetIdentitySet = (await context.PatientIdentifiers
                .Where(row => row.PatientId == targetPatientId)
                .ToListAsync(cancellationToken).ConfigureAwait(false))
            .Select(row => (row.Issuer, row.Identifier))
            .ToHashSet();

        var repointedIdentifiers = 0;
        var droppedDuplicates = new List<string>();
        foreach (var identifier in sourceIdentifiers)
        {
            if (targetIdentitySet.Contains((identifier.Issuer, identifier.Identifier)))
            {
                context.PatientIdentifiers.Remove(identifier);
                droppedDuplicates.Add(FormatIdentity(identifier.Issuer, identifier.Identifier));
                diagnostics.Add(new ClinicalDiagnostic(
                    "patient_identity.duplicate_identifier_dropped",
                    $"Source patient already-registered identity '{FormatIdentity(identifier.Issuer, identifier.Identifier)}' duplicates the target patient binding and was removed with the merge."));
            }
            else
            {
                identifier.PatientId = targetPatientId;
                identifier.UpdatedAt = now;
                repointedIdentifiers++;
            }
        }

        var sourceCourses = await context.Courses
            .Where(row => row.PatientId == sourcePatientId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var targetCourseLabels = (await context.Courses
                .Where(row => row.PatientId == targetPatientId)
                .ToListAsync(cancellationToken).ConfigureAwait(false))
            .Select(row => row.Label)
            .ToHashSet(StringComparer.Ordinal);

        var repointedCourses = 0;
        foreach (var course in sourceCourses)
        {
            if (targetCourseLabels.Contains(course.Label))
            {
                context.Courses.Remove(course);
                diagnostics.Add(new ClinicalDiagnostic(
                    "patient_identity.duplicate_course_dropped",
                    $"Source course '{course.Label}' duplicates a target course label and was removed with the merge; verify course content before clinical use."));
            }
            else
            {
                course.PatientId = targetPatientId;
                course.UpdatedAt = now;
                repointedCourses++;
            }
        }

        var openConflicts = await context.PatientIdentityConflicts
            .Where(row => row.Status == IdentityConflictStatus.Open
                && (row.ExistingPatientId == sourcePatientId || row.IncomingPatientId == sourcePatientId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var conflict in openConflicts)
        {
            conflict.Status = IdentityConflictStatus.Merged;
            conflict.ResolvedPatientId = targetPatientId;
            conflict.ResolvedBy = actor.Identity;
            conflict.ResolvedAt = now;
            conflict.UpdatedAt = now;
        }

        source.Status = PatientStatus.Merged;
        source.MergedIntoPatientId = targetPatientId;
        source.UpdatedAt = now;
        target.UpdatedAt = now;

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Merged patient {SourcePatientId} into {TargetPatientId} by {Actor}: {RepointedCount} identifiers repointed, {CourseCount} courses repointed, {ConflictCount} conflicts resolved",
            sourcePatientId, targetPatientId, actor.Identity, repointedIdentifiers, repointedCourses, openConflicts.Count);
        return new PatientMergeResult(
            sourcePatientId,
            targetPatientId,
            repointedIdentifiers,
            droppedDuplicates,
            repointedCourses,
            diagnostics);
    }

    /// <summary>
    /// Resolves an identity conflict with an explicit decision. A merge resolution merges the two
    /// conflicting patients into the selected survivor; the decision, actor and note are recorded
    /// on the conflict row.
    /// </summary>
    public async Task<ConflictResolutionResult> ResolveConflictAsync(
        ClinicalActor actor,
        Guid conflictId,
        IdentityConflictResolution resolution,
        Guid? targetPatientId = null,
        string? note = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var conflict = await context.PatientIdentityConflicts
            .SingleOrDefaultAsync(row => row.ConflictId == conflictId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Identity conflict {conflictId} does not exist.");
        if (conflict.Status != IdentityConflictStatus.Open)
        {
            throw new InvalidOperationException(
                $"Identity conflict {conflictId} is already resolved ({conflict.Status}); a resolution decision must be recorded exactly once.");
        }

        var problems = PatientIdentityRules.ValidateConflictResolution(
            resolution, conflict.ExistingPatientId, conflict.IncomingPatientId, targetPatientId);
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(string.Join(' ', problems));
        }

        var now = _timeProvider.GetUtcNow();
        var diagnostics = new List<ClinicalDiagnostic>();
        PatientMergeResult? merge = null;
        Guid? resolvedPatientId = null;

        switch (resolution)
        {
            case IdentityConflictResolution.Merge:
                var loser = targetPatientId == conflict.ExistingPatientId
                    ? conflict.IncomingPatientId!.Value
                    : conflict.ExistingPatientId;
                merge = await MergePatientsAsync(actor, loser, targetPatientId!.Value, justification: note, cancellationToken)
                    .ConfigureAwait(false);
                diagnostics.AddRange(merge.Diagnostics);
                resolvedPatientId = targetPatientId;
                break;

            case IdentityConflictResolution.KeepSeparate:
                diagnostics.Add(new ClinicalDiagnostic(
                    "patient_identity.kept_separate",
                    $"Patients {conflict.ExistingPatientId} and {conflict.IncomingPatientId?.ToString() ?? "(unrecorded)"} were kept separate; the identifier stays bound to patient {conflict.ExistingPatientId}."));
                break;

            case IdentityConflictResolution.ResolvedOther:
                diagnostics.Add(new ClinicalDiagnostic(
                    "patient_identity.resolved_other",
                    "Conflict closed with an explicitly recorded non-merge outcome."));
                if (targetPatientId is not null)
                {
                    resolvedPatientId = targetPatientId;
                }

                break;
        }

        conflict.Status = resolution switch
        {
            IdentityConflictResolution.Merge => IdentityConflictStatus.Merged,
            IdentityConflictResolution.KeepSeparate => IdentityConflictStatus.KeptSeparate,
            _ => IdentityConflictStatus.ResolvedOther,
        };
        conflict.ResolvedPatientId = resolvedPatientId;
        conflict.ResolvedBy = actor.Identity;
        conflict.ResolvedAt = now;
        conflict.ResolutionNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        conflict.UpdatedAt = now;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Resolved identity conflict {ConflictId} with {Resolution} by {Actor}",
            conflictId, resolution, actor.Identity);
        return new ConflictResolutionResult(conflictId, conflict.Status, resolvedPatientId, merge, diagnostics);
    }

    /// <summary>Registers a course for an active patient. Course labels are unique per patient.</summary>
    public async Task<CourseRegistrationResult> RegisterCourseAsync(
        ClinicalActor actor,
        Guid patientId,
        string label,
        string? intent = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var normalizedLabel = PatientIdentityRules.NormalizeCourseLabel(label);
        var now = _timeProvider.GetUtcNow();

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await RequireActivePatientAsync(context, patientId, cancellationToken).ConfigureAwait(false);

        var duplicate = await context.Courses
            .AnyAsync(row => row.PatientId == patientId && row.Label == normalizedLabel, cancellationToken).ConfigureAwait(false);
        if (duplicate)
        {
            throw new InvalidOperationException(
                $"Patient {patientId} already has a course labelled '{normalizedLabel}'; course labels are unique within a patient.");
        }

        var course = new CourseRecord
        {
            CourseId = Guid.NewGuid(),
            PatientId = patientId,
            Label = normalizedLabel,
            Intent = string.IsNullOrWhiteSpace(intent) ? null : intent.Trim(),
            Status = CourseStatus.Active,
            CreatedAt = now,
            UpdatedAt = now,
        };
        context.Courses.Add(course);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("Registered course {CourseId} for patient {PatientId} by {Actor}",
            course.CourseId, patientId, actor.Identity);
        return new CourseRegistrationResult(course.CourseId, []);
    }

    /// <summary>
    /// Registers a DICOM study anchor for an active patient. Idempotent on the study instance UID.
    /// The patient reference is a typed internal UUID (no cross-schema foreign key).
    /// </summary>
    public async Task<StudyRegistrationResult> CreateStudyAsync(
        ClinicalActor actor,
        Guid patientId,
        string studyInstanceUid,
        DateTimeOffset? studyDate = null,
        string? description = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await CreateStudyOnContextAsync(actor, patientId, studyInstanceUid, studyDate, description, context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Caller-context overload (T2.2.4 staged import): study anchor upsert on the caller's context.</summary>
    public async Task<StudyRegistrationResult> CreateStudyOnContextAsync(
        ClinicalActor actor,
        Guid patientId,
        string studyInstanceUid,
        DateTimeOffset? studyDate,
        string? description,
        RadPlanDbContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var normalizedUid = RequireDicomUid(studyInstanceUid, nameof(studyInstanceUid));
        var now = _timeProvider.GetUtcNow();

        var existing = await context.Studies
            .SingleOrDefaultAsync(row => row.StudyInstanceUid == normalizedUid, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return new StudyRegistrationResult(
                StudyRegistrationOutcome.Existing,
                existing.StudyId,
                [new ClinicalDiagnostic("patient_identity.study_already_registered", $"Study {normalizedUid} is already registered.")]);
        }

        await RequireActivePatientAsync(context, patientId, cancellationToken).ConfigureAwait(false);

        var study = new StudyRecord
        {
            StudyId = Guid.NewGuid(),
            PatientId = patientId,
            StudyInstanceUid = normalizedUid,
            StudyDate = studyDate,
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            CreatedAt = now,
            UpdatedAt = now,
        };
        context.Studies.Add(study);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // PHI redaction (review fix F1): DICOM instance UIDs are externally linkable identifiers —
        // logs carry the opaque study GUID only.
        _logger.LogInformation("Registered study {StudyId} for patient {PatientId} by {Actor}",
            study.StudyId, patientId, actor.Identity);
        return new StudyRegistrationResult(StudyRegistrationOutcome.Created, study.StudyId, []);
    }

    /// <summary>
    /// Registers a DICOM series anchor under a study. Idempotent on the series instance UID. The
    /// frame of reference is stored explicitly and never inferred.
    /// </summary>
    public async Task<SeriesRegistrationResult> CreateSeriesAsync(
        ClinicalActor actor,
        Guid studyId,
        string seriesInstanceUid,
        string modality,
        string? frameOfReferenceUid = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await CreateSeriesOnContextAsync(actor, studyId, seriesInstanceUid, modality, frameOfReferenceUid, context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Caller-context overload (T2.2.4 staged import): series anchor upsert on the caller's context.</summary>
    public async Task<SeriesRegistrationResult> CreateSeriesOnContextAsync(
        ClinicalActor actor,
        Guid studyId,
        string seriesInstanceUid,
        string modality,
        string? frameOfReferenceUid,
        RadPlanDbContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var normalizedUid = RequireDicomUid(seriesInstanceUid, nameof(seriesInstanceUid));
        var normalizedModality = RequireModality(modality);
        var now = _timeProvider.GetUtcNow();

        var existing = await context.Series
            .SingleOrDefaultAsync(row => row.SeriesInstanceUid == normalizedUid, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return new SeriesRegistrationResult(
                SeriesRegistrationOutcome.Existing,
                existing.SeriesId,
                [new ClinicalDiagnostic("patient_identity.series_already_registered", $"Series {normalizedUid} is already registered.")]);
        }

        var study = await context.Studies.AsNoTracking().SingleOrDefaultAsync(row => row.StudyId == studyId, cancellationToken).ConfigureAwait(false)
            ?? throw new ClinicalNotFoundException($"Study {studyId} does not exist; series must be registered under an existing study.");

        // Review fix F5: transitive patient-currency check. The study's owning patient must be
        // active — after a merge the source patient is inactive/merged, so no further clinical
        // data (series) can silently accumulate under the retired anchor. (Covers rows created
        // before the merge guard existed or through direct data operations.)
        var owningPatient = await context.Patients.AsNoTracking().SingleOrDefaultAsync(row => row.PatientId == study.PatientId, cancellationToken).ConfigureAwait(false);
        if (owningPatient is null)
        {
            throw new ClinicalConflictException(
                RadPlan.Contracts.Errors.RadPlanErrorCodes.Conflict,
                $"Study {studyId} references patient {study.PatientId} which does not exist; the imaging anchor graph is inconsistent.");
        }

        if (owningPatient.Status != PatientStatus.Active)
        {
            throw new ClinicalConflictException(
                RadPlan.Contracts.Errors.RadPlanErrorCodes.Conflict,
                $"Study {studyId} belongs to patient {study.PatientId} which is not active (status {owningPatient.Status}); series cannot be added to studies of inactive or merged patients. Re-point the study to the surviving patient first.");
        }

        var series = new SeriesRecord
        {
            SeriesId = Guid.NewGuid(),
            StudyId = studyId,
            SeriesInstanceUid = normalizedUid,
            Modality = normalizedModality,
            FrameOfReferenceUid = string.IsNullOrWhiteSpace(frameOfReferenceUid) ? null : frameOfReferenceUid.Trim(),
            CreatedAt = now,
            UpdatedAt = now,
        };
        context.Series.Add(series);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // PHI redaction (review fix F1): the series UID is externally linkable — logs carry the
        // opaque series/study GUIDs only.
        _logger.LogInformation("Registered series {SeriesId} (modality {Modality}) under study {StudyId} by {Actor}",
            series.SeriesId, normalizedModality, studyId, actor.Identity);
        return new SeriesRegistrationResult(SeriesRegistrationOutcome.Created, series.SeriesId, []);
    }

    private async Task<PatientIdentityConflictRecord?> FindOpenConflictAsync(
        RadPlanDbContext context,
        string issuer,
        string identifier,
        CancellationToken cancellationToken) =>
        await context.PatientIdentityConflicts
            .SingleOrDefaultAsync(
                row => row.Issuer == issuer && row.Identifier == identifier && row.Status == IdentityConflictStatus.Open,
                cancellationToken)
            .ConfigureAwait(false);

    private async Task RequireActivePatientAsync(RadPlanDbContext context, Guid patientId, CancellationToken cancellationToken)
    {
        var patient = await context.Patients.FindAsync(new object[] { patientId }, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Patient {patientId} does not exist.");
        if (patient.Status != PatientStatus.Active)
        {
            throw new InvalidOperationException(
                $"Patient {patientId} is not active (status {patient.Status}{(patient.MergedIntoPatientId is null ? string.Empty : $", merged into {patient.MergedIntoPatientId}")}); clinical mutations on inactive patients are refused.");
        }
    }

    private async Task<(PatientRecord Source, PatientRecord Target)> RequireMergePairAsync(
        RadPlanDbContext context,
        Guid sourcePatientId,
        Guid targetPatientId,
        CancellationToken cancellationToken)
    {
        var source = await context.Patients.FindAsync(new object[] { sourcePatientId }, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Merge source patient {sourcePatientId} does not exist.");
        var target = await context.Patients.FindAsync(new object[] { targetPatientId }, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Merge target patient {targetPatientId} does not exist.");

        if (source.Status != PatientStatus.Active)
        {
            throw new InvalidOperationException(
                $"Merge source patient {sourcePatientId} is not active (status {source.Status}); only active patients can be merged away.");
        }

        if (target.Status != PatientStatus.Active)
        {
            throw new InvalidOperationException(
                $"Merge target patient {targetPatientId} is not active (status {target.Status}); clinical state cannot be merged into an inactive patient.");
        }

        return (source, target);
    }

    private static string RequireDicomUid(string uid, string parameterName)
    {
        var normalized = uid?.Trim();
        if (!PatientIdentityRules.IsPlausibleDicomUid(normalized))
        {
            throw new ArgumentException(
                $"'{uid}' is not a plausible DICOM UID (digits separated by dots, at most 64 characters, no leading zeros).",
                parameterName);
        }

        return normalized!;
    }

    private static string RequireModality(string modality)
    {
        var normalized = modality?.Trim();
        if (string.IsNullOrEmpty(normalized) || normalized.Length > 16)
        {
            throw new ArgumentException($"'{modality}' is not a valid DICOM modality code (1-16 characters).", nameof(modality));
        }

        return normalized;
    }

    private static string FormatIdentity(string issuer, string identifier) =>
        issuer.Length == 0 ? identifier : $"{issuer}/{identifier}";
}
