namespace RadPlan.Persistence.Workspace;

public static class WorkspaceRecoveryClassification
{
    public const string Current = "current";
    public const string Draft = "draft";
    public const string Outdated = "outdated";
    public const string Invalidated = "invalidated";
    public const string Missing = "missing";
    public const string AccessRevoked = "access_revoked";
    public const string Unpinned = "unpinned";
}

public sealed record WorkspaceRecoveredReference(
    string Role,
    Guid ObjectId,
    Guid? PinnedRevisionId,
    Guid? CurrentLatestRevisionId,
    Guid? CurrentApprovedRevisionId,
    string Classification,
    string? RevisionStatus,
    bool IsStale,
    bool KeptInRestoredView,
    string CacheAction,
    string Diagnostic);

public sealed record WorkspaceRecoveredCommand(
    Guid CommandId,
    string CommandKind,
    Guid ObjectId,
    Guid ResultingRevisionId,
    string ResultingRevisionToken,
    string? CurrentRevisionToken,
    string RevisionStatus,
    bool IsLatestRevisionForObject);

public sealed record WorkspaceReconciledJob(
    Guid JobId,
    string JobKind,
    string PreviousState,
    string RecoveryAction,
    string SafeStateNote);

public sealed record WorkspaceRecoveryReport(
    Guid WorkspaceId,
    Guid PatientId,
    int SnapshotVersion,
    string ETag,
    string StateSchemaVersion,
    string ContextKind,
    Guid? CourseId,
    string Status,
    bool CanRestoreUi,
    WorkspaceSnapshotState? RestoredState,
    IReadOnlyList<WorkspaceRecoveredReference> References,
    IReadOnlyList<WorkspaceRecoveredCommand> Commands,
    IReadOnlyList<WorkspaceReconciledJob> Jobs,
    int StaleSweepNewlyStale,
    int StaleSweepRestoredCurrent,
    bool HasDraftWork,
    int DroppedOverlayCount,
    int DroppedDoseCount,
    string SummaryMessage);
