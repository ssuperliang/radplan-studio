using System.Text.Json.Serialization;

namespace RadPlan.Contracts.Audit;

/// <summary>
/// One tamper-evident audit-trail event as exposed by the read API. Events carry no PHI: actor is
/// an identity/role pair, targets are opaque stable IDs (digests, user IDs, artifact hashes) and
/// payload content is represented only by its canonical digest. The chain binds
/// <see cref="PreviousEventDigest"/> so editing any historical event (even with a recomputed own
/// digest) breaks verification.
/// </summary>
public sealed record AuditEvent
{
    /// <summary>Monotonic sequence number allocated by the database (gap-free per committed row, serialized appends).</summary>
    public long Sequence { get; init; }

    /// <summary>Stable event identifier (UUIDv7-shaped GUID generated at append time).</summary>
    public Guid EventId { get; init; }

    /// <summary>UTC timestamp of the append.</summary>
    public DateTimeOffset Timestamp { get; init; }

    /// <summary>Opaque actor identity (issuer|subject composite or "system").</summary>
    public string ActorIdentity { get; init; } = string.Empty;

    /// <summary>Stable role key of the actor when known; null for system events.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ActorRole { get; init; }

    /// <summary>Taxonomy action slug (see <see cref="AuditActions"/>).</summary>
    public string Action { get; init; } = string.Empty;

    /// <summary>Opaque stable ID of the target object (artifact hash, user ID, …); null when n/a.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetObjectId { get; init; }

    /// <summary>Opaque revision/etag reference of the target state; null when n/a.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetRevision { get; init; }

    /// <summary>Outcome slug: <c>ok</c>, <c>error</c>, <c>denied</c> or action-specific.</summary>
    public string Outcome { get; init; } = "ok";

    /// <summary>Caller-supplied justification, length-limited; never auto-populated from patient data.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Justification { get; init; }

    /// <summary>Correlation ID shared with logs/spans (ProblemDetails traceId convention).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CorrelationId { get; init; }

    /// <summary>W3C trace ID of the originating activity when present.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TraceId { get; init; }

    /// <summary>SHA-256 over the canonical JSON of the event payload (opaque IDs only; never raw content).</summary>
    public string PayloadDigest { get; init; } = string.Empty;

    /// <summary>SHA-256 event digest of the immediately preceding event; null for the first event.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PreviousEventDigest { get; init; }

    /// <summary>SHA-256 over the canonical JSON of this event (with the previous digest bound in).</summary>
    public string EventDigest { get; init; } = string.Empty;
}

/// <summary>
/// Result of recomputing the full audit chain. <see cref="FirstBrokenSequence"/> names the first
/// event whose own digest or chain binding fails; <see cref="Reason"/> carries an actionable
/// diagnostic when verification failed.
/// </summary>
public sealed record AuditVerificationReport(
    bool Verified,
    long EventCount,
    long? FirstBrokenSequence,
    string? Reason,
    DateTimeOffset VerifiedAt);
