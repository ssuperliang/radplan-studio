using RadPlan.Contracts.Audit;
using RadPlan.Contracts.Pagination;
using RadPlan.Contracts.Persistence;

namespace RadPlan.Audit;

/// <summary>
/// Draft of one audit event handed to <see cref="IAuditTrail.AppendAsync"/>. Fields are validated
/// by the trail (taxonomy slug, column lengths); the chain digests are computed by the trail at
/// append time and must not be supplied by callers.
/// </summary>
public sealed record AuditEventDraft
{
    /// <summary>Taxonomy action slug (must be a known <see cref="AuditActions"/> member).</summary>
    public string Action { get; init; } = string.Empty;

    /// <summary>Outcome slug (<c>ok</c>, <c>error</c>, <c>denied</c> or action-specific).</summary>
    public string Outcome { get; init; } = "ok";

    /// <summary>Opaque actor identity; <c>system</c> for host-initiated events.</summary>
    public string ActorIdentity { get; init; } = "system";

    /// <summary>Stable role key of the actor when known.</summary>
    public string? ActorRole { get; init; }

    /// <summary>Opaque stable target ID (artifact hash, user ID, …); null when n/a.</summary>
    public string? TargetObjectId { get; init; }

    /// <summary>Opaque revision/etag reference of the target state; null when n/a.</summary>
    public string? TargetRevision { get; init; }

    /// <summary>Caller-supplied justification, length-limited to 512 characters.</summary>
    public string? Justification { get; init; }

    /// <summary>
    /// Payload content. Values must be strings, integers, booleans, null, arrays or nested objects
    /// of the same — floating-point values are rejected so canonicalization stays deterministic.
    /// Only the canonical digest of this payload is stored; it must never contain PHI.
    /// </summary>
    public IReadOnlyDictionary<string, object?> Payload { get; init; } =
        new Dictionary<string, object?>();

    public string CorrelationId { get; init; } = string.Empty;
}

/// <summary>Append-only, tamper-evident clinical audit trail (T1.5.3).</summary>
public interface IAuditTrail
{
    /// <summary>
    /// Appends one event. The append serializes concurrent writers with a database advisory lock,
    /// binds the previous event digest and stores the SHA-256 chain digests. Throws
    /// <see cref="AuditTrailUnavailableException"/> when the audit schema is missing or
    /// incompatible (fail closed) and <see cref="AuditEventValidationException"/> for invalid drafts.
    /// </summary>
    Task<AuditEvent> AppendAsync(AuditEventDraft draft, CancellationToken cancellationToken = default);

    /// <summary>
    /// Appends one event on the caller's already-open transaction over
    /// <paramref name="context"/> (same connection; this overload never commits). Use it when
    /// business rows and their audit event must commit atomically — a failing append aborts the
    /// caller's transaction (fail closed). Throws <see cref="AuditTrailUnavailableException"/>
    /// when the audit schema is missing or incompatible and
    /// <see cref="AuditEventValidationException"/> for invalid drafts.
    /// </summary>
    Task<AuditEvent> AppendAsync(AuditEventDraft draft, RadPlan.Persistence.RadPlanDbContext context, CancellationToken cancellationToken = default);

    /// <summary>
    /// Recomputes the full digest chain and reports the first broken sequence. Runs inside its own
    /// transaction while holding the chain advisory lock, so concurrent appends cannot make the
    /// state/scan two-step read misreport deletions. Returns a report with <c>Verified=false</c>
    /// and an actionable reason when the chain was altered.
    /// </summary>
    Task<AuditVerificationReport> VerifyAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads events in sequence order with forward-only cursor pagination
    /// (<see cref="PageRequest"/>/<see cref="PageResponse{AuditEvent}"/>). The cursor is the
    /// base64url-encoded last sequence; unknown or expired cursors start from the beginning.
    /// </summary>
    Task<PageResponse<AuditEvent>> ListAsync(PageRequest page, CancellationToken cancellationToken = default);
}

/// <summary>The audit trail rejected the draft because it violates the event contract.</summary>
public sealed class AuditEventValidationException(string message) : InvalidOperationException(message);

/// <summary>The audit schema is missing, incompatible or the database rejected the append (fail closed).</summary>
public sealed class AuditTrailUnavailableException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);
