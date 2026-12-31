using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace RadPlan.Persistence.Clinical;

/// <summary>
/// Canonical object/reference graph service (T2.1.2, ADR-013). Registers clinical objects
/// (internal UUIDs, external DICOM UIDs as typed attributes) and typed many-to-many reference
/// edges, enforcing the closed relation compatibility matrix and recording validation state
/// explicitly (unresolved/validated/invalid) instead of silently dropping bad references.
/// </summary>
public sealed class ClinicalGraphService
{
    private readonly IDbContextFactory<RadPlanDbContext> _contextFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ClinicalGraphService> _logger;

    public ClinicalGraphService(
        IDbContextFactory<RadPlanDbContext> contextFactory,
        TimeProvider timeProvider,
        ILogger<ClinicalGraphService> logger)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Registers a canonical clinical object. Idempotent for a known (kind, DICOM UID) pair; the
    /// patient must be active and must exist in the patient schema (typed internal UUID).
    /// </summary>
    public async Task<ObjectRegistrationResult> RegisterObjectAsync(
        ClinicalActor actor,
        Guid patientId,
        ClinicalObjectKind kind,
        string? logicalName = null,
        string? dicomUid = null,
        Guid? courseId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await RegisterObjectOnContextAsync(actor, patientId, kind, logicalName, dicomUid, courseId, context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Caller-context overload (T2.2.4 staged import): object registration on the caller's context.</summary>
    public async Task<ObjectRegistrationResult> RegisterObjectOnContextAsync(
        ClinicalActor actor,
        Guid patientId,
        ClinicalObjectKind kind,
        string? logicalName,
        string? dicomUid,
        Guid? courseId,
        RadPlanDbContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var normalizedUid = ClinicalReferenceRules.NormalizeDicomUid(dicomUid);
        var normalizedName = ClinicalReferenceRules.NormalizeLogicalName(logicalName);
        var now = _timeProvider.GetUtcNow();

        if (normalizedUid is not null)
        {
            var existing = await context.ClinicalObjects
                .SingleOrDefaultAsync(row => row.Kind == kind && row.DicomUid == normalizedUid, cancellationToken)
                .ConfigureAwait(false);
            if (existing is not null)
            {
                return new ObjectRegistrationResult(
                    ObjectRegistrationOutcome.Existing,
                    existing.ObjectId,
                    [new ClinicalDiagnostic("clinical_graph.object_already_registered", $"{kind} {normalizedUid} is already registered.")]);
            }
        }

        var patient = await context.Patients.FindAsync(new object[] { patientId }, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Patient {patientId} does not exist; clinical objects require an existing patient root.");
        if (patient.Status != PatientStatus.Active)
        {
            throw new InvalidOperationException(
                $"Patient {patientId} is not active (status {patient.Status}); clinical objects cannot be registered on inactive patients.");
        }

        if (courseId is not null)
        {
            _ = await context.Courses.FindAsync(new object[] { courseId.Value }, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Course {courseId} does not exist; objects must be filed under an existing course.");
        }

        var clinicalObject = new ClinicalObjectRecord
        {
            ObjectId = Guid.NewGuid(),
            PatientId = patientId,
            CourseId = courseId,
            Kind = kind,
            LogicalName = normalizedName,
            DicomUid = normalizedUid,
            CreatedAt = now,
            UpdatedAt = now,
        };
        context.ClinicalObjects.Add(clinicalObject);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // PHI redaction (review fix F1): DICOM UIDs are externally linkable identifiers — logs
        // carry the opaque object GUID and kind only.
        _logger.LogInformation(
            "Registered clinical object {ObjectId} (kind {Kind}) for patient {PatientId} by {Actor}",
            clinicalObject.ObjectId, kind, patientId, actor.Identity);
        return new ObjectRegistrationResult(ObjectRegistrationOutcome.Created, clinicalObject.ObjectId, []);
    }

    /// <summary>
    /// Adds a typed reference edge between two objects. The (source kind, relation, target kind)
    /// triple must be in the closed compatibility matrix; new edges start
    /// <see cref="ClinicalReferenceValidationState.Unresolved"/> and are validated explicitly.
    /// </summary>
    public async Task<ReferenceCreationResult> AddReferenceAsync(
        ClinicalActor actor,
        Guid sourceObjectId,
        Guid targetObjectId,
        ClinicalReferenceType relationType,
        ClinicalReferenceRole role = ClinicalReferenceRole.Unspecified,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await AddReferenceOnContextAsync(actor, sourceObjectId, targetObjectId, relationType, role, context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Caller-context overload (T2.2.4 staged import): reference edge creation on the caller's context.</summary>
    public async Task<ReferenceCreationResult> AddReferenceOnContextAsync(
        ClinicalActor actor,
        Guid sourceObjectId,
        Guid targetObjectId,
        ClinicalReferenceType relationType,
        ClinicalReferenceRole role,
        RadPlanDbContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var now = _timeProvider.GetUtcNow();

        var source = await context.ClinicalObjects.FindAsync(new object[] { sourceObjectId }, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Source object {sourceObjectId} does not exist.");
        var target = await context.ClinicalObjects.FindAsync(new object[] { targetObjectId }, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Target object {targetObjectId} does not exist.");

        if (ClinicalReferenceRules.Check(source.Kind, relationType, target.Kind) == ClinicalReferenceRules.Compatibility.Incompatible)
        {
            throw new InvalidOperationException(
                ClinicalReferenceRules.DescribeIncompatibility(source.Kind, relationType, target.Kind));
        }

        if (sourceObjectId == targetObjectId)
        {
            throw new InvalidOperationException("A clinical object cannot reference itself.");
        }

        var existing = await context.ClinicalObjectReferences
            .SingleOrDefaultAsync(
                row => row.SourceObjectId == sourceObjectId
                    && row.TargetObjectId == targetObjectId
                    && row.RelationType == relationType,
                cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            return new ReferenceCreationResult(
                existing.ValidationState == ClinicalReferenceValidationState.Unresolved
                    ? ReferenceCreationOutcome.Existing
                    : ReferenceCreationOutcome.ExistingWithState,
                existing.ReferenceId,
                existing.ValidationState,
                [new ClinicalDiagnostic("clinical_graph.reference_already_exists", $"Reference {relationType} from {sourceObjectId} to {targetObjectId} already exists.")]);
        }

        var reference = new ClinicalObjectReferenceRecord
        {
            ReferenceId = Guid.NewGuid(),
            SourceObjectId = sourceObjectId,
            TargetObjectId = targetObjectId,
            RelationType = relationType,
            Role = role,
            ValidationState = ClinicalReferenceValidationState.Unresolved,
            CreatedByIdentity = actor.Identity,
            CreatedAt = now,
            UpdatedAt = now,
        };
        context.ClinicalObjectReferences.Add(reference);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Added typed reference {ReferenceId} ({RelationType}) from {SourceObjectId} to {TargetObjectId} by {Actor}",
            reference.ReferenceId, relationType, sourceObjectId, targetObjectId, actor.Identity);
        return new ReferenceCreationResult(ReferenceCreationOutcome.Created, reference.ReferenceId, reference.ValidationState, []);
    }

    /// <summary>
    /// Records an explicit validation decision for a reference. References are never silently
    /// dropped: an incompatible/missing target is recorded as
    /// <see cref="ClinicalReferenceValidationState.Invalid"/> and surfaces in the workspace.
    /// </summary>
    public async Task<ReferenceValidationResult> ValidateReferenceAsync(
        ClinicalActor actor,
        Guid referenceId,
        ClinicalReferenceValidationState validationState,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (validationState == ClinicalReferenceValidationState.Unresolved)
        {
            throw new InvalidOperationException(
                "A validation decision must be 'validated' or 'invalid'; 'unresolved' is the initial state, not a decision.");
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await ValidateReferenceOnContextAsync(actor, referenceId, validationState, context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Caller-context overload (T2.2.4 staged import): reference validation on the caller's context.</summary>
    public async Task<ReferenceValidationResult> ValidateReferenceOnContextAsync(
        ClinicalActor actor,
        Guid referenceId,
        ClinicalReferenceValidationState validationState,
        RadPlanDbContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (validationState == ClinicalReferenceValidationState.Unresolved)
        {
            throw new InvalidOperationException(
                "A validation decision must be 'validated' or 'invalid'; 'unresolved' is the initial state, not a decision.");
        }

        var now = _timeProvider.GetUtcNow();

        var reference = await context.ClinicalObjectReferences
            .FindAsync(new object[] { referenceId }, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Reference {referenceId} does not exist.");

        reference.ValidationState = validationState;
        reference.UpdatedAt = now;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Reference {ReferenceId} validated as {ValidationState} by {Actor}",
            referenceId, validationState, actor.Identity);
        return new ReferenceValidationResult(referenceId, validationState, []);
    }

    /// <summary>Lists all typed edges referencing the object in either direction.</summary>
    public async Task<IReadOnlyList<ClinicalGraphEdge>> ListReferencesAsync(
        Guid objectId,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var rows = await context.ClinicalObjectReferences
            .AsNoTracking()
            .Where(row => row.SourceObjectId == objectId || row.TargetObjectId == objectId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return rows
            .Select(row => new ClinicalGraphEdge(
                row.ReferenceId,
                row.SourceObjectId,
                row.TargetObjectId,
                row.RelationType,
                row.Role,
                row.ValidationState))
            .ToList();
    }

    /// <summary>
    /// Builds the navigation projection of the canonical graph for a patient (ADR-013): all
    /// objects plus their typed edges. Consumers compute the classic RT tree and unresolved
    /// references from this projection.
    /// </summary>
    public async Task<PatientClinicalGraph> BuildPatientGraphAsync(
        Guid patientId,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var objectRows = await context.ClinicalObjects
            .AsNoTracking()
            .Where(row => row.PatientId == patientId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var objectIds = objectRows.Select(row => row.ObjectId).ToHashSet();
        var referenceRows = objectIds.Count == 0
            ? []
            : await context.ClinicalObjectReferences
                .AsNoTracking()
                .Where(row => objectIds.Contains(row.SourceObjectId) && objectIds.Contains(row.TargetObjectId))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

        return new PatientClinicalGraph(
            patientId,
            objectRows
                .Select(row => new ClinicalGraphNode(row.ObjectId, row.Kind, row.LogicalName, row.DicomUid, row.CourseId))
                .ToList(),
            referenceRows
                .Select(row => new ClinicalGraphEdge(
                    row.ReferenceId, row.SourceObjectId, row.TargetObjectId, row.RelationType, row.Role, row.ValidationState))
                .ToList());
    }
}
