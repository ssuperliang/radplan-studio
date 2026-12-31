import { describe, expect, it, vi } from "vitest";
import {
  RadPlanApiError,
  createRadPlanClient,
  listAuditEvents,
  verifyAuditTrail,
  type AuditEvent,
  type AuditVerificationReport,
} from "./index.js";

function jsonResponse(body: unknown, status = 200, contentType = "application/json"): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { "content-type": contentType },
  });
}

const sampleEvent: AuditEvent = {
  sequence: 1,
  eventId: "018f1c2e-7c1a-7d10-9f3b-0d1e2f3a4b5c",
  timestamp: "2026-12-31T00:00:00.0000000+00:00",
  actorIdentity: "https://identity.example|alice",
  actorRole: "admin",
  action: "audit.read",
  outcome: "ok",
  payloadDigest: "a".repeat(64),
  previousEventDigest: null,
  eventDigest: "b".repeat(64),
};

const cleanReport: AuditVerificationReport = {
  verified: true,
  eventCount: 3,
  firstBrokenSequence: null,
  reason: null,
  verifiedAt: "2026-12-31T00:00:00.0000000+00:00",
};

describe("audit client helpers", () => {
  it("lists one page of audit events with the typed payload", async () => {
    const fetchMock = vi.fn(async (_request: Request) =>
      jsonResponse({ items: [sampleEvent], nextCursor: "Mg" }),
    );

    const client = createRadPlanClient({
      baseUrl: "https://radplan.example",
      fetch: fetchMock as unknown as typeof fetch,
    });

    const page = await listAuditEvents(client, { limit: 1 });

    expect(page.items).toHaveLength(1);
    expect(page.items[0]!.action).toBe("audit.read");
    expect(page.nextCursor).toBe("Mg");

    const request = fetchMock.mock.calls[0]?.[0];
    expect(request?.url).toBe("https://radplan.example/api/v1/audit/events?limit=1");
  });

  it("returns the chain-verification report and surfaces problems as structured errors", async () => {
    const fetchMock = vi.fn(async (_request: Request) =>
      jsonResponse(cleanReport),
    );

    const client = createRadPlanClient({
      baseUrl: "https://radplan.example",
      fetch: fetchMock as unknown as typeof fetch,
    });

    const report = await verifyAuditTrail(client);
    expect(report.verified).toBe(true);
    expect(report.eventCount).toBe(3);
    expect(report.firstBrokenSequence).toBeNull();

    const denied = vi.fn(async (_request: Request) =>
      jsonResponse(
        {
          title: "Forbidden",
          status: 403,
          code: "forbidden",
          traceId: "trace-1",
        },
        403,
        "application/problem+json",
      ),
    );
    const deniedClient = createRadPlanClient({
      baseUrl: "https://radplan.example",
      fetch: denied as unknown as typeof fetch,
    });

    await expect(verifyAuditTrail(deniedClient)).rejects.toThrow(RadPlanApiError);
  });

  it("rejects a tampered-trail report as a typed value a caller must escalate", async () => {
    const tampered: AuditVerificationReport = {
      verified: false,
      eventCount: 3,
      firstBrokenSequence: 2,
      reason: "Event digest mismatch at sequence 2.",
      verifiedAt: "2026-12-31T00:00:00.0000000+00:00",
    };
    const fetchMock = vi.fn(async (_request: Request) => jsonResponse(tampered));

    const client = createRadPlanClient({
      baseUrl: "https://radplan.example",
      fetch: fetchMock as unknown as typeof fetch,
    });

    const report = await verifyAuditTrail(client);
    expect(report.verified).toBe(false);
    expect(report.firstBrokenSequence).toBe(2);
    expect(report.reason).toContain("sequence 2");
  });
});
