import { isUsableWorkspaceState, type WorkspaceSnapshotState } from "./navigation-state";

export type RecoveryClassification =
  | "current"
  | "draft"
  | "outdated"
  | "invalidated"
  | "missing"
  | "access_revoked"
  | "unpinned";

export interface WorkspaceRecoveryReference {
  role: string;
  objectId: string;
  pinnedRevisionId: string | null;
  currentLatestRevisionId: string | null;
  currentApprovedRevisionId: string | null;
  classification: RecoveryClassification | string;
  revisionStatus: string | null;
  isStale: boolean;
  keptInRestoredView: boolean;
  cacheAction: string;
  diagnostic: string;
}

export interface WorkspaceRecoveryReport {
  workspaceId: string;
  patientId: string;
  snapshotVersion: number;
  eTag?: string;
  stateSchemaVersion: string;
  contextKind: string;
  courseId: string | null;
  status: string;
  canRestoreUi: boolean;
  restoredState: WorkspaceSnapshotState | null;
  references: WorkspaceRecoveryReference[];
  hasDraftWork: boolean;
  droppedOverlayCount: number;
  droppedDoseCount: number;
  summaryMessage: string;
}

/** Fail-closed guard: only a server-approved recovery report with a valid UI state may hydrate views. */
export function canHydrateRecovery(report: unknown, patientId: string): report is WorkspaceRecoveryReport {
  if (!report || typeof report !== "object") return false;
  const candidate = report as Partial<WorkspaceRecoveryReport>;
  return (
    candidate.canRestoreUi === true
    && typeof candidate.workspaceId === "string"
    && typeof candidate.patientId === "string"
    && candidate.patientId === patientId
    && typeof candidate.snapshotVersion === "number"
    && isUsableWorkspaceState(candidate.restoredState)
    && candidate.restoredState.patientId === patientId
  );
}
