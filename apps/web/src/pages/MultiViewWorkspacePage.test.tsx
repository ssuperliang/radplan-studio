import { render, screen } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { describe, expect, it, vi } from "vitest";
import type { SessionInfo } from "@radplan/contracts-client";
import { LocalizationProvider } from "../app/localization";
import { createMultiViewFixture } from "../test/multiViewFixtures";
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
});
