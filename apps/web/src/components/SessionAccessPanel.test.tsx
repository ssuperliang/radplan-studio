import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import type { SchemaStatus, SessionInfo } from "@radplan/contracts-client";
import { LocalizationProvider } from "../app/localization";
import { SessionAccessPanel } from "./SessionAccessPanel";

const adminSession: SessionInfo = {
  userId: "4b1b6b8e-3c7a-4a9b-9f3e-1e2d3c4b5a69",
  issuer: "https://identity.example",
  subject: "admin-user",
  displayName: "Site Admin",
  roles: ["admin"],
  expiresAt: "2026-12-31T12:00:00Z",
  permissions: ["audit.read", "system.schema.read", "system.settings.manage", "user.manage"],
};

const plannerSession: SessionInfo = {
  ...adminSession,
  subject: "planner-user",
  displayName: "Alice Planner",
  roles: ["planner"],
  permissions: ["patient.read", "plan.edit", "plan.read", "structure.edit", "structure.read"],
};

const schemaStatus: SchemaStatus = {
  provider: "postgresql",
  configured: true,
  reachable: true,
  compatible: true,
  currentVersion: "1.3.0",
  latestVersion: "1.3.0",
  currentMigration: "20261231023144_AddUserScopes",
  latestMigration: "20261231023144_AddUserScopes",
  appliedMigrations: ["20261231020830_InitialPlatformSchema"],
  pendingMigrations: [],
  unknownMigrations: [],
  detail: null,
};

const json = (body: unknown, status = 200, contentType = "application/json") =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": contentType } });

function renderPanel(fetch: typeof globalThis.fetch, accessToken?: string) {
  return render(
    <LocalizationProvider>
      <SessionAccessPanel serverUrl="https://radplan.example" fetch={fetch} accessToken={accessToken} />
    </LocalizationProvider>,
  );
}

describe("SessionAccessPanel", () => {
  it("stays fail-closed and issues no request without a bearer token", () => {
    const fetch = vi.fn<typeof globalThis.fetch>();
    renderPanel(fetch);

    expect(screen.getByTestId("session-sign-in-required")).toHaveTextContent("Sign in");
    expect(fetch).not.toHaveBeenCalled();
  });

  it("gates the schema action on the server-issued permission and calls the protected API", async () => {
    const user = userEvent.setup();
    const fetch = vi.fn<typeof globalThis.fetch>(async (input) => {
      const url = input instanceof Request ? input.url : String(input);
      if (url.endsWith("/api/v1/session")) return json(adminSession);
      if (url.endsWith("/api/v1/system/schema")) return json(schemaStatus);
      return new Response("", { status: 404 });
    });
    renderPanel(fetch, "token-123");

    expect(await screen.findByText(/Site Admin/)).toBeInTheDocument();
    expect(screen.getByText(/system.schema.read/)).toBeInTheDocument();
    const button = screen.getByRole("button", { name: "Check database schema" });
    await user.click(button);

    expect(await screen.findByTestId("schema-status")).toHaveTextContent("1.3.0");
    expect(screen.getByTestId("schema-status")).toHaveTextContent("Compatible");

    const sessionRequest = fetch.mock.calls[0]?.[0] as Request;
    expect(sessionRequest.headers.get("Authorization")).toBe("Bearer token-123");
    const schemaRequest = fetch.mock.calls[1]?.[0] as Request;
    expect(schemaRequest.url).toBe("https://radplan.example/api/v1/system/schema");
    expect(schemaRequest.headers.get("Authorization")).toBe("Bearer token-123");
  });

  it("hides the schema action when the session lacks the permission", async () => {
    const fetch = vi.fn<typeof globalThis.fetch>(async () => json(plannerSession));
    renderPanel(fetch, "token-123");

    expect(await screen.findByText(/Alice Planner/)).toBeInTheDocument();
    expect(screen.getByTestId("schema-permission-denied")).toHaveTextContent("system.schema.read");
    expect(screen.queryByRole("button", { name: "Check database schema" })).not.toBeInTheDocument();
    expect(fetch).toHaveBeenCalledTimes(1);
  });

  it("fails closed with a trace and retries after a problem response", async () => {
    const user = userEvent.setup();
    const fetch = vi
      .fn<typeof globalThis.fetch>()
      .mockResolvedValueOnce(
        json({ title: "Unauthorized", status: 401, code: "unauthorized", traceId: "trace-session-401" }, 401, "application/problem+json"),
      )
      .mockResolvedValueOnce(json(adminSession));
    renderPanel(fetch, "expired-token");

    expect(await screen.findByRole("alert")).toHaveTextContent("Session could not be loaded");
    expect(screen.getByText("Trace: trace-session-401")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Check database schema" })).not.toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Retry" }));
    expect(await screen.findByText(/Site Admin/)).toBeInTheDocument();
    expect(fetch).toHaveBeenCalledTimes(2);
  });
});
