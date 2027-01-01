/**
 * Pure offline / disconnected / stale-reference rules (F2.5 T2.5.4, TPS-FR-006, 009-010, 188).
 * No React or network dependencies so the safety invariants are unit-testable in isolation:
 *
 * 1. A cached clinical result is NEVER marked usable as current while offline, unverified or in
 *    downtime read-only mode — even if its last known server state was `current_approved`.
 * 2. Revoked authorization hides the current-data affordance and recommends purging local cache.
 * 3. Approval is refused unless online, not in downtime mode, permitted by the server-issued
 *    session, server-verified on the exact revision token the user is looking at, and free of
 *    unsynced local edits.
 */

export type ConnectivityMode = "online" | "offline" | "degraded_read_only" | "unknown";

export type RevisionFreshnessState =
  | "current_approved"
  | "draft"
  | "in_review"
  | "superseded"
  | "stale"
  | "token_mismatch"
  | "cross_object_mismatch"
  | "revision_missing"
  | "object_missing";

export interface RevisionFreshnessItem {
  itemId: string | null;
  objectId: string;
  revisionId: string;
  state: RevisionFreshnessState;
  isApproved: boolean;
  isCurrentApproved: boolean;
  isDependencyStale: boolean;
  tokenMatches: boolean;
  isSafeAsCurrent: boolean;
  actionCode: string;
  diagnostic: string;
}

export interface RevisionFreshnessResponse {
  checkedAt: string;
  mode: string;
  databaseReachable: boolean;
  items: RevisionFreshnessItem[];
}

export interface ClinicalModeInfo {
  mode: string;
  readOnly: boolean;
  canApprove: boolean;
  canEditDrafts: boolean;
  canReadApproved: boolean;
  operatorDowntimeReadOnly: boolean;
  databaseReachable: boolean;
  checkedAt: string;
  reason: string;
}

export interface WatchedRevisionReference {
  itemId: string;
  objectId: string;
  revisionId: string;
  expectedRevisionToken?: string | null;
}

export type OfflineMessageKey =
  | "offline.labelCurrentApproved"
  | "offline.labelOfflineUnverified"
  | "offline.labelUnverified"
  | "offline.labelStale"
  | "offline.labelSuperseded"
  | "offline.labelDraft"
  | "offline.labelInReview"
  | "offline.labelTokenMismatch"
  | "offline.labelMissing"
  | "offline.labelCrossObject"
  | "offline.labelAccessRevoked"
  | "offline.labelDowntimeCached";

export interface CachedReferenceAssessment {
  classification: string;
  /** True ONLY when the reference was just verified online as the current, non-stale approved revision. */
  isUsableAsCurrent: boolean;
  cacheAction: "reuse_online_verified" | "reuse_read_only_labelled" | "refresh_from_server" | "do_not_use_stale" | "purge_local_cache";
  labelKey: OfflineMessageKey;
}

const FRESHNESS_STATES: ReadonlySet<string> = new Set<string>([
  "current_approved",
  "draft",
  "in_review",
  "superseded",
  "stale",
  "token_mismatch",
  "cross_object_mismatch",
  "revision_missing",
  "object_missing",
]);

/** Defensive runtime guard: malformed payloads are never trusted as freshness evidence. */
export function isRevisionFreshnessItem(value: unknown): value is RevisionFreshnessItem {
  if (typeof value !== "object" || value === null) return false;
  const row = value as Record<string, unknown>;
  return (
    typeof row.objectId === "string" &&
    typeof row.revisionId === "string" &&
    typeof row.state === "string" &&
    FRESHNESS_STATES.has(row.state) &&
    typeof row.isSafeAsCurrent === "boolean" &&
    typeof row.isApproved === "boolean" &&
    typeof row.isCurrentApproved === "boolean" &&
    typeof row.isDependencyStale === "boolean" &&
    typeof row.tokenMatches === "boolean" &&
    typeof row.actionCode === "string" &&
    typeof row.diagnostic === "string"
  );
}

export interface CachedReferenceInput {
  connectivity: ConnectivityMode;
  downtimeReadOnly: boolean;
  server?: RevisionFreshnessItem | null;
  accessRevoked?: boolean;
}

export function evaluateCachedReference(input: CachedReferenceInput): CachedReferenceAssessment {
  if (input.accessRevoked) {
    return {
      classification: "access_revoked",
      isUsableAsCurrent: false,
      cacheAction: "purge_local_cache",
      labelKey: "offline.labelAccessRevoked",
    };
  }

  const server = input.server ?? null;
  if (server) {
    if (server.state === "stale") {
      return {
        classification: "stale_invalidated",
        isUsableAsCurrent: false,
        cacheAction: "do_not_use_stale",
        labelKey: "offline.labelStale",
      };
    }
    if (server.state === "superseded") {
      return {
        classification: "superseded",
        isUsableAsCurrent: false,
        cacheAction: "refresh_from_server",
        labelKey: "offline.labelSuperseded",
      };
    }
    if (server.state === "cross_object_mismatch") {
      return {
        classification: "cross_object_mismatch",
        isUsableAsCurrent: false,
        cacheAction: "do_not_use_stale",
        labelKey: "offline.labelCrossObject",
      };
    }
    if (server.state === "revision_missing" || server.state === "object_missing") {
      return {
        classification: server.state,
        isUsableAsCurrent: false,
        cacheAction: "refresh_from_server",
        labelKey: "offline.labelMissing",
      };
    }
    if (server.state === "token_mismatch") {
      return {
        classification: "token_mismatch",
        isUsableAsCurrent: false,
        cacheAction: "refresh_from_server",
        labelKey: "offline.labelTokenMismatch",
      };
    }
    if (server.state === "draft") {
      return {
        classification: "draft_unapproved",
        isUsableAsCurrent: false,
        cacheAction: "reuse_read_only_labelled",
        labelKey: "offline.labelDraft",
      };
    }
    if (server.state === "in_review") {
      return {
        classification: "in_review_unapproved",
        isUsableAsCurrent: false,
        cacheAction: "reuse_read_only_labelled",
        labelKey: "offline.labelInReview",
      };
    }
  }

  // From here: server is current_approved (or unverified). Connectivity decides cache usability.
  if (input.downtimeReadOnly || input.connectivity === "degraded_read_only") {
    return {
      classification: server ? "downtime_cached_approved" : "downtime_unverified_cache",
      isUsableAsCurrent: false,
      cacheAction: "reuse_read_only_labelled",
      labelKey: "offline.labelDowntimeCached",
    };
  }
  if (input.connectivity !== "online") {
    return {
      classification: server ? "offline_cached_previously_current" : "offline_unverified_cache",
      isUsableAsCurrent: false,
      cacheAction: "reuse_read_only_labelled",
      labelKey: "offline.labelOfflineUnverified",
    };
  }
  if (!server || server.state !== "current_approved") {
    return {
      classification: "unverified_online",
      isUsableAsCurrent: false,
      cacheAction: "refresh_from_server",
      labelKey: "offline.labelUnverified",
    };
  }
  return {
    classification: "current_approved_verified",
    isUsableAsCurrent: true,
    cacheAction: "reuse_online_verified",
    labelKey: "offline.labelCurrentApproved",
  };
}

export type ClinicalActionKind = "approve" | "edit_draft" | "acquire_lease" | "view_cached";

export interface ClinicalActionGateInput {
  action: ClinicalActionKind;
  connectivity: ConnectivityMode;
  downtimeReadOnly: boolean;
  /** Server-issued permission strings from `SessionInfo.permissions` (fail closed when omitted). */
  permissions: readonly string[];
  /** Freshness classification obtained from a successful server check (never from local cache). */
  targetState?: RevisionFreshnessState | null;
  /** Revision token the server reported during the last successful freshness check. */
  serverVerifiedRevisionToken?: string | null;
  /** Revision token of the content the user is currently viewing and intends to approve. */
  viewedRevisionToken?: string | null;
  /** True when local unsynced edits exist on the target that are not yet in the server revision. */
  hasUnsyncedLocalEdits?: boolean;
}

export type OfflineActionReasonKey =
  | "offline.reasonPermission"
  | "offline.reasonDowntime"
  | "offline.reasonOfflineApprove"
  | "offline.reasonOfflineEdit"
  | "offline.reasonUnverified"
  | "offline.reasonTargetNotApprovable"
  | "offline.reasonUnsyncedLocalEdits"
  | "offline.reasonRevisionViewMismatch";

export interface ClinicalActionDecision {
  allowed: boolean;
  reasonKey: OfflineActionReasonKey | null;
}

/**
 * Actionability gate. Approval is the strictest gate: never approves offline, in downtime mode,
 * without permission, against a non-draft/non-review target, when the server's current token for
 * the target differs from what the user sees, or while unsynced local edits exist.
 */
export function canPerformClinicalAction(input: ClinicalActionGateInput): ClinicalActionDecision {
  if (input.action === "view_cached") {
    return { allowed: true, reasonKey: null };
  }

  const requiredPermission = input.action === "approve" ? "plan.approve" : "plan.edit";
  if (!input.permissions.includes(requiredPermission)) {
    return { allowed: false, reasonKey: "offline.reasonPermission" };
  }

  if (input.downtimeReadOnly) {
    return { allowed: false, reasonKey: "offline.reasonDowntime" };
  }
  if (input.connectivity !== "online") {
    return {
      allowed: false,
      reasonKey: input.action === "approve" ? "offline.reasonOfflineApprove" : "offline.reasonOfflineEdit",
    };
  }

  if (input.action === "approve") {
    if (!input.targetState) {
      return { allowed: false, reasonKey: "offline.reasonUnverified" };
    }
    if (input.targetState !== "draft" && input.targetState !== "in_review") {
      return { allowed: false, reasonKey: "offline.reasonTargetNotApprovable" };
    }
    if (input.hasUnsyncedLocalEdits) {
      return { allowed: false, reasonKey: "offline.reasonUnsyncedLocalEdits" };
    }
    if (
      !input.serverVerifiedRevisionToken ||
      !input.viewedRevisionToken ||
      input.serverVerifiedRevisionToken !== input.viewedRevisionToken
    ) {
      return { allowed: false, reasonKey: "offline.reasonRevisionViewMismatch" };
    }
  }

  return { allowed: true, reasonKey: null };
}
