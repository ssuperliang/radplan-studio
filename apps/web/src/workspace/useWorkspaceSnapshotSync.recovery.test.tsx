import { act, render, screen, waitFor } from "@testing-library/react";

import { describe, expect, it, vi } from "vitest";
import type { RadPlanClient } from "@radplan/contracts-client";
import { LocalizationProvider } from "../app/localization";
import { WorkspaceNavigationPanel } from "../components/WorkspaceNavigationPanel";
import { createMultiViewFixture } from "../test/multiViewFixtures";
import { createInitialWorkspaceState } from "./navigation-state";
import { WorkspaceNavigationProvider, useWorkspaceNavigation } from "./WorkspaceNavigationContext";
import { useWorkspaceSnapshotSync } from "./useWorkspaceSnapshotSync";

const { view, patient } = createMultiViewFixture();

function buildSavedState() {
  const base = createInitialWorkspaceState(patient.patientId);
  const viewState = {
    ...base.tabs[0]!.state,
    layout: "side_by_side",
    primarySeriesObjectId: "11111111-1111-4111-8111-111111111111",
    secondarySeriesObjectId: "22222222-2222-4222-8222-222222222222",
    linked: true,
    overlayObjectIds: ["33333333-3333-4333-8333-333333333333", "44444444-4444-4444-8444-444444444444"],
    crosshairMm: { xMm: 12, yMm: 24, zMm: -5 },
    viewport: { zoom: 1.4, windowCenter: 40, windowWidth: 350, sliceIndex: 21 },
  };
  return {
    ...base,
    activeTabId: "tab-1",
    tabs: [{ tabId: "tab-1", title: "Saved layout", state: viewState }],
  };
}

function Harness({ client }: { client: RadPlanClient }) {
  const { state } = useWorkspaceNavigation();
  const sync = useWorkspaceSnapshotSync(client, patient.patientId, true);
  return (
    <>
      <output data-testid="active-overlay-ids">{state.tabs[0]?.state.overlayObjectIds.join(",")}</output>
      <output data-testid="crosshair-x">{state.tabs[0]?.state.crosshairMm.xMm}</output>
      <WorkspaceNavigationPanel view={view} state={state} sync={sync} />
    </>
  );
}

function renderWithProvider(client: RadPlanClient) {
  return render(
    <LocalizationProvider>
      <WorkspaceNavigationProvider>
        <Harness client={client} />
      </WorkspaceNavigationProvider>
    </LocalizationProvider>,
  );
}

describe("useWorkspaceSnapshotSync startup recovery (T2.5.3)", () => {
  it("restores multi-series overlays and crosshair from server recovery report after local crash state", async () => {
    const saved = buildSavedState();
    const serverSnapshot = {
      workspaceId: "aaaaaaaa-1111-4111-8111-111111111111",
      patientId: patient.patientId,
      snapshotVersion: 3,
      eTag: "v3",
      state: saved,
    };
    const report = {
      workspaceId: serverSnapshot.workspaceId,
      patientId: patient.patientId,
      snapshotVersion: 3,
      eTag: "v3",
      stateSchemaVersion: "1.0.0",
      contextKind: "patient",
      courseId: null,
      status: "restored",
      canRestoreUi: true,
      restoredState: saved,
      references: [],
      commands: [],
      jobs: [],
      staleSweepNewlyStale: 0,
      staleSweepRestoredCurrent: 0,
      hasDraftWork: true,
      droppedOverlayCount: 1,
      droppedDoseCount: 0,
      summaryMessage: "2 overlays restored; stale dose removed; drafts remain draft.",
    };

    const client = {
      GET: vi.fn(async () => ({ data: [serverSnapshot], response: new Response() })),
      POST: vi.fn(async () => ({ data: report, response: new Response() })),
      PUT: vi.fn(),
    } as unknown as RadPlanClient;

    renderWithProvider(client);
    await waitFor(() => expect(screen.getByTestId("active-overlay-ids")).toHaveTextContent("33333333"));

    await act(async () => {
      // Simulate crash-torn local view before recovery runs.
      screen.getByTestId("recover-workspace-button").click();
    });

    await waitFor(() => expect(screen.getByTestId("recovery-summary")).toBeInTheDocument());
    expect(client.POST).toHaveBeenCalledWith(
      "/api/v1/workspaces/{workspaceId}/recovery",
      expect.objectContaining({ params: { path: { workspaceId: serverSnapshot.workspaceId } } }),
    );
    expect(screen.getByTestId("active-overlay-ids").textContent?.split(",")).toEqual([
      "33333333-3333-4333-8333-333333333333",
      "44444444-4444-4444-8444-444444444444",
    ]);
    expect(screen.getByTestId("crosshair-x")).toHaveTextContent("12");
    expect(screen.getByTestId("recovery-summary")).toHaveAttribute("data-has-draft", "true");
    expect(screen.getByText(/still draft and has not been approved/i)).toBeInTheDocument();
  });

  it("refuses to hydrate local views when server recovery marks state unrestorable", async () => {
    const saved = buildSavedState();
    const serverSnapshot = {
      workspaceId: "aaaaaaaa-1111-4111-8111-111111111111",
      patientId: patient.patientId,
      snapshotVersion: 2,
      eTag: "v2",
      state: saved,
    };
    const client = {
      GET: vi.fn(async () => ({ data: [serverSnapshot], response: new Response() })),
      POST: vi.fn(async () => ({
        data: {
          ...serverSnapshot,
          stateSchemaVersion: "99.0.0",
          status: "unsupported_schema",
          canRestoreUi: false,
          restoredState: null,
          references: [],
          commands: [],
          jobs: [],
          summaryMessage: "Unsupported snapshot schema 99.0.0; refused.",
        },
        response: new Response(),
      })),
      PUT: vi.fn(),
    } as unknown as RadPlanClient;

    renderWithProvider(client);
    await waitFor(() => expect(screen.getByTestId("active-overlay-ids")).toHaveTextContent("33333333"));

    await act(async () => {
      screen.getByTestId("recover-workspace-button").click();
    });

    await waitFor(() => expect(screen.getByTestId("workspace-sync-status")).toHaveAttribute("data-status", "conflict"));
    expect(screen.queryByTestId("recovery-summary")).not.toBeInTheDocument();
    expect(screen.getByTestId("active-overlay-ids")).toHaveTextContent("33333333");
    expect(screen.getByText(/Unsupported snapshot schema 99\.0\.0/i)).toBeInTheDocument();
  });
});
