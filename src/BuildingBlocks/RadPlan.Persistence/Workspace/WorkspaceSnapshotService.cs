using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RadPlan.Contracts.Errors;
using RadPlan.Persistence.Clinical;

namespace RadPlan.Persistence.Workspace;

/// <summary>
/// Persists and restores versioned UI navigation state (F2.4 T2.4.5, IF-15). This service only
/// touches <c>workspace.workspace_snapshots</c>; it never reads or writes clinical objects,
/// revisions, approvals or dose results. Optimistic concurrency uses the caller's expected snapshot
/// version, and an optional idempotency key makes retried/interrupted writes safe.
/// </summary>
public sealed class WorkspaceSnapshotService(IDbContextFactory<RadPlanDbContext> contextFactory)
{
    /// <summary>Maximum serialized state size accepted for a single snapshot (256 KiB).</summary>
    public const int MaxStateJsonBytes = 256 * 1024;

    private const int StateVersion = 1;
    private const int MaxTabs = 16;
    private const int MaxSavedViews = 32;
    private const int MaxHistoryEntries = 100;
    private const int MaxSelectedObjects = 128;
    private const int MaxLabelLength = 256;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    public async Task<WorkspaceSnapshotResponse?> GetAsync(
        Guid workspaceId,
        string owner,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var record = await context.WorkspaceSnapshots
            .AsNoTracking()
            .SingleOrDefaultAsync(row => row.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);
        if (record is null) return null;
        RequireOwner(record, owner);
        return ToResponse(record);
    }

    public async Task<IReadOnlyList<WorkspaceSnapshotResponse>> ListForPatientAsync(
        Guid patientId,
        string owner,
        CancellationToken cancellationToken = default,
        string? contextKind = null,
        Guid? courseId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = context.WorkspaceSnapshots
            .AsNoTracking()
            .Where(row => row.OwnerSubject == owner && row.PatientId == patientId);
        if (!string.IsNullOrWhiteSpace(contextKind))
        {
            var normalizedKind = contextKind.Trim().ToLowerInvariant();
            query = query.Where(row => row.ContextKind == normalizedKind);
        }
        if (courseId.HasValue)
        {
            query = query.Where(row => row.CourseId == courseId.Value);
        }
        var records = await query
            .OrderByDescending(row => row.UpdatedAt)
            .Take(20)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return records.Select(ToResponse).ToList();
    }

    /// <summary>
    /// Creates (expected version 0) or updates (expected version equals current) a workspace
    /// snapshot. A replay with the same idempotency key and state fingerprint returns the existing
    /// snapshot without incrementing the version; a mismatched key payload is a conflict.
    /// </summary>
    public async Task<WorkspaceSnapshotResponse> PutAsync(
        Guid workspaceId,
        string owner,
        Guid patientId,
        int expectedSnapshotVersion,
        string? idempotencyKey,
        WorkspaceSnapshotState state,
        CancellationToken cancellationToken = default,
        string? stateSchemaVersion = null,
        string? contextKind = null,
        Guid? courseId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        var resolvedSchemaVersion = stateSchemaVersion?.Trim() ?? WorkspaceSnapshotSchema.CurrentStateSchemaVersion;
        if (!WorkspaceSnapshotSchema.IsSupportedStateSchemaVersion(resolvedSchemaVersion))
        {
            throw new WorkspaceValidationException(
                "stateSchemaVersion",
                $"Unsupported stateSchemaVersion '{stateSchemaVersion}'. Supported version: {WorkspaceSnapshotSchema.CurrentStateSchemaVersion}.");
        }
        var resolvedContextKind = (contextKind?.Trim() ?? WorkspaceSnapshotSchema.ContextKindPatient).ToLowerInvariant();
        if (resolvedContextKind is not (WorkspaceSnapshotSchema.ContextKindPatient or WorkspaceSnapshotSchema.ContextKindCourse))
        {
            throw new WorkspaceValidationException(
                "contextKind",
                "contextKind must be 'patient' or 'course'.");
        }
        if (resolvedContextKind == WorkspaceSnapshotSchema.ContextKindCourse)
        {
            if (!courseId.HasValue || courseId.Value == Guid.Empty)
            {
                throw new WorkspaceValidationException("courseId", "courseId is required when contextKind is 'course'.");
            }
        }
        else if (courseId.HasValue)
        {
            throw new WorkspaceValidationException("courseId", "courseId must be omitted when contextKind is 'patient'.");
        }

        if (expectedSnapshotVersion < 0)
        {
            throw new WorkspaceValidationException("expectedSnapshotVersion", "expectedSnapshotVersion must be non-negative.");
        }
        if (idempotencyKey is { Length: > 128 })
        {
            throw new WorkspaceValidationException("Idempotency-Key", "Idempotency-Key must not exceed 128 characters.");
        }
        ValidateState(state, patientId);

        var stateJson = JsonSerializer.Serialize(state, JsonOptions);
        if (Encoding.UTF8.GetByteCount(stateJson) > MaxStateJsonBytes)
        {
            throw new WorkspaceValidationException("state", "Workspace state exceeds the 256 KiB limit.");
        }
        // Fingerprint covers the envelope context as well as the UI payload so reusing a key
        // under a different course or schema version never replays a mismatched write.
        var envelopeForFingerprint = JsonSerializer.Serialize(
            new { schema = resolvedSchemaVersion, context = resolvedContextKind, course = courseId, state },
            JsonOptions);
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(envelopeForFingerprint))).ToLowerInvariant();
        var now = TimeProvider.System.GetUtcNow();

        try
        {
            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var patientExists = await context.Patients
                .AsNoTracking()
                .AnyAsync(row => row.PatientId == patientId && row.Status == PatientStatus.Active, cancellationToken)
                .ConfigureAwait(false);
            if (!patientExists)
            {
                throw new ClinicalNotFoundException(
                    $"Patient {patientId} is not active; workspace state cannot be saved for an unknown or merged patient.");
            }

            if (resolvedContextKind == WorkspaceSnapshotSchema.ContextKindCourse)
            {
                var resolvedCourseId = courseId!.Value;
                var courseMatches = await context.Courses
                    .AsNoTracking()
                    .AnyAsync(row => row.CourseId == resolvedCourseId && row.PatientId == patientId, cancellationToken)
                    .ConfigureAwait(false);
                if (!courseMatches)
                {
                    throw new WorkspaceValidationException(
                        "courseId",
                        $"Course {resolvedCourseId} does not exist for patient {patientId}; workspace context is not changed.");
                }
            }

            var record = await context.WorkspaceSnapshots
                .SingleOrDefaultAsync(row => row.WorkspaceId == workspaceId, cancellationToken)
                .ConfigureAwait(false);

            if (record is not null)
            {
                RequireOwner(record, owner);
                if (idempotencyKey is not null
                    && string.Equals(record.IdempotencyKey, idempotencyKey, StringComparison.Ordinal)
                    && string.Equals(record.StateFingerprint, fingerprint, StringComparison.Ordinal)
                    && record.PatientId == patientId
                    && string.Equals(record.StateSchemaVersion, resolvedSchemaVersion, StringComparison.Ordinal)
                    && string.Equals(record.ContextKind, resolvedContextKind, StringComparison.Ordinal)
                    && record.CourseId == courseId)
                {
                    return ToResponse(record);
                }
                if (idempotencyKey is not null
                    && string.Equals(record.IdempotencyKey, idempotencyKey, StringComparison.Ordinal))
                {
                    throw new ClinicalConflictException(
                        RadPlanErrorCodes.Conflict,
                        "The idempotency key was already used with a different workspace state.");
                }
                if (expectedSnapshotVersion == 0)
                {
                    throw new ClinicalConflictException(
                        RadPlanErrorCodes.Conflict,
                        $"Workspace {workspaceId} already exists at snapshot version {record.SnapshotVersion}; reload it and supply the current version.");
                }
                if (record.SnapshotVersion != expectedSnapshotVersion)
                {
                    throw new ClinicalConflictException(
                        RadPlanErrorCodes.PreconditionFailed,
                        $"Workspace snapshot version conflict: expected {expectedSnapshotVersion}, current is {record.SnapshotVersion}. Reload the workspace before saving.");
                }

                record.PatientId = patientId;
                record.StateSchemaVersion = resolvedSchemaVersion;
                record.ContextKind = resolvedContextKind;
                record.CourseId = courseId;
                record.SnapshotVersion = checked(record.SnapshotVersion + 1);
                record.IdempotencyKey = idempotencyKey;
                record.StateFingerprint = fingerprint;
                record.StateJson = stateJson;
                record.UpdatedAt = now;
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return ToResponse(record);
            }

            if (expectedSnapshotVersion != 0)
            {
                throw new ClinicalConflictException(
                    RadPlanErrorCodes.PreconditionFailed,
                    $"Workspace {workspaceId} does not exist; a snapshot version {expectedSnapshotVersion} cannot be updated. Reload or create the workspace.");
            }

            record = new WorkspaceSnapshotRecord
            {
                WorkspaceId = workspaceId,
                OwnerSubject = owner,
                PatientId = patientId,
                StateSchemaVersion = resolvedSchemaVersion,
                ContextKind = resolvedContextKind,
                CourseId = courseId,
                SnapshotVersion = 1,
                IdempotencyKey = idempotencyKey,
                StateFingerprint = fingerprint,
                StateJson = stateJson,
                CreatedAt = now,
                UpdatedAt = now,
            };
            context.WorkspaceSnapshots.Add(record);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return ToResponse(record);
        }
        catch (DbUpdateException exception)
        {
            throw new ClinicalConflictException(
                RadPlanErrorCodes.PreconditionFailed,
                "Concurrent workspace snapshot write detected; reload the workspace and retry.",
                exception);
        }
    }

    private static void RequireOwner(WorkspaceSnapshotRecord record, string owner)
    {
        if (!string.Equals(record.OwnerSubject, owner, StringComparison.Ordinal))
        {
            throw new WorkspaceOwnerMismatchException(
                "This workspace belongs to another authenticated user; no state was loaded or changed.");
        }
    }

    private static void ValidateState(WorkspaceSnapshotState state, Guid patientId)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.StateVersion != StateVersion)
        {
            throw new WorkspaceValidationException("state.stateVersion", $"stateVersion must be {StateVersion}.");
        }
        if (state.PatientId != patientId)
        {
            throw new WorkspaceValidationException("state.patientId", "state.patientId must match the workspace patient.");
        }
        if (state.Tabs is null || state.Tabs.Count is < 1 or > MaxTabs)
        {
            throw new WorkspaceValidationException("state.tabs", $"A workspace must have between 1 and {MaxTabs} tabs.");
        }
        if (state.SavedViews is null || state.SavedViews.Count > MaxSavedViews)
        {
            throw new WorkspaceValidationException("state.savedViews", $"A workspace can hold at most {MaxSavedViews} saved views.");
        }
        if (state.History is null || state.History.Count > MaxHistoryEntries)
        {
            throw new WorkspaceValidationException("state.history", $"Navigation history is limited to {MaxHistoryEntries} entries.");
        }
        if (state.HistoryIndex < 0 || state.HistoryIndex > state.History.Count)
        {
            throw new WorkspaceValidationException("state.historyIndex", "historyIndex must be within the bounds of history.");
        }
        if (state.PlanViewStates is null)
        {
            throw new WorkspaceValidationException("state.planViewStates", "planViewStates is required.");
        }

        var tabIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tab in state.Tabs)
        {
            if (tab is null || string.IsNullOrWhiteSpace(tab.TabId) || tab.TabId.Length > 64
                || string.IsNullOrWhiteSpace(tab.Title) || tab.Title.Length > MaxLabelLength)
            {
                throw new WorkspaceValidationException("state.tabs", "Each tab requires a short id and title.");
            }
            if (!tabIds.Add(tab.TabId))
            {
                throw new WorkspaceValidationException("state.tabs", $"Duplicate tab id {tab.TabId}.");
            }
            ValidateViewState(tab.State, "state.tabs");
        }
        if (!tabIds.Contains(state.ActiveTabId))
        {
            throw new WorkspaceValidationException("state.activeTabId", "activeTabId must refer to an existing tab.");
        }

        var viewIds = new HashSet<Guid>();
        foreach (var view in state.SavedViews)
        {
            if (view is null || view.ViewId == Guid.Empty || string.IsNullOrWhiteSpace(view.Label)
                || view.Label.Length > MaxLabelLength || view.PatientId != patientId)
            {
                throw new WorkspaceValidationException("state.savedViews", "Each saved view requires an id, label and matching patient.");
            }
            if (!viewIds.Add(view.ViewId))
            {
                throw new WorkspaceValidationException("state.savedViews", $"Duplicate saved view id {view.ViewId}.");
            }
            ValidateViewState(view.State, "state.savedViews");
        }

        foreach (var entry in state.History)
        {
            if (entry is null || entry.EntryId == Guid.Empty || entry.PatientId != patientId
                || entry.ObjectId == Guid.Empty || string.IsNullOrWhiteSpace(entry.RouteKind))
            {
                throw new WorkspaceValidationException("state.history", "Each history entry requires valid patient and object identities.");
            }
            ValidateViewState(entry.State, "state.history");
        }

        foreach (var planView in state.PlanViewStates)
        {
            if (planView is null || planView.PlanObjectId == Guid.Empty
                || string.IsNullOrWhiteSpace(planView.ActiveTabId)
                || planView.Tabs is null || planView.Tabs.Count is < 1 or > MaxTabs)
            {
                throw new WorkspaceValidationException("state.planViewStates", "Each plan view requires a plan object id, active tab and tabs.");
            }
            var planTabIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var tab in planView.Tabs)
            {
                if (tab is null || string.IsNullOrWhiteSpace(tab.TabId) || !planTabIds.Add(tab.TabId))
                {
                    throw new WorkspaceValidationException("state.planViewStates", "Each plan view requires unique tab ids.");
                }
                ValidateViewState(tab.State, "state.planViewStates");
            }
            if (!planTabIds.Contains(planView.ActiveTabId))
            {
                throw new WorkspaceValidationException("state.planViewStates", "activeTabId must refer to a tab in the plan view.");
            }
            ValidateViewState(planView.State, "state.planViewStates");
        }
    }

    private static void ValidateViewState(WorkspaceViewState? view, string field)
    {
        if (view is null || string.IsNullOrWhiteSpace(view.Layout) || view.Layout.Length > 32)
        {
            throw new WorkspaceValidationException(field, "View state requires a layout identifier.");
        }
        if (view.CrosshairMm is null || !IsFinite(view.CrosshairMm.XMm) || !IsFinite(view.CrosshairMm.YMm) || !IsFinite(view.CrosshairMm.ZMm))
        {
            throw new WorkspaceValidationException(field, "Crosshair coordinates must be finite numbers in millimetres.");
        }
        if (view.Viewport is null || !IsFinite(view.Viewport.Zoom) || view.Viewport.Zoom <= 0
            || !IsFinite(view.Viewport.WindowCenter) || !IsFinite(view.Viewport.WindowWidth)
            || view.Viewport.WindowWidth < 1 || view.Viewport.SliceIndex < 0)
        {
            throw new WorkspaceValidationException(field, "Viewport position must be finite with positive zoom and window width.");
        }
        if (view.SelectedObjectIds is null || view.SelectedObjectIds.Count > MaxSelectedObjects
            || view.OverlayObjectIds is null || view.OverlayObjectIds.Count > MaxSelectedObjects
            || view.DoseObjectIds is null || view.DoseObjectIds.Count > MaxSelectedObjects)
        {
            throw new WorkspaceValidationException(field, "Too many selected objects, overlays or dose references.");
        }
        if (view.OverlayObjectIds.Any(id => id == Guid.Empty)
            || view.DoseObjectIds.Any(id => id == Guid.Empty)
            || view.SelectedObjectIds.Any(id => id == Guid.Empty))
        {
            throw new WorkspaceValidationException(field, "Object references must be non-empty UUIDs.");
        }
    }

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    private static WorkspaceSnapshotResponse ToResponse(WorkspaceSnapshotRecord record) => new(
        record.WorkspaceId,
        record.PatientId,
        record.SnapshotVersion,
        "v" + record.SnapshotVersion.ToString(CultureInfo.InvariantCulture),
        JsonSerializer.Deserialize<WorkspaceSnapshotState>(record.StateJson, JsonOptions)
            ?? throw new InvalidOperationException("Stored workspace state is not valid JSON."),
        record.CreatedAt,
        record.UpdatedAt,
        record.StateSchemaVersion,
        record.ContextKind,
        record.CourseId);
}
