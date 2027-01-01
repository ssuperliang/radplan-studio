import { describe, expect, it } from "vitest";
import { createMultiViewFixture, multiviewIds } from "../test/multiViewFixtures";
import {
  applyTabs,
  canGoBack,
  canGoForward,
  createInitialWorkspaceState,
  goBack,
  goForward,
  isUsableWorkspaceState,
  MAX_HISTORY_ENTRIES,
  recordNavigation,
  restoreView,
  saveView,
  switchPlan,
  toMultiViewTab,
  tabsFromState,
  toWorkspaceViewState,
  type WorkspaceSnapshotState,
  type WorkspaceViewState,
} from "./navigation-state";
import type { MultiViewTab } from "./multi-view";

const { patient } = createMultiViewFixture();
const planA = "a0000001-1111-4111-8111-111111111111";
const planB = "a0000002-1111-4111-8111-111111111111";
const revisionA = "b0000001-1111-4111-8111-111111111111";
const revisionB = "b0000002-1111-4111-8111-111111111111";

function tab(id: string, patch: Partial<MultiViewTab> = {}): MultiViewTab {
  return {
    id,
    title: `View ${id}`,
    layout: "single",
    primarySeriesObjectId: multiviewIds.ct1,
    secondarySeriesObjectId: null,
    linked: false,
    crosshair: { xMm: 0, yMm: 0, zMm: 0 },
    overlayObjectIds: [],
    doseObjectIds: [],
    ...patch,
  };
}

function stateWithTab(patientId: string, viewTab: MultiViewTab): WorkspaceSnapshotState {
  return {
    ...createInitialWorkspaceState(patientId),
    activeTabId: viewTab.id,
    tabs: [{ tabId: viewTab.id, title: viewTab.title, state: toWorkspaceViewState(viewTab, planA, revisionA) }],
  };
}

describe("navigation state and saved views", () => {
  it("restores the previous view state when switching plans and back again", () => {
    let state = stateWithTab(patient.patientId, tab("tab-1"));

    // Customize Plan A: MPR layout, crosshair in mm, RTSS overlay, zoom/window position.
    const planATab = tab("tab-1", {
      layout: "mpr",
      crosshair: { xMm: 12.5, yMm: -4, zMm: 7 },
      overlayObjectIds: [multiviewIds.rtss1],
    });
    state = applyTabs(state, [planATab], "tab-1");
    state = switchPlan(state, planA, { revisionId: revisionA, label: "Plan A" });

    state = switchPlan(state, planB, { revisionId: revisionB, label: "Plan B" });
    expect(state.activePlanObjectId).toBe(planB);
    expect(state.tabs[0]!.state.layout).toBe("single");
    expect(state.tabs[0]!.state.overlayObjectIds).toEqual([]);

    const planBTab = tab("tab-1", {
      layout: "side_by_side",
      primarySeriesObjectId: multiviewIds.ct1,
      secondarySeriesObjectId: multiviewIds.ct3,
      crosshair: { xMm: 33, yMm: 2, zMm: -8 },
    });
    state = applyTabs(state, [planBTab, tab("tab-2", { layout: "dose_compare" })], "tab-2");
    state = switchPlan(state, planB, { revisionId: revisionB });

    // Switching back to Plan A restores its exact previous tab set, layout, crosshair and overlays.
    state = switchPlan(state, planA, { revisionId: revisionA });
    expect(state.activePlanObjectId).toBe(planA);
    expect(state.activeTabId).toBe("tab-1");
    expect(state.tabs).toHaveLength(1);
    const restored = toMultiViewTab(state.tabs[0]!);
    expect(restored.layout).toBe("mpr");
    expect(restored.crosshair).toEqual({ xMm: 12.5, yMm: -4, zMm: 7 });
    expect(restored.overlayObjectIds).toEqual([multiviewIds.rtss1]);
    expect(state.tabs[0]!.state.activePlanRevisionId).toBe(revisionA);

    // Plan B's tabs, layout and crosshair are still stored for the next switch.
    state = switchPlan(state, planB, { revisionId: revisionB });
    expect(state.tabs).toHaveLength(2);
    expect(state.activeTabId).toBe("tab-2");
    expect(state.tabs[1]!.state.layout).toBe("dose_compare");
    expect(toMultiViewTab(state.tabs[0]!).crosshair).toEqual({ xMm: 33, yMm: 2, zMm: -8 });
  });

  it("saves named views and navigates back and forward through view state", () => {
    let state = stateWithTab(patient.patientId, tab("tab-1"));
    expect(canGoBack(state)).toBe(false);
    expect(canGoForward(state)).toBe(false);

    state = saveView(state, "Initial CT", "saved-1");
    expect(state.savedViews).toHaveLength(1);
    expect(state.savedViews[0]!.label).toBe("Initial CT");

    state = applyTabs(state, [tab("tab-1", { layout: "mpr", crosshair: { xMm: 5, yMm: 6, zMm: 7 } })], "tab-1");
    state = saveView(state, "MPR view", "saved-2");
    expect(state.savedViews).toHaveLength(2);

    state = restoreView(state, "saved-1");
    expect(state.tabs[0]!.state.layout).toBe("single");
    expect(toMultiViewTab(state.tabs[0]!).crosshair).toEqual({ xMm: 0, yMm: 0, zMm: 0 });
    expect(canGoBack(state)).toBe(false);
    expect(canGoForward(state)).toBe(false);

    state = restoreView(state, "saved-2");
    expect(canGoBack(state)).toBe(true);
    expect(state.tabs[0]!.state.layout).toBe("mpr");
    state = goBack(state);
    expect(state.tabs[0]!.state.layout).toBe("single");
    expect(canGoForward(state)).toBe(true);

    state = goForward(state);
    expect(state.tabs[0]!.state.layout).toBe("mpr");
    expect(toMultiViewTab(state.tabs[0]!).crosshair).toEqual({ xMm: 5, yMm: 6, zMm: 7 });
    expect(canGoForward(state)).toBe(false);
    expect(state.patientId).toBe(patient.patientId);
  });

  it("keeps history bounded and rejects unusable snapshots on hydration", () => {
    let state = stateWithTab(patient.patientId, tab("tab-1"));
    for (let index = 0; index < MAX_HISTORY_ENTRIES + 10; index += 1) {
      state = recordNavigation(state, {
        patientId: patient.patientId,
        objectId: `00000000-0000-4000-8000-${String(index).padStart(12, "0")}`,
        revisionId: null,
        routeKind: "object",
        label: `Object ${index}`,
        state: state.tabs[0]!.state as WorkspaceViewState,
      });
    }
    expect(state.history).toHaveLength(MAX_HISTORY_ENTRIES);
    expect(state.historyIndex).toBe(MAX_HISTORY_ENTRIES - 1);

    expect(isUsableWorkspaceState(state)).toBe(true);
    expect(isUsableWorkspaceState(null)).toBe(false);
    expect(isUsableWorkspaceState({ ...state, stateVersion: 99 })).toBe(false);
    expect(isUsableWorkspaceState({ ...state, activeTabId: "missing" })).toBe(false);
    expect(isUsableWorkspaceState({ ...state, historyIndex: state.history.length + 1 })).toBe(false);
    expect(tabsFromState(state)).toHaveLength(1);
  });
});
