import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { LocalizationProvider } from "../app/localization";
import { createMultiViewFixture, type ExplorerObject } from "../test/multiViewFixtures";
import { createInitialWorkspaceState } from "../workspace/navigation-state";
import type { WorkspaceSnapshotSync } from "../workspace/useWorkspaceSnapshotSync";
import { WorkspaceNavigationPanel } from "./WorkspaceNavigationPanel";

const { view, patient } = createMultiViewFixture();

function renderPanel(options?: { status?: WorkspaceSnapshotSync["status"]; diagnostic?: WorkspaceSnapshotSync["diagnostic"] }) {
  const sync: WorkspaceSnapshotSync = {
    status: options?.status ?? "saved",
    version: 2,
    workspaceId: "9b9b9b9b-1111-4111-8111-111111111111",
    diagnostic: options?.diagnostic ?? null,
    switchPlan: vi.fn(),
    saveNamedView: vi.fn(),
    restoreNamedView: vi.fn(),
    back: vi.fn(),
    forward: vi.fn(),
    updateTabs: vi.fn(),
    saveNow: vi.fn(async () => undefined),
    reload: vi.fn(async () => undefined),
    recover: vi.fn(async () => true),
    recovering: false,
    recoveryReport: null,
  };
  const state = {
    ...createInitialWorkspaceState(patient.patientId),
    history: [
      {
        entryId: "entry-1",
        patientId: patient.patientId,
        objectId: "plan-1",
        revisionId: null,
        routeKind: "plan",
        label: "Plan A",
        state: createInitialWorkspaceState(patient.patientId).tabs[0]!.state,
        visitedAt: "2027-01-01T00:00:00Z",
      },
    ],
    historyIndex: 0,
    savedViews: [
      {
        viewId: "saved-1",
        label: "CT lung window",
        patientId: patient.patientId,
        planObjectId: null,
        state: createInitialWorkspaceState(patient.patientId).tabs[0]!.state,
        updatedAt: "2027-01-01T00:00:00Z",
      },
    ],
  };
  render(
    <LocalizationProvider>
      <WorkspaceNavigationPanel view={view} state={state} sync={sync} />
    </LocalizationProvider>,
  );
  return { sync };
}

describe("WorkspaceNavigationPanel", () => {
  it("switches plans, saves named views and exposes back/forward and snapshot version", async () => {
    const user = userEvent.setup();
    const { sync } = renderPanel();

    const plans = view.objects.filter((object: ExplorerObject) => object.kind === "Plan");
    expect(plans.length).toBeGreaterThan(0);
    await user.selectOptions(screen.getByLabelText("Active view plan"), plans[0]!.objectId);
    expect(sync.switchPlan).toHaveBeenCalledWith(plans[0]!.objectId, expect.objectContaining({
      label: plans[0]!.logicalName,
    }));

    await user.type(screen.getByLabelText("Saved view name"), "Dose review");
    await user.click(screen.getByRole("button", { name: "Save current view" }));
    expect(sync.saveNamedView).toHaveBeenCalledWith("Dose review");

    await user.click(screen.getByRole("button", { name: "Restore" }));
    expect(sync.restoreNamedView).toHaveBeenCalledWith("saved-1");

    expect(screen.getByRole("button", { name: "Back" })).toBeDisabled();
    expect(screen.getByRole("button", { name: "Forward" })).toBeDisabled();
    expect(screen.getByTestId("workspace-sync-status")).toHaveAttribute("data-status", "saved");
    expect(screen.getByTestId("workspace-version")).toHaveTextContent("2");

    await user.click(screen.getByRole("button", { name: "Save workspace" }));
    expect(sync.saveNow).toHaveBeenCalledTimes(1);
  });

  it("surfaces actionable conflict diagnostics without pretending the save succeeded", () => {
    renderPanel({
      status: "conflict",
      diagnostic: {
        titleKey: "workspace.conflictTitle",
        consequenceKey: "workspace.errorConsequence",
        actionKey: "workspace.conflictAction",
        detail: "Workspace snapshot version conflict: expected 1, current is 2.",
        traceId: "trace-conflict-1",
      },
    });
    expect(screen.getByTestId("workspace-sync-status")).toHaveAttribute("data-status", "conflict");
    expect(screen.getByText("Workspace snapshot version conflict")).toBeInTheDocument();
    expect(screen.getByText(/expected 1, current is 2/)).toBeInTheDocument();
    expect(screen.getByText(/No clinical object, revision or approval was changed/)).toBeInTheDocument();
    expect(screen.getByText(/trace-conflict-1/)).toBeInTheDocument();
  });
});
