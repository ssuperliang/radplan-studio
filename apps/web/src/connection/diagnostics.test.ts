import { describe, expect, it, vi } from "vitest";
import { diagnoseConnection } from "./diagnostics";

const overview = {
  siteId: "sample-site",
  siteName: "Sample site",
  region: "TEST",
  asOf: "2026-12-31",
  capabilities: [{ key: "modality.photon", enabled: true, blockers: [] }],
};

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
}

function healthyFetch() {
  return vi.fn<typeof globalThis.fetch>(async (input) => {
    const url = String(input);
    if (url.endsWith("/health/live")) return jsonResponse({ status: "healthy" });
    if (url.endsWith("/health/ready")) return jsonResponse({ status: "healthy" });
    if (url.endsWith("/api/v1/capabilities")) return jsonResponse(overview);
    return new Response("not found", { status: 404 });
  });
}

describe("connection diagnostics", () => {
  it("reports ready server and site capability summary", async () => {
    const result = await diagnoseConnection({ mode: "managed", serverUrl: "https://radplan.example" }, healthyFetch());
    expect(result.ok).toBe(true);
    expect(result.checks.map((check) => check.id)).toEqual(["address", "proxy", "liveness", "readiness", "capabilities"]);
    expect(result.server).toMatchObject({ siteName: "Sample site", enabledCapabilities: 1, blockedCapabilities: 0 });
  });

  it("explains certificate/proxy failures without bypassing TLS", async () => {
    const fetchImpl = vi.fn<typeof globalThis.fetch>().mockRejectedValue(new TypeError("Failed to fetch"));
    const result = await diagnoseConnection({ mode: "managed", serverUrl: "https://radplan.example" }, fetchImpl);
    expect(result.ok).toBe(false);
    const tls = result.checks.find((check) => check.id === "tls");
    expect(tls?.status).toBe("fail");
    expect(tls?.remediation).toContain("never bypassed");
    expect(tls?.remediation).toContain("OS trust store");
  });

  it("reports readiness 503 with trace and retry guidance", async () => {
    const fetchImpl = vi.fn<typeof globalThis.fetch>(async (input) => {
      const url = String(input);
      if (url.endsWith("/health/live")) return jsonResponse({ status: "healthy" });
      if (url.endsWith("/health/ready")) return jsonResponse({ status: 503, code: "not_ready", traceId: "trace-ready" }, 503);
      return new Response("", { status: 404 });
    });
    const result = await diagnoseConnection({ mode: "managed", serverUrl: "https://radplan.example" }, fetchImpl);
    expect(result.ok).toBe(false);
    const readiness = result.checks.find((check) => check.id === "readiness");
    expect(readiness?.traceId).toBe("trace-ready");
    expect(readiness?.remediation).toContain("Retry");
  });

  it("rejects an invalid address before any network request", async () => {
    const fetchImpl = vi.fn<typeof globalThis.fetch>();
    const result = await diagnoseConnection({ mode: "managed", serverUrl: "http://remote.example" }, fetchImpl);
    expect(result.ok).toBe(false);
    expect(fetchImpl).not.toHaveBeenCalled();
    expect(result.checks[0]?.remediation).toContain("Correct the server address");
  });

  it("fails closed for unsupported standalone mode", async () => {
    const result = await diagnoseConnection({ mode: "standalone", serverUrl: "https://radplan.example" });
    expect(result.ok).toBe(false);
    expect(result.checks[0]?.detail).toContain("not installed");
  });
});
