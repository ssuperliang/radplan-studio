import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import type { CapabilityOverview } from "@radplan/contracts-client";
import { CapabilityPanel } from "./CapabilityPanel";
import { LocalizationProvider } from "../app/localization";

const overview: CapabilityOverview = {
  siteId: "sample-site",
  siteName: "Sample site",
  region: "TEST",
  asOf: "2026-12-31",
  capabilities: [
    {
      key: "modality.photon",
      displayName: "Photon",
      category: "modality",
      summary: "Photon planning",
      enabled: true,
      blockers: [],
    },
    {
      key: "modality.proton",
      displayName: "Proton",
      category: "modality",
      summary: "Proton planning",
      enabled: false,
      blockers: [{ code: "not_commissioned", message: "Add a proton commissioning record." }],
    },
  ],
};

function renderPanel(fetch: typeof globalThis.fetch) {
  return render(
    <LocalizationProvider>
      <CapabilityPanel serverUrl="https://radplan.example" fetch={fetch} />
    </LocalizationProvider>,
  );
}

describe("CapabilityPanel", () => {
  it("shows enabled and blocked states with actionable blocker details", async () => {
    const fetch = vi.fn<typeof globalThis.fetch>().mockResolvedValue(
      new Response(JSON.stringify(overview), { status: 200, headers: { "Content-Type": "application/json" } }),
    );
    renderPanel(fetch);
    expect(await screen.findByText("✓ Enabled")).toBeInTheDocument();
    expect(screen.getByText("⊘ Blocked")).toBeInTheDocument();
    expect(screen.getByText("not_commissioned")).toBeInTheDocument();
    expect(screen.getByText("Add a proton commissioning record.")).toBeInTheDocument();
  });

  it("fails closed with a trace and allows retry after an interrupted request", async () => {
    const user = userEvent.setup();
    const fetch = vi
      .fn<typeof globalThis.fetch>()
      .mockResolvedValueOnce(
        new Response(JSON.stringify({ title: "Unavailable", status: 503, code: "server_unavailable", traceId: "trace-123" }), {
          status: 503,
          headers: { "Content-Type": "application/problem+json" },
        }),
      )
      .mockResolvedValueOnce(
        new Response(JSON.stringify(overview), { status: 200, headers: { "Content-Type": "application/json" } }),
      );
    renderPanel(fetch);

    expect(await screen.findByRole("alert")).toHaveTextContent("Optional workflows stay hidden");
    expect(screen.getByText("Trace: trace-123")).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Retry" }));
    expect(await screen.findByText("✓ Enabled")).toBeInTheDocument();
    expect(fetch).toHaveBeenCalledTimes(2);
  });
});
