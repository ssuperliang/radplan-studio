using Microsoft.EntityFrameworkCore;

namespace RadPlan.Persistence.Clinical;

/// <summary>Stable machine-readable freshness classifications for a referenced clinical revision (F2.5 T2.5.4).</summary>
public static class RevisionFreshnessState
{
    public const string CurrentApproved = "current_approved";
    public const string Draft = "draft";
    public const string InReview = "in_review";
    public const string Superseded = "superseded";
    public const string Stale = "stale";
    public const string TokenMismatch = "token_mismatch";
    public const string CrossObjectMismatch = "cross_object_mismatch";
    public const string RevisionMissing = "revision_missing";
    public const string ObjectMissing = "object_missing";
}

public sealed record RevisionFreshnessQueryItem(
    string? ItemId,
    Guid ObjectId,
    Guid RevisionId,
    string? ExpectedRevisionToken = null);

public sealed record RevisionFreshnessQueryRequest(IReadOnlyList<RevisionFreshnessQueryItem>? Items);

public sealed record RevisionFreshnessItemResult(
    string? ItemId,
    Guid ObjectId,
    Guid RevisionId,
    string State,
    bool IsApproved,
    bool IsCurrentApproved,
    bool IsDependencyStale,
    bool TokenMatches,
    bool IsSafeAsCurrent,
    string ActionCode,
    string Diagnostic);

public sealed record RevisionFreshnessResponse(
    DateTimeOffset CheckedAt,
    string Mode,
    bool DatabaseReachable,
    IReadOnlyList<RevisionFreshnessItemResult> Items);

/// <summary>
/// Read-only freshness oracle (F2.5 T2.5.4, TPS-FR-006/009/010, ADR-007). Re-verifies cached
/// workspace/viewport revision references against the authoritative store so a cached overlay,
/// dose or plan is NEVER silently treated as the current clinical result. Approved rows are
/// never mutated; stale state is derived from dependency invalidation flags and current
/// approved-revision position.
/// </summary>
public sealed class ClinicalRevisionFreshnessService(IDbContextFactory<RadPlanDbContext> contextFactory)
{
    public const int MaxItemsPerRequest = 200;

    public async Task<IReadOnlyList<RevisionFreshnessItemResult>> EvaluateAsync(
        IReadOnlyList<RevisionFreshnessQueryItem>? items,
        CancellationToken cancellationToken = default)
    {
        if (items is null)
        {
            throw new ArgumentException("items is required (may be an empty array).", nameof(items));
        }
        if (items.Count > MaxItemsPerRequest)
        {
            throw new ArgumentException($"items exceeds the maximum batch size of {MaxItemsPerRequest}.", nameof(items));
        }
        if (items.Count == 0)
        {
            return [];
        }

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var requestedObjectIds = items.Select(item => item.ObjectId).ToHashSet();
        var requestedRevisionIds = items.Select(item => item.RevisionId).ToHashSet();

        var objects = await context.ClinicalObjects
            .AsNoTracking()
            .Where(row => requestedObjectIds.Contains(row.ObjectId))
            .Select(row => new { row.ObjectId })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var existingObjectIds = objects.Select(row => row.ObjectId).ToHashSet();

        var revisions = await context.ClinicalRevisions
            .AsNoTracking()
            .Where(row => requestedRevisionIds.Contains(row.RevisionId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var revisionsById = revisions.ToDictionary(row => row.RevisionId);

        // Collect all revisions of any touched objects so latest approved revision number and
        // supersession are computed against authoritative current state, not just requested rows.
        var touchedObjectIds = revisions.Select(row => row.ObjectId).Concat(requestedObjectIds).ToHashSet();
        var approvedByObject = await context.ClinicalRevisions
            .AsNoTracking()
            .Where(row => touchedObjectIds.Contains(row.ObjectId) && row.Status == ClinicalRevisionStatus.Approved)
            .GroupBy(row => row.ObjectId)
            .Select(group => new { ObjectId = group.Key, LatestRevisionNo = group.Max(row => row.RevisionNo) })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var latestApprovedNoByObject = approvedByObject.ToDictionary(row => row.ObjectId, row => row.LatestRevisionNo);

        var staleRevisionIds = await context.ClinicalDependencies
            .AsNoTracking()
            .Where(row => requestedRevisionIds.Contains(row.DependentRevisionId)
                && row.Status == ClinicalDependencyStatus.Stale)
            .Select(row => row.DependentRevisionId)
            .Distinct()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var staleSet = staleRevisionIds.ToHashSet();

        return items.Select(item =>
        {
            if (!existingObjectIds.Contains(item.ObjectId))
            {
                return Build(item, RevisionFreshnessState.ObjectMissing, false, false, false, false,
                    "verify_object_identity",
                    "Referenced clinical object no longer exists in the authoritative store; remove it from the workspace view.");
            }

            if (!revisionsById.TryGetValue(item.RevisionId, out var revision))
            {
                return Build(item, RevisionFreshnessState.RevisionMissing, false, false, false, false,
                    "reload_revision_list",
                    "Pinned revision does not exist; reload the object's revision list and select an explicit revision.");
            }

            if (revision.ObjectId != item.ObjectId)
            {
                return Build(item, RevisionFreshnessState.CrossObjectMismatch, false, false, false, false,
                    "remove_mismatched_reference",
                    "Pinned revision belongs to a different clinical object; reference refused to prevent cross-object confusion.");
            }

            var tokenMatches = string.IsNullOrWhiteSpace(item.ExpectedRevisionToken)
                || string.Equals(item.ExpectedRevisionToken, revision.RevisionToken, StringComparison.Ordinal);
            var isApproved = revision.Status == ClinicalRevisionStatus.Approved;
            var latestApprovedNo = latestApprovedNoByObject.TryGetValue(item.ObjectId, out var value) ? value : 0;
            var isCurrentApproved = isApproved && revision.RevisionNo == latestApprovedNo;
            var isDependencyStale = staleSet.Contains(revision.RevisionId);

            if (isDependencyStale)
            {
                return Build(item, RevisionFreshnessState.Stale, isApproved, isCurrentApproved, isDependencyStale, tokenMatches,
                    "do_not_use_stale_recompute",
                    "This revision's upstream inputs were superseded after its approval; it is invalidated and must not be used as a current clinical result until recomputed/reapproved.");
            }
            if (!isApproved)
            {
                if (!tokenMatches)
                {
                    return Build(item, RevisionFreshnessState.TokenMismatch, false, false, false, false,
                        "refresh_unsynced_draft",
                        "Draft content changed on the server since it was displayed (revision token differs); refresh and re-apply local edits before approving.");
                }
                return revision.Status == ClinicalRevisionStatus.InReview
                    ? Build(item, RevisionFreshnessState.InReview, false, false, false, true,
                        "complete_review_before_approval",
                        "Revision is in review and is not yet an approved clinical result; it must remain labelled unapproved.")
                    : Build(item, RevisionFreshnessState.Draft, false, false, false, true,
                        "finish_draft_before_approval",
                        "Revision is still a draft (unapproved); local unsynced edits are not persisted and it is not an approved clinical result.");
            }
            if (!isCurrentApproved)
            {
                return Build(item, RevisionFreshnessState.Superseded, true, false, false, tokenMatches,
                    "refresh_to_current_approved",
                    $"Revision {revision.RevisionNo} is superseded by approved revision {latestApprovedNo}; the exact pinned revision is preserved for traceability but is not current.");
            }
            if (!tokenMatches)
            {
                return Build(item, RevisionFreshnessState.TokenMismatch, true, true, false, false,
                    "reload_revision_token",
                    "Cached revision token does not match the authoritative revision token; reload before any conditional write or approval.");
            }

            return Build(item, RevisionFreshnessState.CurrentApproved, true, true, false, true,
                "none",
                "Pinned revision is the current approved revision and its dependency graph is current.");
        }).ToList();
    }

    private static RevisionFreshnessItemResult Build(
        RevisionFreshnessQueryItem item,
        string state,
        bool isApproved,
        bool isCurrentApproved,
        bool isDependencyStale,
        bool tokenMatches,
        string actionCode,
        string diagnostic) =>
        new(
            item.ItemId,
            item.ObjectId,
            item.RevisionId,
            state,
            isApproved,
            isCurrentApproved,
            isDependencyStale,
            tokenMatches,
            IsSafeAsCurrent: state == RevisionFreshnessState.CurrentApproved && isApproved && isCurrentApproved && !isDependencyStale && tokenMatches,
            actionCode,
            diagnostic);
}
