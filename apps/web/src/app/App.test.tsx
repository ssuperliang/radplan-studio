import { fireEvent, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { beforeAll, beforeEach, describe, expect, it } from "vitest";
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

beforeEach(() => {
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

describe("shared application shell", () => {
  it("keeps safety-critical patient context visible while contextual help is open", async () => {
    const user = userEvent.setup();
    renderAt("/plan");
    expect(screen.getByRole("heading", { name: "Plan" })).toBeInTheDocument();
    expect(screen.getByTestId("patient-context")).toHaveTextContent("DEMO-001");
    expect(screen.getByTestId("patient-context")).toHaveTextContent("60.00 Gy / 30 fx");

    await user.click(screen.getByRole("button", { name: /Contextual help/ }));
    expect(screen.getByRole("dialog")).toBeInTheDocument();
    expect(screen.getByTestId("patient-context")).toBeVisible();
    expect(screen.getByText(/Shell version 0.1.0/)).toBeInTheDocument();
  });

  it("uses the same task routes for pointer and Alt+number keyboard navigation", async () => {
    renderAt("/contour");
    expect(screen.getByRole("heading", { name: "Contour" })).toBeInTheDocument();
    fireEvent.keyDown(window, { key: "5", altKey: true });
    expect(await screen.findByRole("heading", { name: "Review" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: /Review/ })).toHaveAttribute("aria-keyshortcuts", "Alt+5");
  });

  it("does not hijack Alt+number while the user types", () => {
    renderAt("/settings");
    const select = screen.getByRole("combobox", { name: "Language" });
    select.focus();
    fireEvent.keyDown(select, { key: "3", altKey: true });
    expect(screen.getByRole("heading", { name: "Workspace settings" })).toBeInTheDocument();
  });

  it("exposes read-only state as text and symbol, not color alone", () => {
    renderAt("/review");
    expect(screen.getByText("⊙ Read-only")).toBeInTheDocument();
    expect(screen.getByTestId("patient-context")).toHaveTextContent("Read-only");
  });
});
