import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { describe, expect, it, vi } from "vitest";
import type { SessionInfo } from "@radplan/contracts-client";
import { LocalizationProvider } from "../app/localization";
import { createMultiViewFixture, multiviewIds } from "../test/multiViewFixtures";
import { MultiViewWorkspaceView } from "./MultiViewWorkspacePage";

const session: SessionInfo = {
  userId: "0d6a0b7c-8b2f-4d2a-9a51-7f6f6f6f6f61",
  issuer: "https://identity.example",
  subject: "planner-user",
  displayName: "Workspace User",
  roles: ["planner"],
  expiresAt: "2027-12-31T12:00:00Z",
  permissions: ["patient.read", "plan.read"],
};

const json = (body: unknown, status = 200, contentType = "application/json") =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": contentType } });

function fetchMock(handler: (url: string, request: Request) => Response | Promise<Response>) {
  return vi.fn<typeof globalThis.fetch>(async (input, init) => {
    const request = input instanceof Request ? input : new Request(input, init);
    return handler(request.url, request);
  });
}

function renderWorkspace(fetch: typeof globalThis.fetch, accessToken?: string) {
  const { view, patient } = createMultiViewFixture();
  void view;
  return {
    patient,
    ...render(
      <MemoryRouter initialEntries={[`/patients/${patient.patientId}/workspace`]}>
        <LocalizationProvider>
          <Routes>
            <Route
              path="patients/:patientId/workspace"
              element={<MultiViewWorkspaceView serverUrl="https://radplan.example" fetch={fetch} accessToken={accessToken} />}
            />
          </Routes>
        </LocalizationProvider>
      </MemoryRouter>,
    ),
  };
}

describe("MultiViewWorkspacePage", () => {
  it("stays fail-closed when no bearer token is available", () => {
    const fetch = fetchMock(() => json({}, 500));
    renderWorkspace(fetch);
    expect(screen.getByTestId("multiview-sign-in-required")).toBeInTheDocument();
    expect(fetch).not.toHaveBeenCalled();
  });

  it("loads the patient explorer projection and renders the multi-view workspace", async () => {
    const { view, patient } = createMultiViewFixture();
    const fetch = fetchMock((url) => {
      if (url.endsWith("/api/v1/session")) return json(session);
      if (url.endsWith(`/api/v1/explorer/patients/${patient.patientId}`)) return json(view);
      return json({}, 404);
    });
    renderWorkspace(fetch, "token-workspace");

    const workspace = await screen.findByTestId("multi-view-workspace");
    expect(workspace).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Multi-view workspace" })).toBeInTheDocument();
    expect(screen.getByTestId("workspace-patient")).toHaveTextContent("ZHANG^SAN");
    expect(screen.getByTestId("workspace-patient")).toHaveTextContent("HOSPITAL-A / MRN-0001");
    expect(screen.getByRole("link", { name: "Back to patient explorer" })).toHaveAttribute(
      "href",
      `/patients?patient=${patient.patientId}`,
    );
    expect((fetch.mock.calls[1]![0] as Request).headers.get("Authorization")).toBe("Bearer token-workspace");
  });

  it("shows the server diagnostic when the patient projection cannot be loaded", async () => {
    const { patient } = createMultiViewFixture();
    const fetch = fetchMock((url) => {
      if (url.endsWith("/api/v1/session")) return json(session);
      if (url.endsWith(`/api/v1/explorer/patients/${patient.patientId}`)) {
        return json(
          { title: "Not Found", status: 404, code: "not_found", detail: "Patient was not found.", traceId: "trace-ws" },
          404,
          "application/problem+json",
        );
      }
      return json({}, 404);
    });
    renderWorkspace(fetch, "token-workspace");
    expect(await screen.findByText(/Patient was not found\./)).toBeInTheDocument();
    expect(screen.getByText(/trace-ws/)).toBeInTheDocument();
  });

  it("restores previous view state on plan switches through versioned workspace snapshots", async () => {
    const user = userEvent.setup();
    const { view, patient } = createMultiViewFixture();
    let stored: { workspaceId: string; version: number; state: unknown } | null = null;
    const putRequests: Request[] = [];
    const fetch = fetchMock(async (url, request) => {
      if (url.endsWith("/api/v1/session")) return json(session);
      if (url.endsWith(`/api/v1/explorer/patients/${patient.patientId}`)) return json(view);
      if (url.includes("/api/v1/workspaces?")) {
        return json(stored ? [{
          workspaceId: stored.workspaceId,
          patientId: patient.patientId,
          snapshotVersion: stored.version,
          eTag: `v${stored.version}`,
          state: stored.state,
          createdAt: "2027-01-01T00:00:00Z",
          updatedAt: "2027-01-01T00:00:00Z",
        }] : []);
      }
      if (url.includes("/api/v1/workspaces/") && request.method === "PUT") {
        putRequests.push(request);
        const body = JSON.parse(await request.text());
        const expected = Number(request.headers.get("If-Match")?.replace(/[\"v]/g, "") ?? -1);
        if (!request.headers.get("If-Match") || !request.headers.get("Idempotency-Key")) {
          return json({ title: "Precondition required", status: 428, code: "precondition_required", detail: "If-Match required.", traceId: "t-428" }, 428, "application/problem+json");
        }
        if (expected !== (stored?.version ?? 0)) {
          return json({ title: "Precondition failed", status: 412, code: "precondition_failed", detail: "Stale snapshot version.", traceId: "t-412" }, 412, "application/problem+json");
        }
        stored = {
          workspaceId: url.split("/").pop()!,
          version: (stored?.version ?? 0) + 1,
          state: body.state,
        };
        return json({
          workspaceId: stored.workspaceId,
          patientId: patient.patientId,
          snapshotVersion: stored.version,
          eTag: `v${stored.version}`,
          state: stored.state,
          createdAt: "2027-01-01T00:00:00Z",
          updatedAt: "2027-01-01T00:00:00Z",
        });
      }
      return json({}, 404);
    });

    renderWorkspace(fetch, "token-workspace");
    expect(await screen.findByTestId("navigation-state-panel")).toBeInTheDocument();

    await user.selectOptions(screen.getByLabelText("Active view plan"), multiviewIds.planA);
    await user.click(screen.getByRole("button", { name: "Linked MPR" }));
    expect(screen.getByTestId("multiview-panel")).toHaveAttribute("data-layout", "mpr");
    fireEvent.change(screen.getByLabelText("Crosshair X (mm)"), { target: { value: "12.5" } });
    expect(screen.getByTestId("mpr-axial")).toHaveTextContent("X 12.5 mm");

    await user.selectOptions(screen.getByLabelText("Active view plan"), multiviewIds.planB);
    expect(screen.getByTestId("multiview-panel")).toHaveAttribute("data-layout", "single");

    await user.selectOptions(screen.getByLabelText("Active view plan"), multiviewIds.planA);
    expect(screen.getByTestId("multiview-panel")).toHaveAttribute("data-layout", "mpr");
    expect(screen.getByTestId("mpr-axial")).toHaveTextContent("X 12.5 mm");

    await waitFor(() => expect(screen.getByTestId("workspace-version")).toHaveTextContent(/Snapshot version: [1-9]/));
    expect(putRequests.length).toBeGreaterThan(0);
    expect(putRequests[0]!.headers.get("Idempotency-Key")).toBeTruthy();
    expect(putRequests[0]!.headers.get("If-Match")).toMatch(/^"v\d+"$/);
    expect(stored).not.toBeNull();
  });

  it("surfaces a conditional-write conflict diagnostic from the server", async () => {
    const user = userEvent.setup();
    const { view, patient } = createMultiViewFixture();
    const fetch = fetchMock((url) => {
      if (url.endsWith("/api/v1/session")) return json(session);
      if (url.endsWith(`/api/v1/explorer/patients/${patient.patientId}`)) return json(view);
      if (url.includes("/api/v1/workspaces?")) return json([]);
      if (url.includes("/api/v1/workspaces/")) {
        return json(
          { title: "Snapshot conflict", status: 409, code: "conflict", detail: "Workspace already exists at snapshot version 3.", traceId: "trace-workspace-conflict" },
          409,
          "application/problem+json",
        );
      }
      return json({}, 404);
    });

    renderWorkspace(fetch, "token-workspace");
    expect(await screen.findByTestId("navigation-state-panel")).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Linked MPR" }));
    expect(await screen.findByText("Workspace snapshot version conflict")).toBeInTheDocument();
    expect(screen.getByText(/Workspace already exists at snapshot version 3/)).toBeInTheDocument();
    expect(screen.getByText(/trace-workspace-conflict/)).toBeInTheDocument();
    expect(screen.getByTestId("workspace-sync-status")).toHaveAttribute("data-status", "conflict");
    expect(screen.getByText(/No clinical object, revision or approval was changed/)).toBeInTheDocument();
  });
});
