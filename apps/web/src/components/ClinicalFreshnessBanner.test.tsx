import { act, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { RadPlanClient } from "@radplan/contracts-client";
import { LocalizationProvider } from "../app/localization";
import type { RevisionFreshnessItem, WatchedRevisionReference } from "../workspace/offline-state";
import { ClinicalFreshnessBanner } from "./ClinicalFreshnessBanner";

const watched: WatchedRevisionReference[] = [
  {
    itemId: "active-plan",
    objectId: "11111111-1111-4111-8111-111111111111",
    revisionId: "22222222-2222-4222-8222-222222222222",
    expectedRevisionToken: "tok-1",
  },
];

const currentItem: RevisionFreshnessItem = {
  itemId: "active-plan",
  objectId: watched[0]!.objectId,
  revisionId: watched[0]!.revisionId,
  state: "current_approved",
  isApproved: true,
  isCurrentApproved: true,
  isDependencyStale: false,
  tokenMatches: true,
  isSafeAsCurrent: true,
  actionCode: "none",
  diagnostic: "Pinned revision is current approved.",
};

function modePayload(readOnly = false) {
  return {
    mode: readOnly ? "downtime_read_only" : "normal",
    readOnly,
    canApprove: !readOnly,
    canEditDrafts: !readOnly,
    canReadApproved: true,
    operatorDowntimeReadOnly: readOnly,
    databaseReachable: true,
    checkedAt: new Date().toISOString(),
    reason: readOnly ? "Operator downtime mode enabled" : "Normal mode",
  };
}

afterEach(() => {
  Object.defineProperty(navigator, "onLine", { value: true, configurable: true });
  window.dispatchEvent(new Event("online"));
});

describe("ClinicalFreshnessBanner (T2.5.4)", () => {
  it("marks reference current while verified online, then blocks current use immediately on disconnect", async () => {
    const client = {
      GET: vi.fn(async () => ({ data: modePayload(), response: new Response(null, { status: 200 }) })),
      POST: vi.fn(async () => ({
        data: { checkedAt: new Date().toISOString(), mode: "normal", databaseReachable: true, items: [currentItem] },
        response: new Response(null, { status: 200 }),
      })),
    } as unknown as RadPlanClient;

    render(
      <LocalizationProvider>
        <ClinicalFreshnessBanner client={client} watched={watched} pollIntervalMs={0} />
      </LocalizationProvider>,
    );

    await waitFor(() => expect(screen.getByTestId("clinical-freshness-all-current")).toBeInTheDocument());
    expect(screen.getByTestId("clinical-reference-active-plan")).toHaveAttribute("data-usable-as-current", "true");

    // Browser goes offline: even though the cached item was current_approved, it must stop being current.
    Object.defineProperty(navigator, "onLine", { value: false, configurable: true });
    act(() => {
      window.dispatchEvent(new Event("offline"));
    });

    expect(screen.getByTestId("clinical-offline-banner")).toHaveAttribute("data-can-approve", "false");
    expect(screen.getByTestId("clinical-reference-active-plan")).toHaveAttribute("data-usable-as-current", "false");
    expect(screen.queryByTestId("clinical-freshness-all-current")).not.toBeInTheDocument();
  });

  it("shows downtime read-only banner and blocks current-cache trust in downtime mode", async () => {
    const client = {
      GET: vi.fn(async () => ({ data: modePayload(true), response: new Response(null, { status: 200 }) })),
      POST: vi.fn(async () => ({
        data: { checkedAt: new Date().toISOString(), mode: "downtime_read_only", databaseReachable: true, items: [currentItem] },
        response: new Response(null, { status: 200 }),
      })),
    } as unknown as RadPlanClient;

    render(
      <LocalizationProvider>
        <ClinicalFreshnessBanner client={client} watched={watched} pollIntervalMs={0} />
      </LocalizationProvider>,
    );

    await waitFor(() => expect(screen.getByTestId("clinical-downtime-banner")).toBeInTheDocument());
    expect(screen.getByTestId("clinical-downtime-banner")).toHaveAttribute("data-can-approve", "false");
    expect(screen.getByTestId("clinical-reference-active-plan")).toHaveAttribute("data-usable-as-current", "false");
  });

  it("clears cached freshness evidence and shows revocation notice when server returns 403", async () => {
    let authorized = true;
    const client = {
      GET: vi.fn(async () => {
        if (!authorized) {
          return { data: undefined, error: { code: "forbidden", status: 403, title: "Forbidden", traceId: "t-403" }, response: new Response(null, { status: 403 }) };
        }
        return { data: modePayload(), response: new Response(null, { status: 200 }) };
      }),
      POST: vi.fn(async () => {
        if (!authorized) {
          return { data: undefined, error: { code: "forbidden", status: 403, title: "Forbidden", traceId: "t-403" }, response: new Response(null, { status: 403 }) };
        }
        return {
          data: { checkedAt: new Date().toISOString(), mode: "normal", databaseReachable: true, items: [currentItem] },
          response: new Response(null, { status: 200 }),
        };
      }),
    } as unknown as RadPlanClient;

    render(
      <LocalizationProvider>
        <ClinicalFreshnessBanner client={client} watched={watched} pollIntervalMs={0} />
      </LocalizationProvider>,
    );

    await waitFor(() => expect(screen.getByTestId("clinical-freshness-all-current")).toBeInTheDocument());
    authorized = false;

    // Simulate periodic poll discovering 403 revocation.
    Object.defineProperty(navigator, "onLine", { value: true, configurable: true });
    act(() => {
      window.dispatchEvent(new Event("online"));
    });

    await waitFor(() => expect(screen.getByTestId("clinical-access-revoked-banner")).toBeInTheDocument());
    expect(screen.queryByTestId("clinical-freshness-all-current")).not.toBeInTheDocument();
  });
});
