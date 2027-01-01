using RadPlan.Contracts.Errors;
using RadPlan.Persistence.Clinical;

namespace RadPlan.Persistence.Workspace;

/// <summary>
/// Per-user, per-patient presentation state (F2.4 T2.4.5, IF-15). Only UI navigation state is
/// persisted here; no clinical object, revision, approval or dose value is written by this module.
/// </summary>
public sealed class WorkspaceSnapshotRecord
{
    public Guid WorkspaceId { get; set; }

    /// <summary>Owner identity in <c>issuer|subject</c> form; snapshots are never shared across accounts.</summary>
    public string OwnerSubject { get; set; } = string.Empty;

    public Guid PatientId { get; set; }

    /// <summary>Versioned snapshot envelope schema identifier (F2.5 T2.5.1), independent of optimistic SnapshotVersion.</summary>
    public string StateSchemaVersion { get; set; } = WorkspaceSnapshotSchema.CurrentStateSchemaVersion;

    /// <summary>Context scope: <c>patient</c> (default) or <c>course</c>. Snapshots are isolated per owner and context.</summary>
    public string ContextKind { get; set; } = WorkspaceSnapshotSchema.ContextKindPatient;

    /// <summary>Course context identity when <see cref="ContextKind"/> is <c>course</c>; otherwise null.</summary>
    public Guid? CourseId { get; set; }

    /// <summary>Optimistic concurrency version; starts at 1 and increments on every distinct write.</summary>
    public int SnapshotVersion { get; set; }

    /// <summary>Optional client idempotency key for interrupted/retried writes.</summary>
    public string? IdempotencyKey { get; set; }

    /// <summary>SHA-256 fingerprint of <see cref="StateJson"/>, used to detect replay with a different payload.</summary>
    public string StateFingerprint { get; set; } = string.Empty;

    public string StateJson { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Viewport position and window/level settings. Dimensions are client-local presentation state.</summary>
public sealed record WorkspaceViewportState(
    double Zoom,
    double WindowCenter,
    double WindowWidth,
    int SliceIndex);

/// <summary>Linked crosshair in patient coordinates, explicitly in millimetres.</summary>
public sealed record WorkspaceCrosshair(double XMm, double YMm, double ZMm);

/// <summary>
/// View state for one tab or saved view: selected objects, active plan/revision, series, overlays,
/// dose comparison, crosshair (mm) and viewport position. Never changes clinical active plan.
/// </summary>
public sealed record WorkspaceViewState(
    Guid? ActivePlanObjectId,
    Guid? ActivePlanRevisionId,
    string Layout,
    Guid? PrimarySeriesObjectId,
    Guid? SecondarySeriesObjectId,
    bool Linked,
    IReadOnlyList<Guid> OverlayObjectIds,
    IReadOnlyList<Guid> DoseObjectIds,
    IReadOnlyList<Guid> SelectedObjectIds,
    WorkspaceCrosshair CrosshairMm,
    WorkspaceViewportState Viewport);

public sealed record WorkspaceTabState(string TabId, string Title, WorkspaceViewState State);

public sealed record WorkspaceSavedView(
    Guid ViewId,
    string Label,
    Guid PatientId,
    Guid? PlanObjectId,
    WorkspaceViewState State,
    DateTimeOffset UpdatedAt);

public sealed record WorkspaceHistoryEntry(
    Guid EntryId,
    Guid PatientId,
    Guid ObjectId,
    Guid? RevisionId,
    string RouteKind,
    string Label,
    WorkspaceViewState State,
    DateTimeOffset VisitedAt);

/// <summary>
/// Per-plan view state snapshot so switching plans restores the previous tabs, layout, viewport,
/// overlays, crosshair and selections exactly. <see cref="State"/> is the active tab's view state.
/// </summary>
public sealed record WorkspacePlanViewState(
    Guid PlanObjectId,
    Guid? RevisionId,
    string ActiveTabId,
    IReadOnlyList<WorkspaceTabState> Tabs,
    WorkspaceViewState State);

/// <summary>Versioned UI state persisted by <c>PUT /api/v1/workspaces/{id}</c>.</summary>
public sealed record WorkspaceSnapshotState(
    int StateVersion,
    Guid PatientId,
    string ActiveTabId,
    Guid? ActivePlanObjectId,
    IReadOnlyList<WorkspaceTabState> Tabs,
    IReadOnlyList<WorkspaceSavedView> SavedViews,
    IReadOnlyList<WorkspaceHistoryEntry> History,
    int HistoryIndex,
    IReadOnlyList<WorkspacePlanViewState> PlanViewStates);

public sealed record WorkspaceSnapshotResponse(
    Guid WorkspaceId,
    Guid PatientId,
    int SnapshotVersion,
    string ETag,
    WorkspaceSnapshotState State,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string StateSchemaVersion = WorkspaceSnapshotSchema.CurrentStateSchemaVersion,
    string ContextKind = WorkspaceSnapshotSchema.ContextKindPatient,
    Guid? CourseId = null);

public sealed record PutWorkspaceRequest(
    Guid PatientId,
    int ExpectedSnapshotVersion,
    WorkspaceSnapshotState State,
    string? StateSchemaVersion = null,
    string? ContextKind = null,
    Guid? CourseId = null);

/// <summary>
/// Versioned workspace snapshot schema contract (F2.5 T2.5.1). Three distinct version layers are
/// never conflated: <see cref="CurrentStateSchemaVersion"/> identifies the snapshot envelope
/// contract, <c>state.stateVersion</c> versions the UI layout payload, and <c>snapshotVersion</c>
/// (ETag <c>"v{n}"</c>) is the per-row optimistic concurrency counter.
/// A workspace snapshot is pure presentation state: saving it never approves a revision, never
/// changes clinical object status and never alters the clinical active plan.
/// </summary>
public static class WorkspaceSnapshotSchema
{
    public const string CurrentStateSchemaVersion = "1.0.0";
    public const string MinimumSupportedStateSchemaVersion = "1.0.0";
    public const string ContextKindPatient = "patient";
    public const string ContextKindCourse = "course";

    public static bool IsSupportedStateSchemaVersion(string value) =>
        string.Equals(value, CurrentStateSchemaVersion, StringComparison.Ordinal);
}

/// <summary>Attempted to read or write a workspace owned by another authenticated user.</summary>
public sealed class WorkspaceOwnerMismatchException(string message) : InvalidOperationException(message);

/// <summary>Workspace state violates the structural contract; mapped to <c>400 validation_failed</c>.</summary>
public sealed class WorkspaceValidationException(string field, string message) : InvalidOperationException(message)
{
    public string Field { get; } = field;

    public string ProblemCode => RadPlanErrorCodes.ValidationFailed;
}
