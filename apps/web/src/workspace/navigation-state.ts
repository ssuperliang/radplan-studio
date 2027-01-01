import {
  createMultiViewTab,
  DEFAULT_CROSSHAIR,
  type MultiViewLayout,
  type MultiViewTab,
} from "./multi-view";

/**
 * Strongly-typed mirror of the OpenAPI workspace snapshot contract (F2.4 T2.4.5, IF-15).
 * Kept explicit so client state operations have full type checking instead of relying on the
 * generated union of string/number JSON representations.
 */
export interface WorkspaceViewportState {
  zoom: number;
  windowCenter: number;
  windowWidth: number;
  sliceIndex: number;
}

export interface WorkspaceCrosshair {
  /** Patient coordinates in millimetres. */
  xMm: number;
  yMm: number;
  zMm: number;
}

export interface WorkspaceViewState {
  activePlanObjectId: string | null;
  activePlanRevisionId: string | null;
  layout: string;
  primarySeriesObjectId: string | null;
  secondarySeriesObjectId: string | null;
  linked: boolean;
  overlayObjectIds: string[];
  doseObjectIds: string[];
  selectedObjectIds: string[];
  crosshairMm: WorkspaceCrosshair;
  viewport: WorkspaceViewportState;
}

export interface WorkspaceTabState {
  tabId: string;
  title: string;
  state: WorkspaceViewState;
}

export interface WorkspaceSavedView {
  viewId: string;
  label: string;
  patientId: string;
  planObjectId: string | null;
  state: WorkspaceViewState;
  updatedAt: string;
}

export interface WorkspaceHistoryEntry {
  entryId: string;
  patientId: string;
  objectId: string;
  revisionId: string | null;
  routeKind: string;
  label: string;
  state: WorkspaceViewState;
  visitedAt: string;
}

export interface WorkspacePlanViewState {
  planObjectId: string;
  revisionId: string | null;
  activeTabId: string;
  tabs: WorkspaceTabState[];
  state: WorkspaceViewState;
}

export interface WorkspaceSnapshotState {
  stateVersion: number;
  patientId: string;
  activeTabId: string;
  activePlanObjectId: string | null;
  tabs: WorkspaceTabState[];
  savedViews: WorkspaceSavedView[];
  history: WorkspaceHistoryEntry[];
  historyIndex: number;
  planViewStates: WorkspacePlanViewState[];
}

export interface WorkspaceSnapshotResponse {
  workspaceId: string;
  patientId: string;
  snapshotVersion: number;
  eTag: string;
  state: WorkspaceSnapshotState;
  createdAt: string;
  updatedAt: string;
}

export const WORKSPACE_STATE_VERSION = 1;
export const MAX_HISTORY_ENTRIES = 100;

const numberValue = (value: number | string | undefined | null, fallback = 0): number => {
  const parsed = typeof value === "number" ? value : Number(value);
  return Number.isFinite(parsed) ? parsed : fallback;
};

/** Converts client-local multi-view tab state into the versioned server contract (mm for crosshair). */
export function toWorkspaceViewState(
  tab: MultiViewTab,
  activePlanObjectId: string | null = null,
  activePlanRevisionId: string | null = null,
): WorkspaceViewState {
  return {
    activePlanObjectId,
    activePlanRevisionId,
    layout: tab.layout,
    primarySeriesObjectId: tab.primarySeriesObjectId,
    secondarySeriesObjectId: tab.secondarySeriesObjectId,
    linked: tab.linked,
    overlayObjectIds: [...tab.overlayObjectIds],
    doseObjectIds: [...tab.doseObjectIds],
    selectedObjectIds: tab.primarySeriesObjectId ? [tab.primarySeriesObjectId] : [],
    crosshairMm: {
      xMm: tab.crosshair.xMm,
      yMm: tab.crosshair.yMm,
      zMm: tab.crosshair.zMm,
    },
    viewport: {
      zoom: 1,
      windowCenter: 40,
      windowWidth: 400,
      sliceIndex: 0,
    },
  };
}

export function toMultiViewTab(entry: WorkspaceTabState): MultiViewTab {
  const view = entry.state;
  const crosshair = view.crosshairMm;
  return {
    id: entry.tabId,
    title: entry.title,
    layout: (view.layout as MultiViewLayout) || "single",
    primarySeriesObjectId: view.primarySeriesObjectId ?? null,
    secondarySeriesObjectId: view.secondarySeriesObjectId ?? null,
    linked: Boolean(view.linked),
    crosshair: crosshair
      ? {
          xMm: numberValue(crosshair.xMm),
          yMm: numberValue(crosshair.yMm),
          zMm: numberValue(crosshair.zMm),
        }
      : { ...DEFAULT_CROSSHAIR },
    overlayObjectIds: [...(view.overlayObjectIds ?? [])],
    doseObjectIds: [...(view.doseObjectIds ?? [])],
  };
}

export function activeTabFromState(state: WorkspaceSnapshotState): MultiViewTab | null {
  const found = state.tabs.find((tab) => tab.tabId === state.activeTabId) ?? state.tabs[0];
  return found ? toMultiViewTab(found) : null;
}

export function tabsFromState(state: WorkspaceSnapshotState): MultiViewTab[] {
  return state.tabs.map(toMultiViewTab);
}

export function createInitialWorkspaceState(
  patientId: string,
  primarySeriesObjectId: string | null = null,
): WorkspaceSnapshotState {
  const tab = createMultiViewTab(1, "tab-1", "View 1", primarySeriesObjectId);
  const view = toWorkspaceViewState(tab);
  return {
    stateVersion: WORKSPACE_STATE_VERSION,
    patientId,
    activeTabId: tab.id,
    activePlanObjectId: null,
    tabs: [{ tabId: tab.id, title: tab.title, state: view }],
    savedViews: [],
    history: [],
    historyIndex: 0,
    planViewStates: [],
  };
}

/** Captures the currently displayed tabs into the active plan's view state (never a clinical edit). */
function capturePlanState(state: WorkspaceSnapshotState): WorkspacePlanViewState[] {
  const planId = state.activePlanObjectId;
  if (!planId) return state.planViewStates;
  const active = state.tabs.find((tab) => tab.tabId === state.activeTabId) ?? state.tabs[0];
  if (!active) return state.planViewStates;
  const entry: WorkspacePlanViewState = {
    planObjectId: planId,
    revisionId: active.state.activePlanRevisionId ?? null,
    activeTabId: state.activeTabId,
    tabs: state.tabs.map((tab) => ({ tabId: tab.tabId, title: tab.title, state: tab.state })),
    state: active.state,
  };
  return [...state.planViewStates.filter((item) => item.planObjectId !== planId), entry];
}

/** Appends a history entry (truncating forward history) and keeps the bounded window. */
export function recordNavigation(
  state: WorkspaceSnapshotState,
  entry: Omit<WorkspaceHistoryEntry, "entryId" | "visitedAt">,
): WorkspaceSnapshotState {
  const historyEntry: WorkspaceHistoryEntry = {
    ...entry,
    entryId: crypto.randomUUID(),
    visitedAt: new Date().toISOString(),
  };
  const truncated = state.history.slice(0, state.historyIndex + 1);
  const history = [...truncated, historyEntry].slice(-MAX_HISTORY_ENTRIES);
  return { ...state, history, historyIndex: history.length - 1 };
}

export function canGoBack(state: WorkspaceSnapshotState): boolean {
  return state.historyIndex > 0;
}

export function canGoForward(state: WorkspaceSnapshotState): boolean {
  return state.historyIndex < state.history.length - 1;
}

export function goBack(state: WorkspaceSnapshotState): WorkspaceSnapshotState {
  if (!canGoBack(state)) return state;
  const index = state.historyIndex - 1;
  const entry = state.history[index];
  if (!entry) return state;
  return {
    ...state,
    historyIndex: index,
    activePlanObjectId: entry.state.activePlanObjectId ?? state.activePlanObjectId,
    tabs: state.tabs.map((tab) =>
      tab.tabId === state.activeTabId ? { ...tab, state: entry.state } : tab),
  };
}

export function goForward(state: WorkspaceSnapshotState): WorkspaceSnapshotState {
  if (!canGoForward(state)) return state;
  const index = state.historyIndex + 1;
  const entry = state.history[index];
  if (!entry) return state;
  return {
    ...state,
    historyIndex: index,
    activePlanObjectId: entry.state.activePlanObjectId ?? state.activePlanObjectId,
    tabs: state.tabs.map((tab) =>
      tab.tabId === state.activeTabId ? { ...tab, state: entry.state } : tab),
  };
}

/**
 * Switching plans saves the current plan's tabs/viewport/overlays and restores the target plan's
 * previous state from <c>planViewStates</c>. Never changes clinical active plan or approval state.
 */
export function switchPlan(
  state: WorkspaceSnapshotState,
  planObjectId: string,
  options?: { revisionId?: string | null; label?: string },
): WorkspaceSnapshotState {
  const revisionId = options?.revisionId ?? null;
  // With no previously active plan, the user's current view belongs to this patient context and
  // becomes the initial view of the chosen plan. Switching between two different plans never
  // carries overlays or frame context across implicitly (clinical safety).
  const previousPlanStates = state.activePlanObjectId === null
    ? (() => {
        const current = state.tabs.find((tab) => tab.tabId === state.activeTabId) ?? state.tabs[0];
        if (!current) return state.planViewStates;
        return [
          ...state.planViewStates.filter((entry) => entry.planObjectId !== planObjectId),
          {
            planObjectId,
            revisionId,
            activeTabId: state.activeTabId,
            tabs: state.tabs.map((tab) => ({ tabId: tab.tabId, title: tab.title, state: tab.state })),
            state: current.state,
          },
        ];
      })()
    : capturePlanState(state);
  const saved = previousPlanStates.find((entry) => entry.planObjectId === planObjectId);
  const activeTabId =
    saved && saved.tabs.some((tab) => tab.tabId === saved.activeTabId)
      ? saved.activeTabId
      : state.activeTabId;
  // A plan without a saved view starts from a clean default: overlays, dose comparison,
  // secondary series and crosshair from another plan are never carried over implicitly.
  const tabs = saved
    ? saved.tabs.map((tab) => ({ tabId: tab.tabId, title: tab.title, state: tab.state }))
    : state.tabs.map((tab) => ({
        ...tab,
        state: toWorkspaceViewState(
          {
            ...toMultiViewTab(tab),
            layout: "single",
            linked: false,
            secondarySeriesObjectId: null,
            crosshair: { ...DEFAULT_CROSSHAIR },
            overlayObjectIds: [],
            doseObjectIds: [],
          },
          planObjectId,
          revisionId,
        ),
      }));
  const active = tabs.find((tab) => tab.tabId === activeTabId) ?? tabs[0]!;
  const activeView: WorkspaceViewState = saved
    ? { ...active.state, activePlanObjectId: planObjectId, activePlanRevisionId: revisionId }
    : { ...active.state, activePlanObjectId: planObjectId, activePlanRevisionId: revisionId };

  const nextState: WorkspaceSnapshotState = {
    ...state,
    activeTabId: active.tabId,
    activePlanObjectId: planObjectId,
    tabs: tabs.map((tab) => (tab.tabId === active.tabId ? { ...tab, state: activeView } : tab)),
    planViewStates: previousPlanStates,
  };
  const captured = nextState.tabs.find((tab) => tab.tabId === nextState.activeTabId) ?? nextState.tabs[0]!;
  const withCurrentPlan: WorkspaceSnapshotState = {
    ...nextState,
    planViewStates: [
      ...nextState.planViewStates.filter((entry) => entry.planObjectId !== planObjectId),
      {
        planObjectId,
        revisionId,
        activeTabId: active.tabId,
        tabs: nextState.tabs.map((tab) => ({ tabId: tab.tabId, title: tab.title, state: tab.state })),
        state: captured.state,
      },
    ],
  };
  return recordNavigation(withCurrentPlan, {
    patientId: state.patientId,
    objectId: planObjectId,
    revisionId,
    routeKind: "plan",
    label: options?.label ?? planObjectId,
    state: captured.state,
  });
}

/** Persists the active view into the saved views list (within the 32-view server limit). */
export function saveView(
  state: WorkspaceSnapshotState,
  label: string,
  viewId: string = crypto.randomUUID(),
): WorkspaceSnapshotState {
  const trimmed = label.trim().slice(0, 256);
  if (!trimmed) return state;
  const active = state.tabs.find((tab) => tab.tabId === state.activeTabId) ?? state.tabs[0]!;
  if (!active) return state;
  const saved: WorkspaceSavedView = {
    viewId,
    label: trimmed,
    patientId: state.patientId,
    planObjectId: state.activePlanObjectId,
    state: active.state,
    updatedAt: new Date().toISOString(),
  };
  const savedViews = [...state.savedViews.filter((item) => item.viewId !== viewId), saved].slice(-32);
  return { ...state, savedViews };
}

/** Restores a saved view into the active tab and pushes a history entry. */
export function restoreView(state: WorkspaceSnapshotState, viewId: string): WorkspaceSnapshotState {
  const saved = state.savedViews.find((item) => item.viewId === viewId);
  if (!saved) return state;
  const next: WorkspaceSnapshotState = {
    ...state,
    activePlanObjectId: saved.planObjectId ?? state.activePlanObjectId,
    tabs: state.tabs.map((tab) => (tab.tabId === state.activeTabId ? { ...tab, state: saved.state } : tab)),
  };
  const active = next.tabs.find((tab) => tab.tabId === next.activeTabId) ?? next.tabs[0]!;
  return recordNavigation(next, {
    patientId: next.patientId,
    objectId: saved.planObjectId ?? saved.viewId,
    revisionId: saved.state.activePlanRevisionId,
    routeKind: "saved_view",
    label: saved.label,
    state: active.state,
  });
}

/** Updates tabs/active tab and mirrors the active plan's captured view state. */
export function applyTabs(
  state: WorkspaceSnapshotState,
  tabs: readonly MultiViewTab[],
  activeTabId: string,
): WorkspaceSnapshotState {
  const tabStates = tabs.map((tab) => {
    const existingRevision = state.tabs.find((entry) => entry.tabId === tab.id)?.state.activePlanRevisionId ?? null;
    return {
      tabId: tab.id,
      title: tab.title,
      state: toWorkspaceViewState(tab, state.activePlanObjectId, existingRevision),
    };
  });
  const next: WorkspaceSnapshotState = {
    ...state,
    activeTabId: tabStates.some((tab) => tab.tabId === activeTabId) ? activeTabId : tabStates[0]!.tabId,
    tabs: tabStates,
  };
  return { ...next, planViewStates: capturePlanState(next) };
}

/** Client-side defense in depth when hydrating a snapshot from the server. */
export function isUsableWorkspaceState(value: unknown): value is WorkspaceSnapshotState {
  if (!value || typeof value !== "object") return false;
  const candidate = value as Partial<WorkspaceSnapshotState>;
  return (
    candidate.stateVersion === WORKSPACE_STATE_VERSION
    && typeof candidate.patientId === "string"
    && Array.isArray(candidate.tabs)
    && candidate.tabs.length >= 1
    && candidate.tabs.length <= 16
    && typeof candidate.activeTabId === "string"
    && Array.isArray(candidate.savedViews)
    && Array.isArray(candidate.history)
    && Array.isArray(candidate.planViewStates)
    && typeof candidate.historyIndex === "number"
    && candidate.historyIndex >= 0
    && candidate.historyIndex < Math.max(1, candidate.history.length)
    && candidate.tabs.some((tab) => tab?.tabId === candidate.activeTabId)
  );
}
