using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RadPlan.Contracts.Audit;
using RadPlan.Contracts.Pagination;
using RadPlan.Contracts.Persistence;
using RadPlan.Persistence;

namespace RadPlan.Audit;

/// <summary>
/// PostgreSQL-backed append-only, hash-chained audit trail (T1.5.3).
///
/// Append protocol (single transaction): (1) take the chain advisory lock so concurrent writers
/// serialize and the chain stays linear; (2) read the current head digest; (3) compute
/// <c>payloadDigest</c> and <c>eventDigest</c> over the canonical JSON of the event with the head
/// digest bound in; (4) insert (identity allocates the sequence) and update the one-row chain state
/// (head digest + event count); (5) commit. Any failure leaves the chain intact.
///
/// Verification (review fix) runs inside its own transaction while holding the same advisory lock
/// as the append path: it recomputes every digest from the stored columns and checks chain linkage
/// plus the chain state, so concurrent appends cannot make the two-step read misreport deletions,
/// and the first broken sequence is reported with an actionable reason. Deleting any row
/// (including the head) is detected through the chain state.
/// </summary>
public sealed class AuditTrail : IAuditTrail
{
    /// <summary>Fixed advisory-lock key serializing audit appends across all sessions.</summary>
    public const long ChainAdvisoryLockKey = 7_000_000_000_001;

    private const string ChainStateId = "audit-chain";
    private const string HeadDigestSql =
        "SELECT event_digest AS \"Value\" FROM audit.audit_events ORDER BY sequence DESC LIMIT 1";
    private const string ChainLockSql = "SELECT pg_advisory_xact_lock({0})";

    private readonly IDbContextFactory<RadPlanDbContext> _contextFactory;
    private readonly TimeProvider _timeProvider;
    private readonly AuditTrailOptions _options;

    public AuditTrail(
        IDbContextFactory<RadPlanDbContext> contextFactory,
        TimeProvider timeProvider,
        IOptions<AuditTrailOptions> options)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value
            ?? throw new InvalidOperationException("Audit options are not configured.");
    }

    public async Task<AuditEvent> AppendAsync(AuditEventDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);

        // Draft-validation stage (review fix): payload canonicalization runs before any database
        // work so contract violations (e.g. non-integral numbers) surface as
        // AuditEventValidationException instead of being wrapped as an infrastructure failure.
        ValidateDraft(draft);
        var payloadDigest = ComputePayloadDigest(draft.Payload);

        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            var record = await AppendCoreAsync(draft, payloadDigest, context, cancellationToken).ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return ToEvent(record);
        }
        catch (AuditEventValidationException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new AuditTrailUnavailableException(
                "Audit append failed; the audit trail must remain complete, so the operation was aborted. " +
                "Check that the audit schema is applied and reachable (Persistence:ConnectionString / migrations).",
                exception);
        }
    }

    /// <summary>
    /// Appends one event on the caller's <see cref="RadPlanDbContext"/> within its already-open
    /// transaction. This is the building block that keeps audit writes atomic with business
    /// writes (review fix for UserProvisioner): the audit rows go to the same connection and
    /// transaction, so a failing append aborts the whole operation instead of persisting the
    /// business rows without their audit event (fail closed). This overload never commits or
    /// rolls back — transaction ownership stays with the caller; the chain advisory lock is
    /// taken through the caller's transaction and releases with its commit/rollback.
    /// </summary>
    public async Task<AuditEvent> AppendAsync(AuditEventDraft draft, RadPlanDbContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(context);

        ValidateDraft(draft);
        var payloadDigest = ComputePayloadDigest(draft.Payload);

        try
        {
            return ToEvent(await AppendCoreAsync(draft, payloadDigest, context, cancellationToken).ConfigureAwait(false));
        }
        catch (AuditEventValidationException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new AuditTrailUnavailableException(
                "Audit append failed; the audit trail must remain complete, so the operation was aborted. " +
                "Check that the audit schema is applied and reachable (Persistence:ConnectionString / migrations).",
                exception);
        }
    }

    /// <summary>Draft contract checks: taxonomy slug, column lengths, justification limit.</summary>
    private void ValidateDraft(AuditEventDraft draft)
    {
        if (!AuditActions.IsKnown(draft.Action))
        {
            throw new AuditEventValidationException(
                $"Audit action '{draft.Action}' is not a known taxonomy slug; see AuditActions for the catalog.");
        }

        if (draft.Outcome.Length > 64)
        {
            throw new AuditEventValidationException("Audit outcome exceeds 64 characters.");
        }

        if (draft.ActorIdentity.Length > 768)
        {
            throw new AuditEventValidationException("Audit actor identity exceeds 768 characters.");
        }

        if (draft.ActorRole?.Length > 64)
        {
            throw new AuditEventValidationException("Audit actor role exceeds 64 characters.");
        }

        if (draft.TargetObjectId?.Length > 256 is true || draft.TargetRevision?.Length > 256 is true)
        {
            throw new AuditEventValidationException("Audit target object id/revision exceed 256 characters.");
        }

        var justification = draft.Justification;
        if (justification is { Length: > 512 })
        {
            throw new AuditEventValidationException(
                $"Audit justification exceeds 512 characters (limit {Math.Min(_options.MaxJustificationLength, 512)}).");
        }
    }

    /// <summary>
    /// Core append protocol on the given context (single logical transaction): (1) take the chain
    /// advisory lock so concurrent writers serialize and the chain stays linear; (2) read the
    /// current head digest; (3) compute the event digest over the canonical JSON with the head
    /// digest bound in; (4) insert (identity allocates the sequence) and update the one-row chain
    /// state (head digest + event count). Never commits: the caller owns the transaction.
    /// </summary>
    private async Task<AuditEventRecord> AppendCoreAsync(
        AuditEventDraft draft,
        string payloadDigest,
        RadPlanDbContext context,
        CancellationToken cancellationToken)
    {
        // Serialize appends so each event chains onto exactly one head digest. Under the
        // transactional overload this lock is held by the caller's transaction and releases at
        // its commit/rollback.
        await context.Database.ExecuteSqlRawAsync(
            string.Format(CultureInfo.InvariantCulture, ChainLockSql, ChainAdvisoryLockKey),
            cancellationToken).ConfigureAwait(false);

        var previousDigest = await context.Database
            .SqlQueryRaw<string?>(HeadDigestSql)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        // PostgreSQL timestamptz stores microseconds; normalize before hashing so the
        // recomputation at verification time sees exactly the stored value.
        var now = AuditChain.NormalizeTimestamp(_timeProvider.GetUtcNow());
        var record = new AuditEventRecord
        {
            EventId = Guid.CreateVersion7(),
            Timestamp = now,
            ActorIdentity = draft.ActorIdentity,
            ActorRole = draft.ActorRole,
            Action = draft.Action,
            TargetObjectId = draft.TargetObjectId,
            TargetRevision = draft.TargetRevision,
            Outcome = draft.Outcome,
            Justification = draft.Justification,
            CorrelationId = draft.CorrelationId is { Length: > 0 } ? draft.CorrelationId : null,
            TraceId = System.Diagnostics.Activity.Current?.Id,
            PayloadDigest = payloadDigest,
            PreviousEventDigest = previousDigest,
        };
        record.EventDigest = AuditChain.ComputeEventDigest(record);

        context.AuditEvents.Add(record);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // Chain state (head digest + count) makes deletion of any row — including the head —
        // detectable. Updated in the same transaction as the append.
        await context.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO audit.audit_chain_state (id, head_digest, event_count, updated_at)
            VALUES ({0}, {1}, 1, {2})
            ON CONFLICT (id) DO UPDATE
            SET head_digest = EXCLUDED.head_digest,
                event_count = audit.audit_chain_state.event_count + 1,
                updated_at = EXCLUDED.updated_at
            """,
            new object[] { ChainStateId, record.EventDigest, now },
            cancellationToken).ConfigureAwait(false);

        return record;
    }

    public async Task<AuditVerificationReport> VerifyAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

            // Review fix: serialize verification against concurrent appends. Verification is a
            // two-step read (chain state first, then a streamed full-event scan); an append that
            // commits between the two steps used to leave the state row counting events the scan
            // never saw, misreporting "event rows were deleted". Taking the same advisory lock
            // the append path uses — inside this transaction — blocks appends for the duration of
            // the scan and gives the state read and the scan one consistent view. The O(n) scan
            // under the lock is the accepted trade-off: verification is a permissioned,
            // operator-triggered, low-frequency action, and in-flight appends simply queue up
            // behind it and proceed once verification releases the lock.
            await using var verificationTransaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await context.Database.ExecuteSqlRawAsync(
                string.Format(CultureInfo.InvariantCulture, ChainLockSql, ChainAdvisoryLockKey),
                cancellationToken).ConfigureAwait(false);

            var verifiedAt = _timeProvider.GetUtcNow();

            const string headSql = "SELECT head_digest AS \"Value\" FROM audit.audit_chain_state WHERE id = 'audit-chain'";
            const string countSql = "SELECT event_count AS \"Value\" FROM audit.audit_chain_state WHERE id = 'audit-chain'";
            var head = await context.Database
                .SqlQueryRaw<string?>(headSql)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            var storedCount = await context.Database
                .SqlQueryRaw<long?>(countSql)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

            long? firstBroken = null;
            string? reason = null;
            long count = 0;
            string? previousDigest = null;
            string? lastDigest = null;

            await foreach (var record in context.AuditEvents
                .OrderBy(record => record.Sequence)
                .AsAsyncEnumerable()
                .WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                count++;
                lastDigest = record.EventDigest;

                var expectedDigest = AuditChain.ComputeEventDigest(record);
                if (!string.Equals(record.EventDigest, expectedDigest, StringComparison.Ordinal))
                {
                    firstBroken = record.Sequence;
                    reason = $"Event digest mismatch at sequence {record.Sequence}: the stored digest does not match " +
                             $"the recomputed canonical digest; the row was altered after append.";
                    break;
                }

                if (!string.Equals(record.PreviousEventDigest, previousDigest, StringComparison.Ordinal))
                {
                    firstBroken = record.Sequence;
                    reason = previousDigest is null
                        ? $"Chain break at sequence {record.Sequence}: first event references a previous digest."
                        : $"Chain break at sequence {record.Sequence}: the previous-event digest does not match the " +
                          $"digest of the preceding stored event; a row was altered, reordered, inserted or deleted.";
                    break;
                }

                previousDigest = record.EventDigest;
            }

            if (firstBroken is null && storedCount is not null && count != storedCount.Value)
            {
                firstBroken = 0;
                reason = $"Chain state records {storedCount.Value} event(s) but the trail contains {count}; " +
                         "event rows were deleted.";
            }
            else if (firstBroken is null && head is not null && !string.Equals(head, lastDigest, StringComparison.Ordinal))
            {
                firstBroken = count;
                reason = "Chain state head digest does not match the last stored event; event rows were deleted or replaced.";
            }
            else if (firstBroken is null && storedCount is null && count > 0)
            {
                firstBroken = 0;
                reason = "Chain state row is missing while the trail contains events; the audit metadata was altered.";
            }

            AuditAuditMetrics.RecordVerification(firstBroken is null ? "ok" : "error");

            return new AuditVerificationReport(
                firstBroken is null,
                count,
                firstBroken,
                reason,
                verifiedAt);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new AuditTrailUnavailableException(
                "Audit verification could not read the trail; missing or incompatible audit schema fails closed.",
                exception);
        }
    }

    public async Task<PageResponse<AuditEvent>> ListAsync(PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);

        try
        {
            var cursor = DecodeCursor(page.Cursor);
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

            var query = context.AuditEvents.AsQueryable();
            if (cursor is not null)
            {
                query = query.Where(record => record.Sequence > cursor.Value);
            }

            var records = await query
                .OrderBy(record => record.Sequence)
                .Take(page.Limit + 1)
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            var hasMore = records.Count > page.Limit;
            if (hasMore)
            {
                records.RemoveAt(records.Count - 1);
            }

            var nextCursor = hasMore && records.Count > 0
                ? EncodeCursor(records[^1].Sequence)
                : null;
            return new PageResponse<AuditEvent>(records.Select(ToEvent).ToList(), nextCursor);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new AuditTrailUnavailableException(
                "Audit read failed; missing or incompatible audit schema fails closed.", exception);
        }
    }

    /// <summary>Computes the payload digest over the canonical JSON of the draft payload.</summary>
    private static string ComputePayloadDigest(IReadOnlyDictionary<string, object?> payload)
    {
        var element = JsonSerializer.SerializeToElement(payload, AuditJsonSerializerOptions.Default);
        return CanonicalJson.Sha256Of(element);
    }

    private static AuditEvent ToEvent(AuditEventRecord record) => new()
    {
        Sequence = record.Sequence,
        EventId = record.EventId,
        Timestamp = record.Timestamp,
        ActorIdentity = record.ActorIdentity,
        ActorRole = record.ActorRole,
        Action = record.Action,
        TargetObjectId = record.TargetObjectId,
        TargetRevision = record.TargetRevision,
        Outcome = record.Outcome,
        Justification = record.Justification,
        CorrelationId = record.CorrelationId,
        TraceId = record.TraceId,
        PayloadDigest = record.PayloadDigest,
        PreviousEventDigest = record.PreviousEventDigest,
        EventDigest = record.EventDigest,
    };

    private static string EncodeCursor(long sequence) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(sequence.ToString(CultureInfo.InvariantCulture)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static long? DecodeCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return null;
        }

        try
        {
            var padded = cursor.Replace('-', '+').Replace('_', '/');
            padded += (4 - (padded.Length % 4)) % 4 == 0 ? string.Empty : new string('=', (4 - (padded.Length % 4)) % 4);
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
            return long.Parse(text, CultureInfo.InvariantCulture);
        }
        catch (Exception exception) when (exception is FormatException or OverflowException)
        {
            // Unknown/expired or hand-crafted cursor: fail safe by starting from the beginning
            // rather than treating it as an empty page. OverflowException is caught too (review
            // fix): a syntactically valid cursor whose sequence exceeds long range must fail safe
            // exactly like a malformed one instead of escaping as a wrapped 503 failure.
            return null;
        }
    }
}

/// <summary>
/// Shared serializer options for audit payloads: deterministic and PHI-safe by convention
/// (payloads carry opaque stable IDs only).
/// </summary>
public static class AuditJsonSerializerOptions
{
    public static JsonSerializerOptions Default { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false,
    };
}

/// <summary>
/// The documented audit chain algorithm (docs/architecture/clinical-audit.md): the event digest is
/// SHA-256 over the canonical JSON of the event fields with the previous event's digest bound in.
/// Exposed as a static helper so append and verification share exactly one implementation and
/// tests can recompute digests independently against the documented field list.
/// </summary>
public static class AuditChain
{
    /// <summary>Field list covered by the event digest, in canonical (sorted) order.</summary>
    public static IReadOnlyList<string> DigestFields { get; } =
    [
        "action",
        "actor_identity",
        "actor_role",
        "correlation_id",
        "event_id",
        "justification",
        "outcome",
        "payload_digest",
        "previous_event_digest",
        "target_object_id",
        "target_revision",
        "timestamp",
        "trace_id",
    ];

    public static string ComputeEventDigest(AuditEventRecord record) =>
        CanonicalJson.Sha256Of(BuildEventElement(record));

    public static JsonElement BuildEventElement(AuditEventRecord record) =>
        JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["action"] = record.Action,
            ["actor_identity"] = record.ActorIdentity,
            ["actor_role"] = record.ActorRole,
            ["correlation_id"] = record.CorrelationId,
            ["event_id"] = record.EventId.ToString("D"),
            ["justification"] = record.Justification,
            ["outcome"] = record.Outcome,
            ["payload_digest"] = record.PayloadDigest,
            ["previous_event_digest"] = record.PreviousEventDigest,
            ["target_object_id"] = record.TargetObjectId,
            ["target_revision"] = record.TargetRevision,
            ["timestamp"] = FormatTimestamp(record.Timestamp),
            ["trace_id"] = record.TraceId,
        }, AuditJsonSerializerOptions.Default);

    /// <summary>
    /// Normalizes a timestamp to UTC with microsecond precision, matching PostgreSQL
    /// <c>timestamptz</c> storage so recomputation sees exactly the stored value.
    /// </summary>
    public static DateTimeOffset NormalizeTimestamp(DateTimeOffset timestamp)
    {
        var utc = timestamp.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - (utc.Ticks % 10), TimeSpan.Zero);
    }

    /// <summary>Deterministic UTC ISO-8601 ("O") form used by every digest computation.</summary>
    public static string FormatTimestamp(DateTimeOffset timestamp) =>
        timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
