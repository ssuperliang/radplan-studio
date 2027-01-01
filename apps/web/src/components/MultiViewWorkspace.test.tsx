import { fireEvent, render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it } from "vitest";
import { LocalizationProvider } from "../app/localization";
import { createMultiViewFixture, multiviewIds } from "../test/multiViewFixtures";
import { MultiViewWorkspace } from "./MultiViewWorkspace";

function renderWorkspace(options?: { includeRegistration?: boolean }) {
  const { view } = createMultiViewFixture(options);
  return render(
    <LocalizationProvider>
      <MultiViewWorkspace view={view} />
    </LocalizationProvider>,
  );
}

describe("MultiViewWorkspace", () => {
  it("keeps independent state per tab", async () => {
    const user = userEvent.setup();
    renderWorkspace();

    expect(screen.getByRole("tab", { name: "View 1" })).toHaveAttribute("aria-selected", "true");
    expect(screen.getByTestId("multiview-panel")).toHaveAttribute("data-tab-id", "tab-1");
    expect(screen.getByLabelText("Primary image series")).toHaveValue(multiviewIds.ct1);

    await user.click(screen.getByRole("button", { name: "Add view" }));
    expect(screen.getByRole("tab", { name: "View 2" })).toHaveAttribute("aria-selected", "true");
    expect(screen.getByTestId("multiview-panel")).toHaveAttribute("data-tab-id", "tab-2");

    await user.click(screen.getByRole("button", { name: "Linked MPR" }));
    await user.selectOptions(screen.getByLabelText("Primary image series"), multiviewIds.mr2);
    expect(screen.getByTestId("multiview-panel")).toHaveAttribute("data-layout", "mpr");
    expect(screen.getByTestId("mpr-axial")).toHaveAttribute("data-frame", "FOR-B");

    await user.click(screen.getByRole("tab", { name: "View 1" }));
    expect(screen.getByTestId("multiview-panel")).toHaveAttribute("data-tab-id", "tab-1");
    expect(screen.getByTestId("multiview-panel")).toHaveAttribute("data-layout", "single");
    expect(screen.getByLabelText("Primary image series")).toHaveValue(multiviewIds.ct1);
    expect(screen.queryByTestId("mpr-axial")).not.toBeInTheDocument();

    await user.click(screen.getByRole("tab", { name: "View 2" }));
    expect(screen.getByLabelText("Primary image series")).toHaveValue(multiviewIds.mr2);
    expect(screen.getByTestId("mpr-axial")).toHaveAttribute("data-frame", "FOR-B");

    await user.click(screen.getByRole("button", { name: "Close view View 2" }));
    expect(screen.queryByRole("tab", { name: "View 2" })).not.toBeInTheDocument();
    expect(screen.getByRole("tab", { name: "View 1" })).toHaveAttribute("aria-selected", "true");
  });

  it("links MPR planes through one shared patient coordinate in millimetres", async () => {
    const user = userEvent.setup();
    renderWorkspace();

    await user.click(screen.getByRole("button", { name: "Linked MPR" }));
    const axial = screen.getByTestId("mpr-axial");
    const sagittal = screen.getByTestId("mpr-sagittal");
    const coronal = screen.getByTestId("mpr-coronal");
    for (const viewport of [axial, sagittal, coronal]) {
      expect(viewport).toHaveAttribute("data-frame", "FOR-A");
      expect(viewport).toHaveAttribute("data-revision-id", "90000001-1111-4111-8111-111111111111");
      expect(viewport).toHaveTextContent("X 0 mm · Y 0 mm · Z 0 mm");
    }
    expect(screen.getByText(/share one patient coordinate in millimetres/)).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText("Crosshair X (mm)"), { target: { value: "12.5" } });
    fireEvent.change(screen.getByLabelText("Crosshair Y (mm)"), { target: { value: "-4" } });
    fireEvent.change(screen.getByLabelText("Crosshair Z (mm)"), { target: { value: "7" } });
    for (const viewport of [axial, sagittal, coronal]) {
      expect(viewport).toHaveTextContent("X 12.5 mm · Y -4 mm · Z 7 mm");
    }
  });

  it("allows same-frame side-by-side linking and blocks different frames until an explicit validated registration exists", async () => {
    const user = userEvent.setup();
    const first = renderWorkspace({ includeRegistration: false });

    await user.click(screen.getByRole("button", { name: "Side-by-side" }));
    await user.selectOptions(screen.getByLabelText("Secondary image series"), multiviewIds.ct3);
    await user.click(screen.getByRole("checkbox", { name: "Link crosshairs across series" }));
    expect(screen.getByTestId("link-status")).toHaveTextContent("Same frame of reference");
    expect(screen.getByTestId("linked-crosshair-primary")).toBeInTheDocument();
    expect(screen.getByTestId("linked-crosshair-secondary")).toBeInTheDocument();
    expect(screen.queryByTestId("frame-gate")).not.toBeInTheDocument();

    await user.selectOptions(screen.getByLabelText("Secondary image series"), multiviewIds.mr2);
    const gate = screen.getByTestId("frame-gate");
    expect(gate).toHaveTextContent(
      "Different frames of reference require an explicit validated registration before views can be linked or overlaid.",
    );
    expect(screen.queryByTestId("link-status")).not.toBeInTheDocument();
    expect(screen.queryByTestId("linked-crosshair-primary")).not.toBeInTheDocument();
    expect(screen.getByTestId("viewport-secondary")).toHaveAttribute("data-frame", "FOR-B");
    expect(screen.getByText(/Side-by-side view is unlinked/)).toBeInTheDocument();
    first.unmount();

    renderWorkspace({ includeRegistration: true });
    await user.click(screen.getByRole("button", { name: "Side-by-side" }));
    await user.selectOptions(screen.getByLabelText("Secondary image series"), multiviewIds.mr2);
    await user.click(screen.getByRole("checkbox", { name: "Link crosshairs across series" }));
    const status = screen.getByTestId("link-status");
    expect(status).toHaveTextContent("Explicit validated registration links these different frames.");
    expect(status).toHaveTextContent(multiviewIds.regValid);
    expect(screen.getByTestId("linked-crosshair-primary")).toHaveTextContent("X 0 mm · Y 0 mm · Z 0 mm");
    expect(screen.getByTestId("linked-crosshair-secondary")).toHaveTextContent("X 0 mm · Y 0 mm · Z 0 mm");
    expect(screen.queryByTestId("frame-gate")).not.toBeInTheDocument();
  });

  it("supports multiple RTSS overlays with source and revision identity while blocking unanchored or cross-frame overlays", async () => {
    const user = userEvent.setup();
    renderWorkspace({ includeRegistration: true });

    await user.click(screen.getByRole("checkbox", { name: "Overlay RTSS A" }));
    await user.click(screen.getByRole("checkbox", { name: "Overlay RTSS B" }));
    await user.click(screen.getByRole("checkbox", { name: "Overlay RTSS orphan" }));
    await user.click(screen.getByRole("checkbox", { name: "Overlay RTSS pending" }));

    const rtssA = screen.getByTestId(`overlay-active-${multiviewIds.rtss1}`);
    expect(rtssA).toHaveTextContent("RTSS A");
    expect(rtssA).toHaveTextContent("Source: folder");
    expect(rtssA).toHaveTextContent("Revision: v3 (approved)");
    expect(rtssA).toHaveTextContent(multiviewIds.rtss1);
    expect(rtssA).toHaveTextContent("Same frame of reference");

    const rtssB = screen.getByTestId(`overlay-active-${multiviewIds.rtss2}`);
    expect(rtssB).toHaveTextContent("RTSS B");
    expect(rtssB).toHaveTextContent("Revision: v2 (draft)");
    expect(rtssB).toHaveTextContent("Explicit validated registration links these different frames.");
    expect(rtssB).toHaveTextContent(multiviewIds.regValid);

    expect(screen.getByTestId(`overlay-blocked-${multiviewIds.rtssNoRef}`)).toHaveTextContent(
      "Structure set has no validated image-series reference; it cannot be overlaid.",
    );
    expect(screen.getByTestId(`overlay-blocked-${multiviewIds.rtssUnvalidated}`)).toHaveTextContent(
      "Structure set image-series reference is not validated; it cannot be overlaid.",
    );
  });

  it("blocks cross-frame RTSS overlays without an explicit validated registration", async () => {
    const user = userEvent.setup();
    renderWorkspace({ includeRegistration: false });

    await user.click(screen.getByRole("checkbox", { name: "Overlay RTSS B" }));
    const blocked = screen.getByTestId(`overlay-blocked-${multiviewIds.rtss2}`);
    expect(blocked).toHaveTextContent(
      "Different frames of reference require an explicit validated registration before views can be linked or overlaid.",
    );
    expect(screen.queryByTestId(`overlay-active-${multiviewIds.rtss2}`)).not.toBeInTheDocument();
  });

  it("gates dose comparison by frame and explicit validated registration", async () => {
    const user = userEvent.setup();
    const first = renderWorkspace({ includeRegistration: false });

    await user.click(screen.getByRole("button", { name: "Dose comparison" }));
    await user.selectOptions(screen.getByLabelText("Dose A"), multiviewIds.dose1);
    await user.selectOptions(screen.getByLabelText("Dose B"), multiviewIds.dose2);
    expect(screen.getByTestId("frame-gate")).toHaveTextContent(
      "Different frames of reference require an explicit validated registration before views can be linked or overlaid.",
    );

    await user.selectOptions(screen.getByLabelText("Dose B"), multiviewIds.dose3);
    const sameFrame = screen.getByTestId("dose-comparison");
    expect(sameFrame).toHaveTextContent("Doses share the same frame of reference; comparison is allowed.");
    expect(sameFrame).toHaveTextContent("Plan A dose · FOR-A · v2 (approved)");
    expect(sameFrame).toHaveTextContent("Plan A boost dose · FOR-A · v1 (draft)");

    await user.selectOptions(screen.getByLabelText("Dose B"), multiviewIds.doseNoFrame);
    expect(screen.getByTestId("frame-gate")).toHaveTextContent(
      "Frame of reference is unknown for at least one dataset; alignment is never inferred.",
    );

    await user.selectOptions(screen.getByLabelText("Dose B"), multiviewIds.dose1);
    expect(screen.getByTestId("dose-same-selection")).toHaveTextContent("Select two different dose objects to compare.");
    expect(screen.queryByTestId("dose-comparison")).not.toBeInTheDocument();
    first.unmount();

    renderWorkspace({ includeRegistration: true });
    await user.click(screen.getByRole("button", { name: "Dose comparison" }));
    await user.selectOptions(screen.getByLabelText("Dose A"), multiviewIds.dose1);
    await user.selectOptions(screen.getByLabelText("Dose B"), multiviewIds.dose2);
    const registered = screen.getByTestId("dose-comparison");
    expect(registered).toHaveTextContent(
      "Doses are compared across different frames using the explicit validated registration.",
    );
    expect(registered).toHaveTextContent(multiviewIds.regValid);
    expect(registered).toHaveTextContent("Plan B dose · FOR-B · v1 (draft)");
    expect(within(registered).getByText(multiviewIds.regValid)).toBeInTheDocument();
  });
});
