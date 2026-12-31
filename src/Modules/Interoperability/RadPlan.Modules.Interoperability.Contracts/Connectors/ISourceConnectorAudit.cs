namespace RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// Audit sink for connector boundary operations (audit stub per ADR-012). Implementations may be a
/// no-op; the production sink wires into the tamper-evident clinical audit trail. Events carry
/// opaque identifiers only — never PHI.
/// </summary>
public interface ISourceConnectorAudit
{
    void RecordOperation(SourceAuditEvent auditEvent);
}

/// <summary>
/// One audit record for a connector boundary operation. <see cref="TargetId"/> is an opaque
/// SourceId / endpoint label; <see cref="Detail"/> is sanitized and PHI-free.
/// </summary>
public sealed record SourceAuditEvent(
    DateTimeOffset Timestamp,
    SourceKind Source,
    string Operation,
    string OperationId,
    string Outcome,
    string? TargetId,
    string? Detail);

/// <summary>Default no-op audit sink; connectors use it when no sink is configured.</summary>
public sealed class NoopSourceConnectorAudit : ISourceConnectorAudit
{
    public static NoopSourceConnectorAudit Instance { get; } = new();

    public void RecordOperation(SourceAuditEvent auditEvent)
    {
        // Deliberately empty: the audit boundary is a stub until the clinical audit sink lands.
    }
}
