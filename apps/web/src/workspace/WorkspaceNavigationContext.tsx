import {
  createContext,
  useCallback,
  useContext,
  useMemo,
  useState,
  useSyncExternalStore,
  type ReactNode,
} from "react";
import {
  createInitialWorkspaceState,
  isUsableWorkspaceState,
  recordNavigation,
  type WorkspaceSnapshotState,
} from "./navigation-state";

type StateUpdater = WorkspaceSnapshotState | ((current: WorkspaceSnapshotState) => WorkspaceSnapshotState);

interface WorkspaceNavigationContextValue {
  state: WorkspaceSnapshotState;
  setState: (next: StateUpdater) => void;
  /** Loads a server-issued snapshot for this patient, or initializes an empty local state. */
  hydrate: (patientId: string, snapshot: unknown) => void;
  /** Records a visited object/revision in the shared back/forward history. */
  recordObjectNavigation: (entry: {
    patientId: string;
    objectId: string;
    revisionId?: string | null;
    routeKind: "object" | "patient" | "plan" | "saved_view";
    label: string;
  }) => void;
}

const WorkspaceNavigationContext = createContext<WorkspaceNavigationContextValue | null>(null);

// Shared fallback store for hosts that render clinical views without the provider (for example
// isolated component tests). All consumers then observe the same navigation state.
let fallbackState = createInitialWorkspaceState("");
const fallbackListeners = new Set<() => void>();
const fallbackStore = {
  getState: () => fallbackState,
  setState: (updater: StateUpdater) => {
    fallbackState = typeof updater === "function" ? updater(fallbackState) : updater;
    for (const listener of fallbackListeners) listener();
  },
  subscribe: (listener: () => void) => {
    fallbackListeners.add(listener);
    return () => fallbackListeners.delete(listener);
  },
};

/** Shared, client-local navigation state across clinical routes; never mutates clinical objects. */
export function WorkspaceNavigationProvider({ children }: { children: ReactNode }) {
  const [state, setState] = useState<WorkspaceSnapshotState>(() => createInitialWorkspaceState(""));

  const hydrate = useCallback((patientId: string, snapshot: unknown) => {
    setState(isUsableWorkspaceState(snapshot) && snapshot.patientId === patientId
      ? snapshot
      : createInitialWorkspaceState(patientId));
  }, []);

  const recordObjectNavigation = useCallback(
    (entry: {
      patientId: string;
      objectId: string;
      revisionId?: string | null;
      routeKind: "object" | "patient" | "plan" | "saved_view";
      label: string;
    }) => {
      if (!entry.patientId || !entry.objectId) return;
      setState((current) => {
        const base = current.patientId === entry.patientId ? current : createInitialWorkspaceState(entry.patientId);
        return recordNavigation(base, {
          patientId: entry.patientId,
          objectId: entry.objectId,
          revisionId: entry.revisionId ?? null,
          routeKind: entry.routeKind,
          label: entry.label,
          state: base.tabs[0]!.state,
        });
      });
    },
    [],
  );

  const value = useMemo(
    () => ({ state, setState, hydrate, recordObjectNavigation }),
    [state, hydrate, recordObjectNavigation],
  );
  return <WorkspaceNavigationContext.Provider value={value}>{children}</WorkspaceNavigationContext.Provider>;
}

export function useWorkspaceNavigation(): WorkspaceNavigationContextValue {
  const context = useContext(WorkspaceNavigationContext);
  const fallback = useSyncExternalStore(fallbackStore.subscribe, fallbackStore.getState);
  const fallbackValue = useMemo<WorkspaceNavigationContextValue>(
    () => ({
      state: fallback,
      setState: fallbackStore.setState,
      hydrate: (patientId: string, snapshot: unknown) => {
        fallbackStore.setState(isUsableWorkspaceState(snapshot) && snapshot.patientId === patientId
          ? snapshot
          : createInitialWorkspaceState(patientId));
      },
      recordObjectNavigation: (entry) => {
        if (!entry.patientId || !entry.objectId) return;
        fallbackStore.setState((current) => {
          const base = current.patientId === entry.patientId ? current : createInitialWorkspaceState(entry.patientId);
          return recordNavigation(base, {
            patientId: entry.patientId,
            objectId: entry.objectId,
            revisionId: entry.revisionId ?? null,
            routeKind: entry.routeKind,
            label: entry.label,
            state: base.tabs[0]!.state,
          });
        });
      },
    }),
    [fallback],
  );
  return context ?? fallbackValue;
}
