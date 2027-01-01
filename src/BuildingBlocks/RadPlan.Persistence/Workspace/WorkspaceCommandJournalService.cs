using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RadPlan.Contracts.Errors;
using RadPlan.Persistence.Clinical;

namespace RadPlan.Persistence.Workspace;

/// <summary>Fault-injection checkpoints for deterministic crash/disconnect testing (F2.5 T2.5.2 / T2.5.5).</summary>
public enum WorkspaceJournalFaultPoint
{
    AfterClinicalMutationBeforeJournalSave,
    AfterJournalSaveBeforeCommit,
    AfterCommitBeforeAck,
}

/// <summary>
/// Durable command journal for clinical draft edits (F2.5 T2.5.2, architecture §6/§7, ADR-008).
/// A command is acknowledged only after its clinical revision mutation, journal row and (when an
/// audit trail is configured) audit event commit in ONE PostgreSQL transaction. Replaying the
/// same idempotency key for the same owner and same canonical payload returns the recorded
/// committed revision without re-executing; reusing the key with a different payload is a
/// <c>409 conflict</c>. Refused/conflicting attempts write no journal row and no clinical change.
/// Approved revisions are never mutated by any command kind here.
/// </summary>
public sealed class WorkspaceCommandJournalService(
    IDbContextFactory<RadPlanDbContext> contextFactory,
    ClinicalRevisionService revisions,
    TimeProvider timeProvider,
    ILogger<WorkspaceCommandJournalService> logger)
{
    public const int MaxIdempotencyKeyLength = 128;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Optional test-only hook for simulating crashes at exact transaction boundaries.</summary>
    public Action<WorkspaceJournalFaultPoint>? FaultHook { get; set; }

    public async Task<WorkspaceCommandResponse> ExecuteAsync(
        ClinicalActor actor,
        string owner,
        ExecuteWorkspaceCommandRequest request,
        string idempotencyKey,
        string? expectedRevisionToken,
        CancellationToken cancellationToken = default,
        Func<RadPlanDbContext, WorkspaceCommandRecord, CancellationToken, Task>? appendAuditOnContextAsync = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);

        var key = ValidateKey(idempotencyKey);
        var expectedToken = string.IsNullOrWhiteSpace(expectedRevisionToken) ? null : expectedRevisionToken.Trim();
        if (request.CommandKind == WorkspaceCommandKind.DraftUpdate && expectedToken is null)
        {
            throw new WorkspaceValidationException("If-Match", "draft_update requires an If-Match header carrying the expected revision token.");
        }
        if (!WorkspaceCommandKind.IsKnown(request.CommandKind))
        {
            throw new WorkspaceValidationException("commandKind", "commandKind must be 'draft_create' or 'draft_update'.");
        }
        if (request.PatientId == Guid.Empty || request.ObjectId == Guid.Empty)
        {
            throw new WorkspaceValidationException("objectId", "patientId and objectId must be non-empty UUIDs.");
        }
        if (request.CommandKind == WorkspaceCommandKind.DraftUpdate && (!request.TargetRevisionId.HasValue || request.TargetRevisionId.Value == Guid.Empty))
        {
            throw new WorkspaceValidationException("targetRevisionId", "draft_update requires a non-empty targetRevisionId.");
        }
        if (request.CommandKind == WorkspaceCommandKind.DraftCreate && request.TargetRevisionId.HasValue)
        {
            throw new WorkspaceValidationException("targetRevisionId", "targetRevisionId must be omitted for draft_create; use If-Match to pin the expected latest token.");
        }

        string contentHash;
        try
        {
            contentHash = ClinicalRevisionRules.RequireContentHash(request.ContentHash, "contentHash");
        }
        catch (ArgumentException exception)
        {
            throw new WorkspaceValidationException("contentHash", exception.Message);
        }

        var provenance = ResolveProvenance(request);
        var fingerprint = ComputeFingerprint(request, contentHash, expectedToken, provenance);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        WorkspaceCommandRecord? committedRow = null;
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            // Serializes concurrent submissions of the same (owner, idempotency key) inside Postgres.
            await context.Database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_xact_lock(hashtext({0}))",
                new object[] { $"workspace-command\u001f{owner}\u001f{key}" },
                cancellationToken).ConfigureAwait(false);

            var existing = await context.WorkspaceCommands
                .AsNoTracking()
                .SingleOrDefaultAsync(row => row.OwnerSubject == owner && row.IdempotencyKey == key, cancellationToken)
                .ConfigureAwait(false);
            if (existing is not null)
            {
                if (!string.Equals(existing.RequestFingerprint, fingerprint, StringComparison.Ordinal))
                {
                    throw new ClinicalConflictException(
                        RadPlanErrorCodes.Conflict,
                        "This Idempotency-Key was already committed with a different command payload. Use a new key for a new edit.");
                }
                logger.LogInformation("Replaying committed workspace command {CommandId} for {Owner}", existing.CommandId, owner);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return ToResponse(existing, isReplay: true);
            }

            var clinicalObject = await context.ClinicalObjects
                .AsNoTracking()
                .SingleOrDefaultAsync(row => row.ObjectId == request.ObjectId, cancellationToken)
                .ConfigureAwait(false);
            if (clinicalObject is null)
            {
                throw new WorkspaceCommandRefusedException(
                    404, RadPlanErrorCodes.NotFound, $"Clinical object {request.ObjectId} does not exist.");
            }
            if (clinicalObject.PatientId != request.PatientId)
            {
                throw new WorkspaceCommandRefusedException(
                    400,
                    RadPlanErrorCodes.ValidationFailed,
                    "The clinical object does not belong to the specified patient; command refused.",
                    field: "patientId");
            }

            Guid resultingRevisionId;
            string resultingToken;
            int resultingNo;

            if (request.CommandKind == WorkspaceCommandKind.DraftCreate)
            {
                var latest = await context.ClinicalRevisions
                    .AsNoTracking()
                    .Where(row => row.ObjectId == request.ObjectId)
                    .OrderByDescending(row => row.RevisionNo)
                    .Select(row => new { row.RevisionToken })
                    .FirstOrDefaultAsync(cancellationToken)
                    .ConfigureAwait(false);

                if (expectedToken is not null
                    && !string.Equals(latest?.RevisionToken, expectedToken, StringComparison.Ordinal))
                {
                    throw new WorkspaceCommandRefusedException(
                        409,
                        RadPlanErrorCodes.RevisionConflict,
                        $"The object's latest revision token is '{latest?.RevisionToken ?? "<none>"}', not the expected If-Match token. Re-read before creating a draft.",
                        latest?.RevisionToken);
                }

                var created = await revisions.CreateDraftOnContextAsync(
                    actor, request.ObjectId, contentHash, provenance, idempotencyKey: null, context, cancellationToken).ConfigureAwait(false);
                resultingRevisionId = created.RevisionId;
                resultingToken = created.RevisionToken;
                resultingNo = created.RevisionNo;
            }
            else
            {
                var targetId = request.TargetRevisionId!.Value;
                var target = await context.ClinicalRevisions
                    .AsNoTracking()
                    .SingleOrDefaultAsync(row => row.RevisionId == targetId, cancellationToken)
                    .ConfigureAwait(false);
                if (target is null)
                {
                    throw new WorkspaceCommandRefusedException(
                        404, RadPlanErrorCodes.NotFound, $"Revision {targetId} does not exist.");
                }
                if (target.ObjectId != request.ObjectId)
                {
                    throw new WorkspaceCommandRefusedException(
                        400,
                        RadPlanErrorCodes.ValidationFailed,
                        "targetRevisionId does not belong to objectId; command refused.",
                        field: "targetRevisionId");
                }

                var updated = await revisions.UpdateDraftContentOnContextAsync(
                    actor, targetId, contentHash, expectedToken!, context, cancellationToken).ConfigureAwait(false);
                if (updated.Outcome != DraftContentUpdateOutcome.Updated)
                {
                    throw updated.Outcome switch
                    {
                        DraftContentUpdateOutcome.NotFound => new WorkspaceCommandRefusedException(
                            404, RadPlanErrorCodes.NotFound, $"Revision {targetId} does not exist."),
                        DraftContentUpdateOutcome.NotEditable => new WorkspaceCommandRefusedException(
                            409, RadPlanErrorCodes.Conflict,
                            updated.Diagnostics.FirstOrDefault()?.Message ?? "Only draft revisions can be updated; approved revisions are immutable.",
                            updated.RevisionToken),
                        _ => new WorkspaceCommandRefusedException(
                            409, RadPlanErrorCodes.RevisionConflict,
                            updated.Diagnostics.FirstOrDefault()?.Message ?? "Revision token mismatch; rebase and retry.",
                            updated.RevisionToken),
                    };
                }

                resultingRevisionId = targetId;
                resultingToken = updated.RevisionToken!;
                resultingNo = target.RevisionNo;
            }

            FaultHook?.Invoke(WorkspaceJournalFaultPoint.AfterClinicalMutationBeforeJournalSave);

            var now = timeProvider.GetUtcNow();
            var row = new WorkspaceCommandRecord
            {
                CommandId = Guid.NewGuid(),
                OwnerSubject = owner,
                ActorIdentity = actor.Identity,
                PatientId = request.PatientId,
                ObjectId = request.ObjectId,
                TargetRevisionId = request.TargetRevisionId,
                CommandKind = request.CommandKind,
                IdempotencyKey = key,
                RequestFingerprint = fingerprint,
                ExpectedRevisionToken = expectedToken,
                ContentHash = contentHash,
                Status = WorkspaceCommandStatus.Committed,
                ResultingRevisionId = resultingRevisionId,
                ResultingRevisionToken = resultingToken,
                ResultingRevisionNo = resultingNo,
                CreatedAt = now,
                CommittedAt = now,
            };
            context.WorkspaceCommands.Add(row);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            // Same-transaction audit append supplied by the host layer (Persistence never depends on Audit).
            if (appendAuditOnContextAsync is not null)
            {
                await appendAuditOnContextAsync(context, row, cancellationToken).ConfigureAwait(false);
            }

            committedRow = row;
            FaultHook?.Invoke(WorkspaceJournalFaultPoint.AfterJournalSaveBeforeCommit);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Explicit rollback: no half-written revision, journal row or audit link survives.
            try { await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false); }
            catch (InvalidOperationException) { /* already completed or connection aborted */ }
            catch (System.Data.Common.DbException) { /* connection dropped / backend terminated during fault or network outage */ }
            throw;
        }

        FaultHook?.Invoke(WorkspaceJournalFaultPoint.AfterCommitBeforeAck);
        logger.LogInformation("Workspace command committed for object {ObjectId} by {Actor}", request.ObjectId, actor.Identity);
        return ToResponse(committedRow!, isReplay: false);
    }

    public async Task<WorkspaceCommandResponse?> GetAsync(
        Guid commandId, string owner, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await context.WorkspaceCommands
            .AsNoTracking()
            .SingleOrDefaultAsync(record => record.CommandId == commandId, cancellationToken)
            .ConfigureAwait(false);
        if (row is null) return null;
        if (!string.Equals(row.OwnerSubject, owner, StringComparison.Ordinal))
        {
            throw new WorkspaceOwnerMismatchException("This command journal entry belongs to another authenticated user.");
        }
        return ToResponse(row, isReplay: false);
    }

    public async Task<IReadOnlyList<WorkspaceCommandResponse>> ListForOwnerAsync(
        string owner,
        Guid? patientId = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        var take = Math.Clamp(limit, 1, 500);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = context.WorkspaceCommands
            .AsNoTracking()
            .Where(row => row.OwnerSubject == owner);
        if (patientId.HasValue)
        {
            query = query.Where(row => row.PatientId == patientId.Value);
        }
        var rows = await query
            .OrderByDescending(row => row.CommittedAt)
            .Take(take)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(row => ToResponse(row, isReplay: false)).ToList();
    }

    private static string ValidateKey(string idempotencyKey)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            throw new WorkspaceValidationException("Idempotency-Key", "A non-empty Idempotency-Key header is required for durable commands.");
        }
        var trimmed = idempotencyKey.Trim();
        if (trimmed.Length > MaxIdempotencyKeyLength)
        {
            throw new WorkspaceValidationException("Idempotency-Key", $"Idempotency-Key must not exceed {MaxIdempotencyKeyLength} characters.");
        }
        return trimmed;
    }

    private static IReadOnlyList<RevisionProvenanceDraft> ResolveProvenance(ExecuteWorkspaceCommandRequest request)
    {
        if (request.CommandKind == WorkspaceCommandKind.DraftUpdate)
        {
            return [];
        }
        if (request.Provenance is null || request.Provenance.Count == 0)
        {
            return [new RevisionProvenanceDraft(ClinicalProvenanceEntryType.SchemaVersion, HistoricalPlanRules.CurrentPlanContentSchemaVersion)];
        }

        var names = Enum.GetNames<ClinicalProvenanceEntryType>();
        var list = new List<RevisionProvenanceDraft>();
        foreach (var item in request.Provenance)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.EntryType))
            {
                throw new WorkspaceValidationException("provenance", "Each provenance entry requires an entryType name.");
            }
            var match = names.FirstOrDefault(n => string.Equals(n, item.EntryType.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match is null || !Enum.TryParse<ClinicalProvenanceEntryType>(match, out var entryType))
            {
                throw new WorkspaceValidationException("provenance", $"Unknown provenance entryType '{item.EntryType}'.");
            }
            list.Add(new RevisionProvenanceDraft(entryType, item.ExternalReference, item.ReferencedRevisionId, item.ArtifactSha256, item.Detail));
        }
        return list;
    }

    private static string ComputeFingerprint(
        ExecuteWorkspaceCommandRequest request,
        string contentHash,
        string? expectedToken,
        IReadOnlyList<RevisionProvenanceDraft> provenance)
    {
        var canonical = JsonSerializer.Serialize(
            new
            {
                kind = request.CommandKind,
                patient = request.PatientId,
                obj = request.ObjectId,
                target = request.TargetRevisionId,
                hash = contentHash,
                expected = expectedToken,
                prov = provenance.Select(p => new { type = p.EntryType.ToString(), ext = p.ExternalReference, rev = p.ReferencedRevisionId, art = p.ArtifactSha256, detail = p.Detail }).ToArray(),
            },
            JsonOptions);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    private static WorkspaceCommandResponse ToResponse(WorkspaceCommandRecord row, bool isReplay) => new(
        row.CommandId,
        row.CommandKind,
        row.Status,
        isReplay,
        row.PatientId,
        row.ObjectId,
        row.TargetRevisionId,
        row.ResultingRevisionId,
        row.ResultingRevisionToken,
        row.ResultingRevisionNo,
        row.IdempotencyKey,
        row.CommittedAt);
}
