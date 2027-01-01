import { useCallback, useEffect, useRef, useState } from "react";
import { RadPlanApiError, toProblemError, type RadPlanClient } from "@radplan/contracts-client";
import {
  applyTabs,
  createInitialWorkspaceState,
  goBack,
  goForward,
  restoreView,
  saveView,
  switchPlan,
  type WorkspaceSnapshotResponse,
  type WorkspaceSnapshotState,
} from "./navigation-state";
import { useWorkspaceNavigation } from "./WorkspaceNavigationContext";
import { canHydrateRecovery, type WorkspaceRecoveryReport } from "./recovery-state";
import type { MultiViewTab } from "./multi-view";

export type WorkspaceSyncStatus = "idle" | "loading" | "saving" | "saved" | "conflict" | "error";

export interface WorkspaceSyncDiagnostic {
  titleKey: string;
  consequenceKey: string;
  actionKey: string;
  detail?: string;
  traceId?: string;
}

export interface WorkspaceSnapshotSync {
  status: WorkspaceSyncStatus;
  version: number;
  workspaceId: string | null;
  diagnostic: WorkspaceSyncDiagnostic | null;
  switchPlan: (planObjectId: string, options?: { revisionId?: string | null; label?: string }) => void;
  saveNamedView: (label: string) => void;
  restoreNamedView: (viewId: string) => void;
  back: () => void;
  forward: () => void;
  updateTabs: (tabs: readonly MultiViewTab[], activeTabId: string) => void;
  saveNow: () => Promise<void>;
  reload: () => Promise<void>;
  recover: () => Promise<boolean>;
  recovering: boolean;
  recoveryReport: WorkspaceRecoveryReport | null;
}

/**
 * Synchronizes the shared client-local navigation state with the versioned workspace snapshot API
 * (F2.4 T2.4.5, IF-15). Writes are conditional on the server ETag and carry an idempotency key;
 * conflicts and interrupted writes surface actionable diagnostics and never overwrite clinical data
 * or silently discard the user's local view state.
 */
export function useWorkspaceSnapshotSync(
  client: RadPlanClient,
  patientId: string,
  enabled: boolean,
): WorkspaceSnapshotSync {
  const { state, setState, hydrate } = useWorkspaceNavigation();
  const [status, setStatus] = useState<WorkspaceSyncStatus>("idle");
  const [version, setVersion] = useState(0);
  const [workspaceId, setWorkspaceId] = useState<string | null>(null);
  const [diagnostic, setDiagnostic] = useState<WorkspaceSyncDiagnostic | null>(null);
  const [recovering, setRecovering] = useState(false);
  const [recoveryReport, setRecoveryReport] = useState<WorkspaceRecoveryReport | null>(null);

  const versionRef = useRef(0);
  const workspaceIdRef = useRef<string | null>(null);
  const inFlightRef = useRef(false);
  const dirtyRef = useRef<WorkspaceSnapshotState | null>(null);
  const pendingKeyRef = useRef<string | null>(null);
  const loadedPatientRef = useRef<string | null>(null);

  const problemDiagnostic = useCallback((error: unknown, titleKey: string): WorkspaceSyncDiagnostic => {
    const problem = error instanceof RadPlanApiError
      ? error.problem
      : toProblemError(new Response(null, { status: 500 }), undefined).problem;
    return {
      titleKey,
      consequenceKey: "workspace.errorConsequence",
      actionKey: "workspace.errorAction",
      detail: problem.detail,
      traceId: problem.traceId,
    };
  }, []);

  const adoptSnapshot = useCallback(
    (snapshot: WorkspaceSnapshotResponse, restoreState: boolean) => {
      workspaceIdRef.current = snapshot.workspaceId;
      versionRef.current = snapshot.snapshotVersion;
      setWorkspaceId(snapshot.workspaceId);
      setVersion(snapshot.snapshotVersion);
      // Only a GET load adopts server state into the view. A PUT response must never overwrite
      // newer local edits made while the write was in flight.
      if (restoreState && snapshot.state.patientId === patientId) {
        hydrate(patientId, snapshot.state);
      }
    },
    [hydrate, patientId],
  );

  const load = useCallback(async () => {
    if (!enabled || !patientId) return;
    setStatus("loading");
    setDiagnostic(null);
    loadedPatientRef.current = patientId;
    try {
      const response = await client.GET("/api/v1/workspaces", {
        params: { query: { patientId } },
      });
      if (response.data) {
        const snapshot = response.data[0];
        if (snapshot) {
          adoptSnapshot(snapshot, true);
          setStatus("saved");
          return;
        }
      }
      // No snapshot yet: keep the local state and create the workspace on the first save.
      workspaceIdRef.current = null;
      versionRef.current = 0;
      setWorkspaceId(null);
      setVersion(0);
      // Never wipe local edits made before the initial snapshot query resolved.
      setState((current) => current.patientId === patientId ? current : createInitialWorkspaceState(patientId));
      setStatus("idle");
    } catch (error) {
      setStatus("error");
      setDiagnostic(problemDiagnostic(error, "workspace.loadErrorTitle"));
    }
  }, [adoptSnapshot, client, enabled, patientId, problemDiagnostic, setState]);

  const writeSnapshot = useCallback(async (snapshotState: WorkspaceSnapshotState) => {
    if (!enabled || !patientId || snapshotState.patientId !== patientId) return;
    if (inFlightRef.current) {
      dirtyRef.current = snapshotState;
      return;
    }
    inFlightRef.current = true;
    setStatus("saving");
    const id = workspaceIdRef.current ?? crypto.randomUUID();
    const expected = versionRef.current;
    const key = pendingKeyRef.current ?? crypto.randomUUID();
    pendingKeyRef.current = key;
    try {
      const response = await client.PUT("/api/v1/workspaces/{workspaceId}", {
        params: { path: { workspaceId: id } },
        headers: {
          "If-Match": `"v${expected}"`,
          "Idempotency-Key": key,
        },
        body: {
          patientId,
          expectedSnapshotVersion: expected,
          state: snapshotState,
        },
      });
      if (response.data) {
        adoptSnapshot(response.data, false);
        pendingKeyRef.current = null;
        if (!dirtyRef.current) {
          setStatus("saved");
          setDiagnostic(null);
        }
      } else {
        const problem = toProblemError(response.response, response.error).problem;
        const conflict = problem.status === 409 || problem.status === 412 || problem.status === 428;
        setStatus(conflict ? "conflict" : "error");
        setDiagnostic({
          titleKey: conflict ? "workspace.conflictTitle" : "workspace.saveErrorTitle",
          consequenceKey: "workspace.errorConsequence",
          actionKey: conflict ? "workspace.conflictAction" : "workspace.errorAction",
          detail: problem.detail,
          traceId: problem.traceId,
        });
      }
    } catch (error) {
      setStatus("error");
      setDiagnostic(problemDiagnostic(error, "workspace.saveErrorTitle"));
    } finally {
      inFlightRef.current = false;
      const pending = dirtyRef.current;
      dirtyRef.current = null;
      if (pending && pending !== snapshotState) {
        void writeSnapshot(pending);
      }
    }
  }, [adoptSnapshot, client, enabled, patientId, problemDiagnostic]);

  useEffect(() => {
    if (!enabled || !patientId || loadedPatientRef.current === patientId) return;
    void load();
  }, [enabled, load, patientId]);

  const commit = useCallback(
    (updater: (current: WorkspaceSnapshotState) => WorkspaceSnapshotState) => {
      const base = state.patientId === patientId ? state : {
        ...state,
        patientId,
        activeTabId: state.tabs[0]?.tabId ?? "tab-1",
      };
      const next = updater(base);
      setState(next);
      void writeSnapshot(next);
    },
    [patientId, setState, state, writeSnapshot],
  );

  const recover = useCallback(async (): Promise<boolean> => {
    const id = workspaceIdRef.current;
    if (!enabled || !patientId || !id || recovering) return false;
    setRecovering(true);
    try {
      const response = await client.POST("/api/v1/workspaces/{workspaceId}/recovery", {
        params: { path: { workspaceId: id } },
      });
      const report = response.data as unknown as WorkspaceRecoveryReport | undefined;
      if (response.data && canHydrateRecovery(report, patientId)) {
        workspaceIdRef.current = report.workspaceId;
        versionRef.current = report.snapshotVersion;
        dirtyRef.current = null;
        pendingKeyRef.current = null;
        setWorkspaceId(report.workspaceId);
        setVersion(report.snapshotVersion);
        hydrate(patientId, report.restoredState);
        setRecoveryReport(report);
        setStatus("saved");
        setDiagnostic(null);
        return true;
      }
      const summary = (response.data as unknown as WorkspaceRecoveryReport | undefined)?.summaryMessage;
      setRecoveryReport(null);
      setStatus("conflict");
      setDiagnostic({
        titleKey: "workspace.recoveryRefusedTitle",
        consequenceKey: "workspace.errorConsequence",
        actionKey: "workspace.recoveryRefusedAction",
        detail: summary,
      });
      return false;
    } catch (error) {
      setStatus("error");
      setDiagnostic(problemDiagnostic(error, "workspace.recoveryErrorTitle"));
      return false;
    } finally {
      setRecovering(false);
    }
  }, [client, enabled, hydrate, patientId, problemDiagnostic, recovering]);

  return {
    status,
    version,
    workspaceId,
    recover,
    recovering,
    recoveryReport,
    diagnostic,
    switchPlan: (planObjectId, options) =>
      commit((current) => switchPlan(current, planObjectId, options)),
    saveNamedView: (label) =>
      commit((current) => saveView(current, label)),
    restoreNamedView: (viewId) =>
      commit((current) => restoreView(current, viewId)),
    back: () => commit(goBack),
    forward: () => commit(goForward),
    updateTabs: (tabs, activeTabId) =>
      commit((current) => applyTabs(current, tabs, activeTabId)),
    saveNow: async () => writeSnapshot(state),
    reload: load,
  };
}
