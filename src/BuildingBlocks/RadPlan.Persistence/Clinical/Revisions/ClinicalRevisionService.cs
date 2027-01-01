using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace RadPlan.Persistence.Clinical;

/// <summary>
/// Immutable revision service (T2.1.3, ADR-007): draft/in-review/approved lifecycle, content
/// hashes, append-only provenance manifests and optimistic revision tokens (token wire semantics
/// land with T2.1.5). Approved revisions cannot be overwritten — the service refuses invalid
/// transitions and the database guard trigger rejects any UPDATE/DELETE on approved rows.
/// </summary>
public sealed class ClinicalRevisionService
{
    private readonly IDbContextFactory<RadPlanDbContext> _contextFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ClinicalRevisionService> _logger;

    public ClinicalRevisionService(
        IDbContextFactory<RadPlanDbContext> contextFactory,
        TimeProvider timeProvider,
        ILogger<ClinicalRevisionService> logger)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Creates a new draft revision of a clinical object with its provenance manifest. The
    /// revision number is assigned server-side (max+1). Idempotent per idempotency key.
    /// </summary>
    /// <param name="contentHash">SHA-256 over the canonical revision content (caller-computed over its representation).</param>
    /// <param name="provenance">Typed provenance entries recorded once, append-only.</param>
    public async Task<RevisionCreationResult> CreateDraftAsync(
        ClinicalActor actor,
        Guid objectId,
        string contentHash,
        IReadOnlyList<RevisionProvenanceDraft> provenance,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(provenance);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await CreateDraftOnContextAsync(actor, objectId, contentHash, provenance, idempotencyKey, context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Caller-context overload (T2.2.4 staged import): draft creation on the caller's context.</summary>
    public async Task<RevisionCreationResult> CreateDraftOnContextAsync(
        ClinicalActor actor,
        Guid objectId,
        string contentHash,
        IReadOnlyList<RevisionProvenanceDraft> provenance,
        string? idempotencyKey,
        RadPlanDbContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(provenance);
        var normalizedHash = ClinicalRevisionRules.RequireContentHash(contentHash, nameof(contentHash));
        var now = _timeProvider.GetUtcNow();

        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            var replayed = await context.ClinicalRevisions
                .SingleOrDefaultAsync(row => row.IdempotencyKey == idempotencyKey, cancellationToken)
                .ConfigureAwait(false);
            if (replayed is not null)
            {
                // Idempotent replay carries a fingerprint (review fix F8): a replay is only
                // returned when the durable operation is the SAME create (same object, same
                // content). A reused key with different intent is an actionable 409, never a
                // silent replay of unrelated content.
                return IdempotentReplayResult(idempotencyKey, replayed, objectId, normalizedHash);
            }
        }

        var clinicalObject = await context.ClinicalObjects.FindAsync(new object[] { objectId }, cancellationToken).ConfigureAwait(false)
            ?? throw new ClinicalNotFoundException($"Clinical object {objectId} does not exist; revisions require a registered object.");

        var nextRevisionNo = await context.ClinicalRevisions
            .Where(row => row.ObjectId == objectId)
            .MaxAsync(row => (int?)row.RevisionNo, cancellationToken).ConfigureAwait(false) ?? 0;
        nextRevisionNo++;

        var revisionId = Guid.NewGuid();
        var manifestEntries = new List<RevisionProvenanceRecord>();
        var provenanceNo = 0;
        foreach (var draft in provenance)
        {
            provenanceNo++;
            manifestEntries.Add(new RevisionProvenanceRecord
            {
                ProvenanceId = Guid.NewGuid(),
                RevisionId = revisionId,
                ProvenanceNo = provenanceNo,
                EntryType = draft.EntryType,
                ExternalReference = string.IsNullOrWhiteSpace(draft.ExternalReference) ? null : draft.ExternalReference.Trim(),
                ReferencedRevisionId = draft.ReferencedRevisionId,
                ArtifactSha256 = string.IsNullOrWhiteSpace(draft.ArtifactSha256) ? null : draft.ArtifactSha256.Trim().ToLowerInvariant(),
                Detail = string.IsNullOrWhiteSpace(draft.Detail) ? null : draft.Detail.Trim(),
                CreatedAt = now,
            });
        }

        var manifestHash = ClinicalRevisionRules.ComputeProvenanceManifestHash(manifestEntries);
        var revision = new ClinicalRevisionRecord
        {
            RevisionId = revisionId,
            ObjectId = objectId,
            RevisionNo = nextRevisionNo,
            Status = ClinicalRevisionStatus.Draft,
            ContentHash = normalizedHash,
            ProvenanceManifestHash = manifestHash,
            RevisionToken = ClinicalRevisionRules.ComputeRevisionToken(nextRevisionNo, normalizedHash),
            IdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim(),
            CreatedByIdentity = actor.Identity,
            CreatedAt = now,
            UpdatedAt = now,
        };
        context.ClinicalRevisions.Add(revision);
        context.RevisionProvenance.AddRange(manifestEntries);
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (IsIdempotencyKeyViolation(exception))
        {
            // Two creators raced on the same idempotency key: the unique index admitted exactly
            // one. Re-read the winner and apply the same fingerprint rule as the pre-check.
            var winner = await context.ClinicalRevisions
                .AsNoTracking()
                .SingleOrDefaultAsync(row => row.IdempotencyKey == idempotencyKey!.Trim(), cancellationToken)
                .ConfigureAwait(false)
                ?? throw new ClinicalConflictException(
                    RadPlan.Contracts.Errors.RadPlanErrorCodes.Conflict,
                    $"Idempotency key '{idempotencyKey}' was applied concurrently but no replayable revision is visible; retry the operation.",
                    exception);
            return IdempotentReplayResult(idempotencyKey!, winner, objectId, normalizedHash);
        }
        catch (DbUpdateException exception) when (IsRevisionNumberViolation(exception))
        {
            // The max+1 revision number raced with a concurrent create on the same object: the
            // unique (object_id, revision_no) index admitted exactly one. Fail closed with an
            // actionable conflict instead of retrying (review fix F8).
            throw new ClinicalConflictException(
                RadPlan.Contracts.Errors.RadPlanErrorCodes.Conflict,
                $"A concurrent create assigned revision {nextRevisionNo} of object {objectId}; retry the operation to receive the next revision number.",
                exception);
        }

        _logger.LogInformation(
            "Created draft revision {RevisionId} (#{RevisionNo}, token {RevisionToken}) of object {ObjectId} by {Actor}",
            revisionId, nextRevisionNo, revision.RevisionToken, objectId, actor.Identity);
        return new RevisionCreationResult(RevisionCreationOutcome.Created, revisionId, nextRevisionNo, revision.RevisionToken, []);
    }

    /// <summary>Submits a draft revision for review (draft → in_review).</summary>
    public async Task<RevisionTransitionResult> SubmitForReviewAsync(
        ClinicalActor actor,
        Guid revisionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return await TransitionAsync(actor, revisionId, ClinicalRevisionStatus.InReview, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Conditional draft content update (F2.1 T2.1.5): replaces the content hash of a *draft*
    /// revision only when <paramref name="expectedRevisionToken"/> matches the stored revision
    /// token (the API's If-Match value). The match-and-update is a single atomic statement, so
    /// two editors racing on the same expected token cannot both win — the loser re-reads the
    /// current token and reports <see cref="DraftContentUpdateOutcome.RevisionConflict"/>. The
    /// token format (<c>revision_no:content_hash[0..16]</c>) is recomputed for the new hash.
    /// </summary>
    public async Task<DraftContentUpdateResult> UpdateDraftContentAsync(
        ClinicalActor actor,
        Guid revisionId,
        string newContentHash,
        string expectedRevisionToken,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await UpdateDraftContentOnContextAsync(actor, revisionId, newContentHash, expectedRevisionToken, context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Conditional draft content update on the caller's context (F2.5 T2.5.2 durable command
    /// journal): runs inside the caller's ambient transaction without committing it, so the
    /// revision token transition and the command journal row commit atomically.
    /// </summary>
    public Task<DraftContentUpdateResult> UpdateDraftContentOnContextAsync(
        ClinicalActor actor,
        Guid revisionId,
        string newContentHash,
        string expectedRevisionToken,
        RadPlanDbContext context,
        CancellationToken cancellationToken = default) =>
        UpdateDraftContentCoreAsync(actor, revisionId, newContentHash, expectedRevisionToken, context, cancellationToken);

    private async Task<DraftContentUpdateResult> UpdateDraftContentCoreAsync(
        ClinicalActor actor,
        Guid revisionId,
        string newContentHash,
        string expectedRevisionToken,
        RadPlanDbContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedRevisionToken);
        var normalizedHash = ClinicalRevisionRules.RequireContentHash(newContentHash, nameof(newContentHash));
        var expectedToken = expectedRevisionToken.Trim();
        var now = _timeProvider.GetUtcNow();

        var revision = await context.ClinicalRevisions
            .AsNoTracking()
            .SingleOrDefaultAsync(row => row.RevisionId == revisionId, cancellationToken)
            .ConfigureAwait(false);
        if (revision is null)
        {
            return new DraftContentUpdateResult(DraftContentUpdateOutcome.NotFound, revisionId, null, []);
        }

        if (revision.Status != ClinicalRevisionStatus.Draft)
        {
            return new DraftContentUpdateResult(
                DraftContentUpdateOutcome.NotEditable,
                revisionId,
                revision.RevisionToken,
                [new ClinicalDiagnostic(
                    "clinical_revision.not_editable",
                    $"Revision {revisionId} is {revision.Status}, not a draft; only draft content can be updated (editing an approved object creates a new draft revision instead).")]);
        }

        if (!string.Equals(revision.RevisionToken, expectedToken, StringComparison.Ordinal))
        {
            return DraftConflict(revisionId, revision.RevisionToken, expectedToken);
        }

        var newToken = ClinicalRevisionRules.ComputeRevisionToken(revision.RevisionNo, normalizedHash);
        var affected = await context.ClinicalRevisions
            .Where(row => row.RevisionId == revisionId
                && row.RevisionToken == expectedToken
                && row.Status == ClinicalRevisionStatus.Draft)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(row => row.ContentHash, normalizedHash)
                .SetProperty(row => row.RevisionToken, newToken)
                .SetProperty(row => row.UpdatedAt, now), cancellationToken)
            .ConfigureAwait(false);

        if (affected == 1)
        {
            _logger.LogInformation(
                "Updated draft revision {RevisionId} content by {Actor}: token {OldToken} -> {NewToken}",
                revisionId, actor.Identity, expectedToken, newToken);
            return new DraftContentUpdateResult(DraftContentUpdateOutcome.Updated, revisionId, newToken, []);
        }

        // Lost a concurrent race between the read and the conditional update (or the status moved).
        // Re-read and report the actual current state — never retry blindly (fail closed).
        var current = await context.ClinicalRevisions
            .AsNoTracking()
            .SingleOrDefaultAsync(row => row.RevisionId == revisionId, cancellationToken)
            .ConfigureAwait(false);
        if (current is null)
        {
            return new DraftContentUpdateResult(DraftContentUpdateOutcome.NotFound, revisionId, null, []);
        }

        if (current.Status != ClinicalRevisionStatus.Draft)
        {
            return new DraftContentUpdateResult(
                DraftContentUpdateOutcome.NotEditable,
                revisionId,
                current.RevisionToken,
                [new ClinicalDiagnostic(
                    "clinical_revision.not_editable",
                    $"Revision {revisionId} is {current.Status}, not a draft; only draft content can be updated (editing an approved object creates a new draft revision instead).")]);
        }

        return DraftConflict(revisionId, current.RevisionToken, expectedToken);
    }


    private static DraftContentUpdateResult DraftConflict(Guid revisionId, string currentToken, string expectedToken) =>
        new(
            DraftContentUpdateOutcome.RevisionConflict,
            revisionId,
            currentToken,
            [new ClinicalDiagnostic(
                "clinical_revision.token_mismatch",
                $"Revision {revisionId} changed since the caller read it: expected token '{expectedToken}' but the current token is '{currentToken}'. Re-read the revision, rebase the edit and retry with the current token.")]);

    /// <summary>
    /// Approves a revision (draft/in_review → approved). Approval is terminal and immutable: the
    /// approved row can never be updated or deleted afterwards (service guard + database trigger).
    /// The approving actor and justification are recorded on the revision.
    /// Guarded (single context, review fixes F2/F4/F8): the provenance manifest must carry the
    /// current plan content schema marker (a historical/legacy draft can never be approved
    /// directly — migrate it first) and must not report unsupported plan features; both checks and
    /// the transition run on one context so there is no check/act race window.
    /// </summary>
    public Task<RevisionTransitionResult> ApproveAsync(
        ClinicalActor actor,
        Guid revisionId,
        string? justification = null,
        CancellationToken cancellationToken = default) =>
        ApproveAsync(actor, revisionId, justification, context: null, cancellationToken);

    /// <summary>
    /// Approval on the caller's already-open <paramref name="context"/> (review fix F2): no commit,
    /// no transaction of its own — the caller owns the transaction so approval, downstream
    /// invalidation and the audit event can commit atomically (entry-review D5). Pass
    /// <c>null</c> (or use the parameterless overload) to let the service run standalone.
    /// </summary>
    public async Task<RevisionTransitionResult> ApproveAsync(
        ClinicalActor actor,
        Guid revisionId,
        string? justification,
        RadPlanDbContext? context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        if (context is not null)
        {
            return await ApproveOnContextAsync(actor, revisionId, justification, context, cancellationToken).ConfigureAwait(false);
        }

        await using var owned = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await ApproveOnContextAsync(actor, revisionId, justification, owned, cancellationToken).ConfigureAwait(false);
    }

    private async Task<RevisionTransitionResult> ApproveOnContextAsync(
        ClinicalActor actor,
        Guid revisionId,
        string? justification,
        RadPlanDbContext context,
        CancellationToken cancellationToken)
    {
        // Existence first (review fix F3): an unknown revision is a 404, not a compatibility
        // refusal — the guards below only classify EXISTING revisions.
        var exists = await context.ClinicalRevisions
            .AsNoTracking()
            .AnyAsync(row => row.RevisionId == revisionId, cancellationToken).ConfigureAwait(false);
        if (!exists)
        {
            throw new ClinicalNotFoundException($"Revision {revisionId} does not exist.");
        }

        // Compatibility guards on the SAME context as the transition (no check/act TOCTOU).
        // Provenance is append-only, so its verdict can never change between check and commit.
        var guardEntries = await context.RevisionProvenance
            .AsNoTracking()
            .Where(row => row.RevisionId == revisionId
                && (row.EntryType == ClinicalProvenanceEntryType.SchemaVersion
                    || row.EntryType == ClinicalProvenanceEntryType.UnsupportedFeature))
            .OrderBy(row => row.ProvenanceNo)
            .Select(row => new { row.EntryType, row.ExternalReference })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var unsupported = guardEntries
            .Where(row => row.EntryType == ClinicalProvenanceEntryType.UnsupportedFeature)
            .Select(row => row.ExternalReference!)
            .ToList();
        if (unsupported.Count > 0)
        {
            throw new ClinicalConflictException(
                RadPlan.Contracts.Errors.RadPlanErrorCodes.UnsupportedFeaturesPending,
                HistoricalPlanRules.DescribeUnsupportedFeaturesBlockApproval(revisionId, unsupported));
        }

        var marker = guardEntries
            .Where(row => row.EntryType == ClinicalProvenanceEntryType.SchemaVersion && row.ExternalReference is not null)
            .Select(row => row.ExternalReference)
            .FirstOrDefault();
        if (!string.Equals(marker, HistoricalPlanRules.CurrentPlanContentSchemaVersion, StringComparison.Ordinal))
        {
            throw new ClinicalConflictException(
                RadPlan.Contracts.Errors.RadPlanErrorCodes.LegacyRevisionReadOnly,
                HistoricalPlanRules.DescribeLegacyApprovalRefusal(revisionId, marker));
        }

        return await TransitionOnContextAsync(actor, revisionId, ClinicalRevisionStatus.Approved, justification, context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Returns the current approved revision of an object, or null when none exists.</summary>
    public async Task<RevisionSnapshot?> GetCurrentApprovedAsync(Guid objectId, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var revision = await context.ClinicalRevisions
            .AsNoTracking()
            .Where(row => row.ObjectId == objectId && row.Status == ClinicalRevisionStatus.Approved)
            .OrderByDescending(row => row.RevisionNo)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (revision is null)
        {
            return null;
        }

        return await ProjectSnapshotAsync(context, revision, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Returns a revision snapshot including its append-only provenance manifest.</summary>
    public async Task<RevisionSnapshot> GetRevisionAsync(Guid revisionId, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var revision = await context.ClinicalRevisions
            .AsNoTracking()
            .SingleOrDefaultAsync(row => row.RevisionId == revisionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ClinicalNotFoundException($"Revision {revisionId} does not exist.");

        return await ProjectSnapshotAsync(context, revision, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Lists all revisions of an object, newest first.</summary>
    public async Task<IReadOnlyList<RevisionSnapshot>> ListRevisionsAsync(Guid objectId, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var revisions = await context.ClinicalRevisions
            .AsNoTracking()
            .Where(row => row.ObjectId == objectId)
            .OrderByDescending(row => row.RevisionNo)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var snapshots = new List<RevisionSnapshot>(revisions.Count);
        foreach (var revision in revisions)
        {
            snapshots.Add(await ProjectSnapshotAsync(context, revision, cancellationToken).ConfigureAwait(false));
        }

        return snapshots;
    }

    private async Task<RevisionTransitionResult> TransitionAsync(
        ClinicalActor actor,
        Guid revisionId,
        ClinicalRevisionStatus target,
        string? justification,
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await TransitionOnContextAsync(actor, revisionId, target, justification, context, cancellationToken).ConfigureAwait(false);
    }

    private async Task<RevisionTransitionResult> TransitionOnContextAsync(
        ClinicalActor actor,
        Guid revisionId,
        ClinicalRevisionStatus target,
        string? justification,
        RadPlanDbContext context,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();

        var revision = await context.ClinicalRevisions
            .FindAsync(new object[] { revisionId }, cancellationToken).ConfigureAwait(false)
            ?? throw new ClinicalNotFoundException($"Revision {revisionId} does not exist.");

        if (!ClinicalRevisionRules.CanTransition(revision.Status, target))
        {
            throw new ClinicalConflictException(
                RadPlan.Contracts.Errors.RadPlanErrorCodes.Conflict,
                ClinicalRevisionRules.DescribeIllegalTransition(revision.Status, target));
        }

        revision.Status = target;
        if (target == ClinicalRevisionStatus.Approved)
        {
            revision.ApprovedByIdentity = actor.Identity;
            revision.ApprovedAt = now;
            revision.ApprovalJustification = string.IsNullOrWhiteSpace(justification) ? null : justification.Trim();
        }

        revision.UpdatedAt = now;
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (IsApprovedImmutabilityViolation(exception))
        {
            // Defense in depth: the database guard trigger fired. This is reachable only if state
            // changed concurrently; surface it as an actionable refusal, never as a partial write.
            throw new ClinicalConflictException(
                RadPlan.Contracts.Errors.RadPlanErrorCodes.Conflict,
                $"Revision {revisionId} is approved and immutable; the database rejected the mutation.",
                exception);
        }

        _logger.LogInformation(
            "Revision {RevisionId} transitioned to {Status} by {Actor}",
            revisionId, target, actor.Identity);
        return new RevisionTransitionResult(revisionId, target, revision.RevisionToken, []);
    }

    private RevisionCreationResult IdempotentReplayResult(
        string idempotencyKey,
        ClinicalRevisionRecord replayed,
        Guid requestedObjectId,
        string requestedContentHash)
    {
        if (replayed.ObjectId != requestedObjectId || replayed.ContentHash != requestedContentHash)
        {
            throw new ClinicalConflictException(
                RadPlan.Contracts.Errors.RadPlanErrorCodes.Conflict,
                $"Idempotency key '{idempotencyKey}' was already applied to a different operation " +
                $"(object {replayed.ObjectId}, content {replayed.ContentHash[..Math.Min(16, replayed.ContentHash.Length)]}); " +
                "reuse the key only for retries of the same create, or supply a new key.");
        }

        return new RevisionCreationResult(
            RevisionCreationOutcome.IdempotentReplay,
            replayed.RevisionId,
            replayed.RevisionNo,
            replayed.RevisionToken,
            [new ClinicalDiagnostic("clinical_revision.idempotent_replay", $"Revision create with idempotency key '{idempotencyKey}' was already applied.")]);
    }

    private static bool IsIdempotencyKeyViolation(DbUpdateException exception) =>
        exception.InnerException?.Message.Contains("object_revisions_idempotency_key", StringComparison.OrdinalIgnoreCase) == true
        || exception.Message.Contains("object_revisions_idempotency_key", StringComparison.OrdinalIgnoreCase);

    private static bool IsRevisionNumberViolation(DbUpdateException exception) =>
        exception.InnerException?.Message.Contains("object_revisions_object_id_revision_no", StringComparison.OrdinalIgnoreCase) == true
        || exception.Message.Contains("object_revisions_object_id_revision_no", StringComparison.OrdinalIgnoreCase);

    private static bool IsApprovedImmutabilityViolation(DbUpdateException exception) =>
        exception.InnerException?.Message.Contains("immutable", StringComparison.OrdinalIgnoreCase) == true
        || exception.Message.Contains("immutable", StringComparison.OrdinalIgnoreCase);

    private static async Task<RevisionSnapshot> ProjectSnapshotAsync(
        RadPlanDbContext context,
        ClinicalRevisionRecord revision,
        CancellationToken cancellationToken)
    {
        var provenance = await context.RevisionProvenance
            .AsNoTracking()
            .Where(row => row.RevisionId == revision.RevisionId)
            .OrderBy(row => row.ProvenanceNo)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new RevisionSnapshot(
            revision.RevisionId,
            revision.ObjectId,
            revision.RevisionNo,
            revision.Status,
            revision.ContentHash,
            revision.ProvenanceManifestHash,
            revision.RevisionToken,
            provenance
                .Select(row => new ClinicalProvenanceEntry(
                    row.ProvenanceId, row.EntryType, row.ExternalReference, row.ReferencedRevisionId, row.ArtifactSha256, row.Detail))
                .ToList());
    }
}

/// <summary>Input draft of one provenance entry handed to <see cref="ClinicalRevisionService.CreateDraftAsync"/>.</summary>
public sealed record RevisionProvenanceDraft(
    ClinicalProvenanceEntryType EntryType,
    string? ExternalReference = null,
    Guid? ReferencedRevisionId = null,
    string? ArtifactSha256 = null,
    string? Detail = null);
