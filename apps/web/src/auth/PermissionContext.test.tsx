import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { LocalizationProvider } from "../app/localization";
import { PermissionProvider, RequirePermission, useHasPermission } from "./PermissionContext";

function Probe({ permission }: { permission: string }) {
  const allowed = useHasPermission(permission);
  return <span data-testid="probe">{allowed ? "granted" : "denied"}</span>;
}

function renderWithProvider(permissions: string[] | null, permission: string) {
  return render(
    <LocalizationProvider>
      <PermissionProvider session={permissions === null ? null : { permissions }}>
        <RequirePermission permission={permission} fallback={<span data-testid="fallback">blocked</span>}>
          <span data-testid="allowed">action</span>
        </RequirePermission>
        <Probe permission={permission} />
      </PermissionProvider>
    </LocalizationProvider>,
  );
}

describe("PermissionProvider and RequirePermission", () => {
  it("denies all permissions when no provider or no session is present", () => {
    const { unmount } = render(
      <LocalizationProvider>
        <Probe permission="plan.edit" />
      </LocalizationProvider>,
    );
    expect(screen.getByTestId("probe")).toHaveTextContent("denied");
    unmount();

    renderWithProvider(null, "plan.edit");
    expect(screen.getByTestId("probe")).toHaveTextContent("denied");
    expect(screen.getByTestId("fallback")).toHaveTextContent("blocked");
    expect(screen.queryByTestId("allowed")).not.toBeInTheDocument();
  });

  it("renders gated content only for permissions issued by the session", () => {
    renderWithProvider(["plan.edit", "patient.read"], "plan.edit");
    expect(screen.getByTestId("probe")).toHaveTextContent("granted");
    expect(screen.getByTestId("allowed")).toHaveTextContent("action");
    expect(screen.queryByTestId("fallback")).not.toBeInTheDocument();
  });

  it("shows a fail-closed denial notice naming the missing permission by default", () => {
    render(
      <LocalizationProvider>
        <PermissionProvider session={{ permissions: ["patient.read"] }}>
          <RequirePermission permission="system.schema.read">
            <span>secret</span>
          </RequirePermission>
        </PermissionProvider>
      </LocalizationProvider>,
    );

    expect(screen.queryByText("secret")).not.toBeInTheDocument();
    const denied = screen.getByTestId("permission-denied");
    expect(denied).toHaveTextContent("Permission required");
    expect(denied).toHaveTextContent("system.schema.read");
    expect(denied).toHaveTextContent("No clinical change was made");
  });
});
