import { describe, expect, it, vi } from "vitest";
import {
  CapabilityUnavailableError,
  createCapabilityGate,
  createRadPlanClient,
  type CapabilityOverview,
} from "./index.js";

const overview: CapabilityOverview = {
  siteId: "sample-site",
  siteName: "RadPlan Sample Site",
  region: "SAMPLE",
  asOf: "2026-12-31",
  capabilities: [
    {
      key: "modality.photon",
      displayName: "Photon planning",
      category: "Modality",
      summary: "Photon external-beam planning.",
      enabled: true,
      blockers: [],
    },
    {
      key: "modality.proton",
      displayName: "Proton planning",
      category: "Modality",
      summary: "Proton pencil-beam planning.",
      enabled: false,
      blockers: [
        { code: "not_licensed", message: "No licence entitlement covers 'modality.proton'." },
        { code: "not_commissioned", message: "No commissioning record exists for 'modality.proton'." },
      ],
    },
  ],
};

describe("CapabilityGate", () => {
  it("is enabled only when the overview explicitly says so", () => {
    const gate = createCapabilityGate(overview);

    expect(gate.isEnabled("modality.photon")).toBe(true);
    expect(gate.isEnabled("modality.proton")).toBe(false);
    expect(gate.isEnabled("modality.unknown")).toBe(false);
    expect(gate.enabledKeys).toEqual(["modality.photon"]);
    expect(gate.siteId).toBe("sample-site");
    expect(gate.region).toBe("SAMPLE");
  });

  it("exposes the same blockers the API returns", () => {
    const gate = createCapabilityGate(overview);

    expect(gate.blockers("modality.proton").map((blocker) => blocker.code)).toEqual([
      "not_licensed",
      "not_commissioned",
    ]);
    expect(gate.blockers("modality.unknown")).toEqual([]);
  });

  it("require passes for enabled capabilities and throws with blockers otherwise", () => {
    const gate = createCapabilityGate(overview);

    expect(() => gate.require("modality.photon")).not.toThrow();

    let thrown: unknown;
    try {
      gate.require("modality.proton");
    } catch (error) {
      thrown = error;
    }

    expect(thrown).toBeInstanceOf(CapabilityUnavailableError);
    const error = thrown as CapabilityUnavailableError;
    expect(error.capability).toBe("modality.proton");
    expect(error.blockers).toHaveLength(2);
    expect(error.message).toContain("not_licensed");
  });

  it("fails closed for keys missing from the overview", () => {
    const gate = createCapabilityGate(overview);

    expect(() => gate.require("modality.unknown")).toThrowError(CapabilityUnavailableError);
    expect(() => gate.require("modality.unknown")).toThrow("not present in the capability overview");
  });

  it("builds from the typed capabilities endpoint", async () => {
    const fetchMock = vi.fn(async (_request: Request) =>
      new Response(JSON.stringify(overview), { status: 200, headers: { "content-type": "application/json" } }),
    );
    const client = createRadPlanClient({
      baseUrl: "https://radplan.example",
      fetch: fetchMock as unknown as typeof fetch,
    });

    const result = await client.GET("/api/v1/capabilities");

    expect(result.response.status).toBe(200);
    expect(result.data?.siteId).toBe("sample-site");
    const gate = createCapabilityGate(result.data!);
    expect(gate.isEnabled("modality.photon")).toBe(true);
    expect(gate.isEnabled("modality.proton")).toBe(false);
    expect(fetchMock.mock.calls[0]?.[0]?.url).toBe("https://radplan.example/api/v1/capabilities");
  });
});
