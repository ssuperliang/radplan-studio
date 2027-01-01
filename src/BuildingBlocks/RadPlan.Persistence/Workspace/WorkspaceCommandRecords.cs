namespace RadPlan.Persistence.Workspace;

/// <summary>
/// Durable record of an acknowledged (committed) clinical draft edit command (F2.5 T2.5.2).
/// Only commands whose clinical revision mutation committed in the same database transaction as
/// this row are persisted here. Rejected/conflicting attempts never create a row, so a client can
/// rebase and retry safely while an acknowledged edit survives any client crash or lost response.
/// </summary>
public sealed class WorkspaceCommandRecord
{
    public Guid CommandId { get; set; }

    /// <summary>Owner identity in <c>issuer|subject</c> form; journal entries are isolated per account.</summary>
    public string OwnerSubject { get; set; } = string.Empty;

    public string ActorIdentity { get; set; } = string.Empty;

    public Guid PatientId { get; set; }

    public Guid ObjectId { get; set; }

    /// <summary>Target draft revision for <c>draft_update</c>; null for <c>draft_create</c>.</summary>
    public Guid? TargetRevisionId { get; set; }

    /// <summary><c>draft_create</c> or <c>draft_update</c>.</summary>
    public string CommandKind { get; set; } = string.Empty;

    public string IdempotencyKey { get; set; } = string.Empty;

    /// <summary>SHA-256 over the canonical command intent (kind, ids, content hash, expected token, provenance).</summary>
    public string RequestFingerprint { get; set; } = string.Empty;

    /// <summary>Expected revision token supplied via If-Match (mandatory for draft_update, optional latest-token guard for draft_create).</summary>
    public string? ExpectedRevisionToken { get; set; }

    public string ContentHash { get; set; } = string.Empty;

    /// <summary>Outcome of the journaled command; always <c>committed</c> for persisted rows.</summary>
    public string Status { get; set; } = WorkspaceCommandStatus.Committed;

    public Guid ResultingRevisionId { get; set; }

    public string ResultingRevisionToken { get; set; } = string.Empty;

    public int ResultingRevisionNo { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset CommittedAt { get; set; }
}

public static class WorkspaceCommandKind
{
    public const string DraftCreate = "draft_create";
    public const string DraftUpdate = "draft_update";

    public static bool IsKnown(string kind) =>
        string.Equals(kind, DraftCreate, StringComparison.Ordinal)
        || string.Equals(kind, DraftUpdate, StringComparison.Ordinal);
}

public static class WorkspaceCommandStatus
{
    public const string Committed = "committed";
}

public sealed record WorkspaceProvenanceInput(
    string EntryType,
    string? ExternalReference = null,
    Guid? ReferencedRevisionId = null,
    string? ArtifactSha256 = null,
    string? Detail = null);

public sealed record ExecuteWorkspaceCommandRequest(
    string CommandKind,
    Guid PatientId,
    Guid ObjectId,
    Guid? TargetRevisionId,
    string ContentHash,
    IReadOnlyList<WorkspaceProvenanceInput>? Provenance = null);

public sealed record WorkspaceCommandResponse(
    Guid CommandId,
    string CommandKind,
    string Status,
    bool IsReplay,
    Guid PatientId,
    Guid ObjectId,
    Guid? TargetRevisionId,
    Guid ResultingRevisionId,
    string ResultingRevisionToken,
    int ResultingRevisionNo,
    string? IdempotencyKey,
    DateTimeOffset CommittedAt);

/// <summary>Expected token mismatch or non-editable target inside the journal transaction; mapped to an actionable problem.</summary>
public sealed class WorkspaceCommandRefusedException(
    int statusCode,
    string problemCode,
    string detail,
    string? currentRevisionToken = null,
    string? field = null) : InvalidOperationException(detail)
{
    public int StatusCode { get; } = statusCode;
    public string ProblemCode { get; } = problemCode;
    public string? CurrentRevisionToken { get; } = currentRevisionToken;
    public string? Field { get; } = field;
}
