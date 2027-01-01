using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RadPlan.Persistence.Clinical;

namespace RadPlan.Persistence.Workspace;

/// <summary>
/// Startup workspace recovery (F2.5 T2.5.3, architecture §7, ADR-008, IF-15 + IF-01 + IF-05/06).
/// Follows the architecture restart sequence without ever promoting incomplete or draft work to
/// approved clinical status:
/// 1. load snapshot for owner, verify envelope stateSchemaVersion and active patient status;
/// 2. run the idempotent stale-dependency sweep to repair interrupted invalidation propagation;
/// 3. reconcile committed commands from the durable journal against live revision rows;
/// 4. verify every referenced object belongs to the snapshot's patient, classify each reference
///    (current / draft / outdated / invalidated / missing / access_revoked) and build a sanitized
///    UI-only state: dangling or cross-patient refs and stale dose overlays are removed, pinned
///    revisions are never silently swapped, and series links never re-link when a series dropped;
/// 5. reconcile running jobs: orphaned InFlight outbound pushes are flagged
///    needs_reconciliation (never assumed delivered); unpublished import batches are reported as
///    incomplete draft work and never auto-published.
/// </summary>
public sealed class WorkspaceRecoveryService(
    IDbContextFactory<RadPlanDbContext> contextFactory,
    DependencyInvalidationService invalidation,
    OutboundTransferJournalService outboundTransfers,
    ILogger<WorkspaceRecoveryService> logger)
{
    private const int MaxJobItemsReported = 50;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<WorkspaceRecoveryReport> RecoverAsync(
        Guid workspaceId,
        string owner,
        ClinicalActor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentNullException.ThrowIfNull(actor);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var record = await context.WorkspaceSnapshots
            .AsNoTracking()
            .SingleOrDefaultAsync(row => row.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ClinicalNotFoundException($"Workspace {workspaceId} does not exist.");

        if (!string.Equals(record.OwnerSubject, owner, StringComparison.Ordinal))
        {
            throw new WorkspaceOwnerMismatchException("This workspace belongs to another authenticated user; recovery is refused.");
        }

        var patientId = record.PatientId;
        var patientActive = await context.Patients
            .AsNoTracking()
            .AnyAsync(row => row.PatientId == patientId && row.Status == PatientStatus.Active, cancellationToken)
            .ConfigureAwait(false);

        var sweep = await invalidation.ReconcileStaleStateAsync(actor, cancellationToken).ConfigureAwait(false);

        var reconciledJobs = new List<WorkspaceReconciledJob>();
        var inflightIds = await context.OutboundTransfers
            .AsNoTracking()
            .Where(row => row.State == OutboundTransferState.InFlight)
            .OrderBy(row => row.UpdatedAt)
            .Take(MaxJobItemsReported)
            .Select(row => row.TransferId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var transferId in inflightIds)
        {
            try
            {
                var flagged = await outboundTransfers.FlagNeedsReconciliationAsync(
                    actor, transferId,
                    "Interrupted by server restart: destination receipt was not confirmed before shutdown; verify destination before retry.",
                    cancellationToken).ConfigureAwait(false);
                reconciledJobs.Add(new WorkspaceReconciledJob(
                    transferId, "outbound_transfer", "in_flight", "flagged_needs_reconciliation", flagged.State.ToString()));
            }
            catch (ClinicalConflictException)
            {
                // Concurrent recovery already moved it out of InFlight — idempotent no-op.
            }
        }

        var unpublishedImports = await context.ImportBatches
            .AsNoTracking()
            .Where(row => row.Status != ImportBatchStatus.Published)
            .OrderByDescending(row => row.UpdatedAt)
            .Take(20)
            .Select(row => new { row.BatchId, row.Status })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var batch in unpublishedImports)
        {
            reconciledJobs.Add(new WorkspaceReconciledJob(
                batch.BatchId,
                "import_batch",
                batch.Status.ToString().ToLowerInvariant(),
                "kept_unpublished_draft",
                "Staged import work is incomplete/unpublished; never auto-published during recovery."));
        }

        var rawState = JsonSerializer.Deserialize<WorkspaceSnapshotState>(record.StateJson, JsonOptions)
            ?? throw new WorkspaceValidationException("state", "Stored workspace state could not be deserialized.");

        var commands = await context.WorkspaceCommands
            .AsNoTracking()
            .Where(row => row.OwnerSubject == owner && row.PatientId == patientId)
            .OrderByDescending(row => row.CommittedAt)
            .Take(100)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var objectIds = CollectObjectIds(rawState, commands.Select(c => c.ObjectId)).ToHashSet();
        var objectsById = (await context.ClinicalObjects.AsNoTracking()
                .Where(o => objectIds.Contains(o.ObjectId)).ToListAsync(cancellationToken))
            .ToDictionary(o => o.ObjectId);

        var revisions = objectIds.Count == 0
            ? []
            : await context.ClinicalRevisions.AsNoTracking()
                .Where(r => objectIds.Contains(r.ObjectId)).ToListAsync(cancellationToken);
        var revisionsByObject = revisions.GroupBy(r => r.ObjectId).ToDictionary(g => g.Key, g => g.ToList());

        var allRevIds = revisions.Select(r => r.RevisionId).ToList();
        var staleRevisionIds = allRevIds.Count == 0
            ? new HashSet<Guid>()
            : (await context.ClinicalDependencies
                .AsNoTracking()
                .Where(d => allRevIds.Contains(d.DependentRevisionId) && d.Status == ClinicalDependencyStatus.Stale)
                .Select(d => d.DependentRevisionId)
                .Distinct()
                .ToListAsync(cancellationToken)).ToHashSet();

        var revisionsById = revisions.ToDictionary(r => r.RevisionId);
        var commandRevIds = commands.Select(c => c.ResultingRevisionId).Where(id => !revisionsById.ContainsKey(id)).ToList();
        if (commandRevIds.Count > 0)
        {
            foreach (var rev in await context.ClinicalRevisions.AsNoTracking().Where(r => commandRevIds.Contains(r.RevisionId)).ToListAsync(cancellationToken))
            {
                revisionsById[rev.RevisionId] = rev;
            }
        }

        var recoveredCommands = new List<WorkspaceRecoveredCommand>();
        foreach (var cmd in commands)
        {
            revisionsById.TryGetValue(cmd.ResultingRevisionId, out var rev);
            var latest = LatestRevision(revisionsByObject, cmd.ObjectId);
            recoveredCommands.Add(new WorkspaceRecoveredCommand(
                cmd.CommandId, cmd.CommandKind, cmd.ObjectId, cmd.ResultingRevisionId,
                cmd.ResultingRevisionToken, rev?.RevisionToken,
                rev is null ? "missing" : ToWireStatus(rev.Status),
                rev is not null && latest?.RevisionId == rev.RevisionId));
        }

        var schemaSupported = WorkspaceSnapshotSchema.IsSupportedStateSchemaVersion(record.StateSchemaVersion);
        if (!schemaSupported || !patientActive)
        {
            var status = !schemaSupported ? "unsupported_schema" : "patient_inactive";
            var reason = !schemaSupported
                ? $"Snapshot stateSchemaVersion '{record.StateSchemaVersion}' is not supported by this server ({WorkspaceSnapshotSchema.CurrentStateSchemaVersion}); UI hydration refused rather than misinterpreting state."
                : "Patient is not active (merged or inactive); workspace views are not restored automatically.";
            logger.LogWarning("Workspace recovery refused UI hydration for {WorkspaceId}: {Reason}", workspaceId, reason);
            return new WorkspaceRecoveryReport(
                record.WorkspaceId, patientId, record.SnapshotVersion, "v" + record.SnapshotVersion,
                record.StateSchemaVersion, record.ContextKind, record.CourseId,
                status, false, null, [], recoveredCommands, reconciledJobs,
                sweep.NewlyStaleCount, sweep.RestoredCurrentCount, false, 0, 0, reason);
        }

        var activeView = rawState.Tabs.First(t => t.TabId == rawState.ActiveTabId).State;
        var references = BuildActiveReferences(activeView, objectsById, revisionsByObject, staleRevisionIds, patientId);

        var originalOverlayCount = rawState.Tabs.Sum(t => t.State.OverlayObjectIds.Count);
        var originalDoseCount = rawState.Tabs.Sum(t => t.State.DoseObjectIds.Count);
        var restoredState = SanitizeState(rawState, objectsById, revisionsByObject, staleRevisionIds, patientId);
        var droppedOverlays = Math.Max(0, originalOverlayCount - restoredState.Tabs.Sum(t => t.State.OverlayObjectIds.Count));
        var droppedDoses = Math.Max(0, originalDoseCount - restoredState.Tabs.Sum(t => t.State.DoseObjectIds.Count));
        var hasDraftWork = references.Any(r => r.Classification == WorkspaceRecoveryClassification.Draft);

        var keptCount = references.Count(r => r.KeptInRestoredView);
        var summary = $"{keptCount}/{references.Count} active-view references kept; {droppedOverlays} overlay(s) and {droppedDoses} stale dose ref(s) removed across tabs; "
            + $"{reconciledJobs.Count} incomplete job(s) reconciled; draft items remain draft.";

        return new WorkspaceRecoveryReport(
            record.WorkspaceId,
            patientId,
            record.SnapshotVersion,
            "v" + record.SnapshotVersion,
            record.StateSchemaVersion,
            record.ContextKind,
            record.CourseId,
            "restored",
            true,
            restoredState,
            references,
            recoveredCommands,
            reconciledJobs,
            sweep.NewlyStaleCount,
            sweep.RestoredCurrentCount,
            hasDraftWork,
            droppedOverlays,
            droppedDoses,
            summary);
    }

    private static WorkspaceSnapshotState SanitizeState(
        WorkspaceSnapshotState state,
        IReadOnlyDictionary<Guid, ClinicalObjectRecord> objectsById,
        IReadOnlyDictionary<Guid, List<ClinicalRevisionRecord>> revisionsByObject,
        HashSet<Guid> staleRevisionIds,
        Guid patientId)
    {
        var tabs = state.Tabs.Select(t => t with { State = SanitizeView(t.State, objectsById, revisionsByObject, staleRevisionIds, patientId) }).ToList();
        var saved = state.SavedViews.Select(v => v with { State = SanitizeView(v.State, objectsById, revisionsByObject, staleRevisionIds, patientId) }).ToList();
        var history = state.History
            .Where(h => IsObjectRestorable(h.ObjectId, objectsById, patientId))
            .Select(h => h with { State = SanitizeView(h.State, objectsById, revisionsByObject, staleRevisionIds, patientId) })
            .ToList();
        var planViews = state.PlanViewStates
            .Where(p => IsObjectRestorable(p.PlanObjectId, objectsById, patientId))
            .Select(p =>
            {
                var pvTabs = p.Tabs.Select(t => t with { State = SanitizeView(t.State, objectsById, revisionsByObject, staleRevisionIds, patientId) }).ToList();
                return p with
                {
                    Tabs = pvTabs,
                    ActiveTabId = pvTabs.Any(t => t.TabId == p.ActiveTabId) ? p.ActiveTabId : pvTabs[0].TabId,
                    State = SanitizeView(p.State, objectsById, revisionsByObject, staleRevisionIds, patientId),
                };
            })
            .ToList();

        return state with
        {
            Tabs = tabs,
            ActiveTabId = tabs.Any(t => t.TabId == state.ActiveTabId) ? state.ActiveTabId : tabs[0].TabId,
            ActivePlanObjectId = IsObjectRestorable(state.ActivePlanObjectId, objectsById, patientId) ? state.ActivePlanObjectId : null,
            SavedViews = saved,
            History = history,
            HistoryIndex = Math.Clamp(state.HistoryIndex, 0, Math.Max(0, history.Count - 1)),
            PlanViewStates = planViews,
        };
    }

    private static WorkspaceViewState SanitizeView(
        WorkspaceViewState view,
        IReadOnlyDictionary<Guid, ClinicalObjectRecord> objectsById,
        IReadOnlyDictionary<Guid, List<ClinicalRevisionRecord>> revisionsByObject,
        HashSet<Guid> staleRevisionIds,
        Guid patientId)
    {
        var planClass = view.ActivePlanObjectId.HasValue
            ? Classify("active_plan", view.ActivePlanObjectId.Value, view.ActivePlanRevisionId, objectsById, revisionsByObject, staleRevisionIds, patientId)
            : null;
        var planKept = planClass?.KeptInRestoredView == true;
        var planRevKept = planKept && planClass?.PinnedRevisionId.HasValue == true
            && planClass.Classification != WorkspaceRecoveryClassification.Missing;

        var primaryOk = IsObjectRestorable(view.PrimarySeriesObjectId, objectsById, patientId);
        var secondaryOk = IsObjectRestorable(view.SecondarySeriesObjectId, objectsById, patientId);

        bool Kept(string role, Guid id) =>
            Classify(role, id, null, objectsById, revisionsByObject, staleRevisionIds, patientId).KeptInRestoredView;

        var overlays = view.OverlayObjectIds.Where(id => Kept("overlay", id)).Distinct().ToList();
        var doses = view.DoseObjectIds.Where(id => Kept("dose", id)).Distinct().ToList();
        var selected = view.SelectedObjectIds.Where(id => Kept("selection", id)).Distinct().ToList();

        return view with
        {
            ActivePlanObjectId = planKept ? view.ActivePlanObjectId : null,
            ActivePlanRevisionId = planRevKept ? view.ActivePlanRevisionId : null,
            PrimarySeriesObjectId = primaryOk ? view.PrimarySeriesObjectId : null,
            SecondarySeriesObjectId = secondaryOk ? view.SecondarySeriesObjectId : null,
            // Never silently link series when a referenced series was removed during recovery.
            Linked = view.Linked && primaryOk && (view.SecondarySeriesObjectId is null || secondaryOk),
            OverlayObjectIds = overlays,
            DoseObjectIds = doses,
            SelectedObjectIds = selected,
        };
    }

    private static bool IsObjectRestorable(Guid? objectId, IReadOnlyDictionary<Guid, ClinicalObjectRecord> objectsById, Guid patientId) =>
        objectId.HasValue
        && objectId.Value != Guid.Empty
        && objectsById.TryGetValue(objectId.Value, out var obj)
        && obj.PatientId == patientId;

    private static List<WorkspaceRecoveredReference> BuildActiveReferences(
        WorkspaceViewState activeView,
        IReadOnlyDictionary<Guid, ClinicalObjectRecord> objectsById,
        IReadOnlyDictionary<Guid, List<ClinicalRevisionRecord>> revisionsByObject,
        HashSet<Guid> staleRevisionIds,
        Guid patientId)
    {
        var result = new List<WorkspaceRecoveredReference>();
        void Add(string role, Guid? objectId, Guid? pinnedRevisionId)
        {
            if (!objectId.HasValue || objectId.Value == Guid.Empty) return;
            result.Add(Classify(role, objectId.Value, pinnedRevisionId, objectsById, revisionsByObject, staleRevisionIds, patientId));
        }

        Add("active_plan", activeView.ActivePlanObjectId, activeView.ActivePlanRevisionId);
        Add("primary_series", activeView.PrimarySeriesObjectId, null);
        Add("secondary_series", activeView.SecondarySeriesObjectId, null);
        foreach (var id in activeView.OverlayObjectIds.Distinct()) Add("overlay", id, null);
        foreach (var id in activeView.DoseObjectIds.Distinct()) Add("dose", id, null);
        foreach (var id in activeView.SelectedObjectIds.Distinct())
        {
            if (id != activeView.ActivePlanObjectId && id != activeView.PrimarySeriesObjectId && id != activeView.SecondarySeriesObjectId
                && !activeView.OverlayObjectIds.Contains(id) && !activeView.DoseObjectIds.Contains(id))
            {
                Add("selection", id, null);
            }
        }
        return result;
    }

    private static WorkspaceRecoveredReference Classify(
        string role,
        Guid objectId,
        Guid? pinnedRevisionId,
        IReadOnlyDictionary<Guid, ClinicalObjectRecord> objectsById,
        IReadOnlyDictionary<Guid, List<ClinicalRevisionRecord>> revisionsByObject,
        HashSet<Guid> staleRevisionIds,
        Guid patientId)
    {
        if (!objectsById.TryGetValue(objectId, out _))
        {
            return new(role, objectId, pinnedRevisionId, null, null, WorkspaceRecoveryClassification.Missing, null, false, false, "evict",
                "Referenced object no longer exists in the graph; reference dropped from restored view.");
        }
        if (objectsById[objectId].PatientId != patientId)
        {
            return new(role, objectId, pinnedRevisionId, null, null, WorkspaceRecoveryClassification.AccessRevoked, null, false, false, "evict",
                "Referenced object belongs to a different patient (cross-patient or revoked context); never restored into this workspace.");
        }

        revisionsByObject.TryGetValue(objectId, out var revs);
        revs ??= [];
        var latest = revs.OrderByDescending(r => r.RevisionNo).FirstOrDefault();
        var latestApproved = revs.Where(r => r.Status == ClinicalRevisionStatus.Approved).OrderByDescending(r => r.RevisionNo).FirstOrDefault();

        if (pinnedRevisionId.HasValue)
        {
            var pinned = revs.SingleOrDefault(r => r.RevisionId == pinnedRevisionId.Value);
            if (pinned is null)
            {
                return new(role, objectId, pinnedRevisionId, latest?.RevisionId, latestApproved?.RevisionId, WorkspaceRecoveryClassification.Missing, null, false, false, "evict",
                    "Pinned revision does not exist on this object; not silently replaced with another revision.");
            }
            if (staleRevisionIds.Contains(pinned.RevisionId))
            {
                var keep = role is not ("overlay" or "dose");
                return new(role, objectId, pinnedRevisionId, latest?.RevisionId, latestApproved?.RevisionId, WorkspaceRecoveryClassification.Invalidated, ToWireStatus(pinned.Status), true, keep, "do_not_use_as_current",
                    "Pinned revision depends on superseded upstream inputs and is marked stale; never presented as a current clinical result.");
            }
            if (pinned.Status != ClinicalRevisionStatus.Approved)
            {
                return new(role, objectId, pinnedRevisionId, latest?.RevisionId, latestApproved?.RevisionId, WorkspaceRecoveryClassification.Draft, ToWireStatus(pinned.Status), false, true, "reuse_revision_keyed",
                    "Pinned revision is not approved (draft/in_review); restored and explicitly labelled draft.");
            }
            var outdated = latestApproved is not null && pinned.RevisionNo < latestApproved.RevisionNo;
            return new(role, objectId, pinnedRevisionId, latest?.RevisionId, latestApproved?.RevisionId, outdated ? WorkspaceRecoveryClassification.Outdated : WorkspaceRecoveryClassification.Current, ToWireStatus(pinned.Status), false, true, "reuse_revision_keyed",
                outdated ? "Pinned approved revision is not the latest approved revision; exact pinned revision kept and flagged." : "Pinned approved revision is current.");
        }

        // Object reference without pinned revision (series / overlay / dose object id).
        if (role is "dose" or "overlay" && latest is not null && staleRevisionIds.Contains(latest.RevisionId))
        {
            return new(role, objectId, null, latest.RevisionId, latestApproved?.RevisionId, WorkspaceRecoveryClassification.Invalidated, ToWireStatus(latest.Status), true, false, "do_not_use_as_current",
                "Latest revision of this result is marked stale by dependency invalidation; removed from restored active overlays/doses.");
        }
        if (latestApproved is null)
        {
            var status = latest is not null ? ToWireStatus(latest.Status) : "none";
            return new(role, objectId, null, latest?.RevisionId, null, WorkspaceRecoveryClassification.Draft, status, false, true, "reuse_revision_keyed",
                "Object has no approved revision; displayed content is unapproved draft and marked draft.");
        }
        return new(role, objectId, null, latest?.RevisionId, latestApproved.RevisionId, WorkspaceRecoveryClassification.Current, "approved", false, true, "reuse_revision_keyed",
            "Object has an approved revision available for display manifest reload.");
    }

    private static ClinicalRevisionRecord? LatestRevision(IReadOnlyDictionary<Guid, List<ClinicalRevisionRecord>> map, Guid objectId) =>
        map.TryGetValue(objectId, out var list) ? list.OrderByDescending(r => r.RevisionNo).FirstOrDefault() : null;

    private static string ToWireStatus(ClinicalRevisionStatus status) => status switch
    {
        ClinicalRevisionStatus.Draft => "draft",
        ClinicalRevisionStatus.InReview => "in_review",
        ClinicalRevisionStatus.Approved => "approved",
        _ => status.ToString().ToLowerInvariant(),
    };

    private static IEnumerable<Guid> CollectObjectIds(WorkspaceSnapshotState state, IEnumerable<Guid> extraObjectIds)
    {
        foreach (var id in extraObjectIds) yield return id;
        foreach (var view in AllViews(state))
        {
            if (view.ActivePlanObjectId.HasValue) yield return view.ActivePlanObjectId.Value;
            if (view.PrimarySeriesObjectId.HasValue) yield return view.PrimarySeriesObjectId.Value;
            if (view.SecondarySeriesObjectId.HasValue) yield return view.SecondarySeriesObjectId.Value;
            foreach (var id in view.OverlayObjectIds) yield return id;
            foreach (var id in view.DoseObjectIds) yield return id;
            foreach (var id in view.SelectedObjectIds) yield return id;
        }
        foreach (var pv in state.PlanViewStates) yield return pv.PlanObjectId;
        foreach (var h in state.History) yield return h.ObjectId;
    }

    private static IEnumerable<WorkspaceViewState> AllViews(WorkspaceSnapshotState state)
    {
        foreach (var t in state.Tabs) yield return t.State;
        foreach (var v in state.SavedViews) yield return v.State;
        foreach (var h in state.History) yield return h.State;
        foreach (var pv in state.PlanViewStates)
        {
            yield return pv.State;
            foreach (var t in pv.Tabs) yield return t.State;
        }
    }
}
