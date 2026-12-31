import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { ConnectPage } from "./ConnectPage";
import { ConnectionProvider } from "../connection/ConnectionContext";
import { PROFILE_STORAGE_KEY } from "../connection/connection-profile";
import { LocalizationProvider } from "../app/localization";

const overview = { siteId: "sample-site", siteName: "Sample site", region: "TEST", asOf: "2026-12-31", capabilities: [{ key: "modality.photon", enabled: true, blockers: [] }] };
const version = { product: "RadPlan Studio", serverVersion: "0.1.0", apiVersion: "v1", minimumClientVersion: "0.1.0", minimumServerVersion: "0.1.0" };

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
}

function renderWizard() {
  return render(
    <LocalizationProvider>
      <ConnectionProvider>
        <MemoryRouter initialEntries={["/connect"]}>
          <Routes>
            <Route path="/connect" element={<ConnectPage />} />
            <Route path="/" element={<h1>Workspace opened</h1>} />
          </Routes>
        </MemoryRouter>
      </ConnectionProvider>
    </LocalizationProvider>,
  );
}

beforeEach(() => {
  window.localStorage.clear();
  window.sessionStorage.clear();
});

describe("first-run connection wizard", () => {
  it("connects to a managed server and opens the workspace", async () => {
    const user = userEvent.setup();
    const fetchImpl = vi.fn<typeof globalThis.fetch>(async (input) => {
      const url = String(input);
      if (url.endsWith("/health/live") || url.endsWith("/health/ready")) return json({ status: "healthy" });
      if (url.endsWith("/api/v1/version")) return json(version);
      if (url.endsWith("/api/v1/capabilities")) return json(overview);
      return new Response("", { status: 404 });
    });
    vi.stubGlobal("fetch", fetchImpl);
    renderWizard();

    await user.type(screen.getByLabelText(/Managed server address/), "https://radplan.example");
    await user.click(screen.getByRole("button", { name: /Test connection and open workspace/ }));

    expect(await screen.findByRole("heading", { name: "Workspace opened" })).toBeInTheDocument();
    const stored = JSON.parse(window.localStorage.getItem(PROFILE_STORAGE_KEY) ?? "{}");
    expect(stored.serverUrl).toBe("https://radplan.example");
    expect(stored).not.toHaveProperty("password");
  });

  it("shows actionable TLS guidance and does not save a failed profile", async () => {
    const user = userEvent.setup();
    const fetchImpl = vi.fn<typeof globalThis.fetch>().mockRejectedValue(new TypeError("Failed to fetch"));
    vi.stubGlobal("fetch", fetchImpl);
    renderWizard();

    await user.type(screen.getByLabelText(/Managed server address/), "https://radplan.example");
    await user.click(screen.getByRole("button", { name: /Test connection and open workspace/ }));

    expect(await screen.findByText("Connection needs attention")).toBeInTheDocument();
    expect(screen.getByText(/Certificate validation is never bypassed/)).toBeInTheDocument();
    expect(window.localStorage.getItem(PROFILE_STORAGE_KEY)).toBeNull();
  });

  it("blocks plain HTTP for a non-local server before making requests", async () => {
    const user = userEvent.setup();
    const fetchImpl = vi.fn<typeof globalThis.fetch>();
    vi.stubGlobal("fetch", fetchImpl);
    renderWizard();

    await user.type(screen.getByLabelText(/Managed server address/), "http://radplan.example");
    await user.click(screen.getByRole("button", { name: /Test connection and open workspace/ }));
    expect(await screen.findByRole("alert")).toHaveTextContent("Use HTTPS");
    expect(fetchImpl).not.toHaveBeenCalled();
  });

  it("offers explicit standalone choice but keeps it unavailable in connected-client builds", async () => {
    const user = userEvent.setup();
    renderWizard();
    await user.click(screen.getByRole("radio", { name: /Standalone workspace/ }));
    expect(screen.getByText(/Not included in this connected-client package/)).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: /Test connection and open workspace/ }));
    expect(await screen.findByText(/Standalone mode requires a managed local service/)).toBeInTheDocument();
    expect(screen.getByLabelText(/Managed server address/)).toBeDisabled();
  });

  it("allows an explicitly labelled demonstration workspace without saving a connection", async () => {
    const user = userEvent.setup();
    renderWizard();
    await user.click(screen.getByRole("button", { name: /Open demonstration workspace/ }));
    expect(await screen.findByRole("heading", { name: "Workspace opened" })).toBeInTheDocument();
    expect(window.localStorage.getItem(PROFILE_STORAGE_KEY)).toBeNull();
  });
});
