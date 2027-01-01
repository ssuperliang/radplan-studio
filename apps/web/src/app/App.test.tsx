import { fireEvent, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from "vitest";
import { App } from "./App";
import { LocalizationProvider } from "./localization";
import { ConnectionProvider } from "../connection/ConnectionContext";
import { PROFILE_STORAGE_KEY } from "../connection/connection-profile";

function renderAt(path: string) {
  return render(
    <LocalizationProvider>
      <ConnectionProvider>
        <MemoryRouter initialEntries={[path]}>
          <App />
        </MemoryRouter>
      </ConnectionProvider>
    </LocalizationProvider>,
  );
}

beforeAll(() => {
  Object.defineProperty(HTMLDialogElement.prototype, "showModal", {
    configurable: true,
    value(this: HTMLDialogElement) {
      this.setAttribute("open", "");
    },
  });
  Object.defineProperty(HTMLDialogElement.prototype, "close", {
    configurable: true,
    value(this: HTMLDialogElement) {
      this.removeAttribute("open");
    },
  });
});

const version = { product: "RadPlan Studio", serverVersion: "0.1.0", apiVersion: "v1", minimumClientVersion: "0.1.0", minimumServerVersion: "0.1.0" };
const overview = { siteId: "sample-site", siteName: "Sample site", region: "TEST", asOf: "2026-12-31", capabilities: [] };
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

beforeEach(() => {
  vi.stubGlobal("fetch", vi.fn<typeof globalThis.fetch>(async (input) => {
    const url = String(input);
    if (url.endsWith("/health/live") || url.endsWith("/health/ready")) return json({ status: "healthy" });
    if (url.endsWith("/api/v1/version")) return json(version);
    if (url.endsWith("/api/v1/capabilities")) return json(overview);
    return new Response("", { status: 404 });
  }));
  window.localStorage.setItem(
    PROFILE_STORAGE_KEY,
    JSON.stringify({
      schemaVersion: 1,
      id: "test-profile",
      name: "Test server",
      mode: "managed",
      serverUrl: "https://radplan.example",
    }),
  );
  window.sessionStorage.clear();
});

afterEach(() => vi.unstubAllGlobals());

describe("shared application shell", () => {
  it("keeps safety-critical patient context visible while contextual help is open", async () => {
    const user = userEvent.setup();
    renderAt("/plan");
    expect(await screen.findByRole("heading", { name: "Plan" })).toBeInTheDocument();
    expect(screen.getByTestId("patient-context")).toHaveTextContent("DEMO-001");
    expect(screen.getByTestId("patient-context")).toHaveTextContent("60.00 Gy / 30 fx");

    await user.click(screen.getByRole("button", { name: /Contextual help/ }));
    expect(screen.getByRole("dialog")).toBeInTheDocument();
    expect(screen.getByTestId("patient-context")).toBeVisible();
    expect(screen.getByText(/Shell version 0.1.0/)).toBeInTheDocument();
  });

  it("uses the same task routes for pointer and Alt+number keyboard navigation", async () => {
    renderAt("/contour");
    expect(await screen.findByRole("heading", { name: "Contour" })).toBeInTheDocument();
    fireEvent.keyDown(window, { key: "5", altKey: true });
    expect(await screen.findByRole("heading", { name: "Review" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: /Review/ })).toHaveAttribute("aria-keyshortcuts", "Alt+5");
  });

  it("does not hijack Alt+number while the user types", async () => {
    renderAt("/settings");
    const select = await screen.findByRole("combobox", { name: "Language" });
    select.focus();
    fireEvent.keyDown(select, { key: "3", altKey: true });
    expect(screen.getByRole("heading", { name: "Workspace settings" })).toBeInTheDocument();
  });

  it("exposes read-only state as text and symbol, not color alone", async () => {
    renderAt("/review");
    expect(await screen.findByText("⊙ Read-only")).toBeInTheDocument();
    expect(screen.getByTestId("patient-context")).toHaveTextContent("Read-only");
  });

  it("blocks the workspace when the installed client is below the server minimum", async () => {
    vi.stubGlobal("fetch", vi.fn<typeof globalThis.fetch>(async (input) => {
      const url = String(input);
      if (url.endsWith("/health/live") || url.endsWith("/health/ready")) return json({ status: "healthy" });
      if (url.endsWith("/api/v1/version")) return json({ ...version, minimumClientVersion: "9.0.0" });
      return json(overview);
    }));
    renderAt("/plan");
    expect(await screen.findByText("Connection needs attention")).toBeInTheDocument();
    expect(screen.getByText(/Clinical data is preserved/)).toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: "Plan" })).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Retry compatibility check" })).toBeInTheDocument();
  });

  it("routes the patient explorer and object deep links to fail-closed clinical views", async () => {
    const first = renderAt("/patients?patient=11111111-1111-4111-8111-111111111111");
    expect(await screen.findByTestId("explorer-sign-in-required")).toBeInTheDocument();
    first.unmount();

    const second = renderAt(
      "/patients/11111111-1111-4111-8111-111111111111/objects/aaaa1111-1111-4111-8111-111111111111/revisions/dddd1111-1111-4111-8111-111111111111",
    );
    expect(await screen.findByTestId("object-sign-in-required")).toBeInTheDocument();
    second.unmount();

    renderAt("/patients/11111111-1111-4111-8111-111111111111/workspace");
    expect(await screen.findByTestId("multiview-sign-in-required")).toBeInTheDocument();
  });

  it("does not open the workspace when the compatibility request fails", async () => {
    vi.stubGlobal("fetch", vi.fn<typeof globalThis.fetch>().mockRejectedValue(new TypeError("offline")));
    renderAt("/plan");
    expect(await screen.findByText(/Certificate validation is never bypassed/)).toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: "Plan" })).not.toBeInTheDocument();
  });
});
