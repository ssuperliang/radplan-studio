namespace RadPlan.Persistence;

/// <summary>
/// Row in <c>audit.audit_events</c> (T1.5.3): one tamper-evident audit event. The table is
/// append-only (guard trigger rejects UPDATE/DELETE); ordering and chain linkage come from the
/// database-allocated <c>sequence</c> plus the <c>previous_event_digest</c> → <c>event_digest</c>
/// chain. Events carry no PHI: targets are opaque stable IDs and payload content is represented
/// only by its canonical digest.
/// </summary>
public sealed class AuditEventRecord
{
    /// <summary>Monotonic sequence number allocated by the identity column at insert time.</summary>
    public long Sequence { get; set; }

    public Guid EventId { get; set; }

    public DateTimeOffset Timestamp { get; set; }

    public string ActorIdentity { get; set; } = string.Empty;

    public string? ActorRole { get; set; }

    public string Action { get; set; } = string.Empty;

    public string? TargetObjectId { get; set; }

    public string? TargetRevision { get; set; }

    public string Outcome { get; set; } = "ok";

    public string? Justification { get; set; }

    public string? CorrelationId { get; set; }

    public string? TraceId { get; set; }

    public string PayloadDigest { get; set; } = string.Empty;

    public string? PreviousEventDigest { get; set; }

    public string EventDigest { get; set; } = string.Empty;
}
