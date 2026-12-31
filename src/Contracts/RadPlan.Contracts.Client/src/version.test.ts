import { describe, expect, it } from "vitest";
import { evaluateCompatibility, type ServiceVersion } from "./version";

const server: ServiceVersion = {
  product: "RadPlan Studio",
  serverVersion: "0.1.0",
  apiVersion: "v1",
  minimumClientVersion: "0.1.0",
  minimumServerVersion: "0.1.0",
};

describe("client/server compatibility", () => {
  it("accepts a matching API version and supported versions", () => {
    expect(evaluateCompatibility("0.1.0", server)).toEqual({ compatible: true });
    expect(evaluateCompatibility("0.2.0", server)).toEqual({ compatible: true });
  });

  it("blocks outdated clients with signed-update/rollback guidance", () => {
    const result = evaluateCompatibility("0.0.9", server);
    expect(result).toMatchObject({ compatible: false, code: "client_outdated" });
    expect(result.remediation).toContain("Clinical data is preserved");
  });

  it("blocks a server below its own minimum version", () => {
    const result = evaluateCompatibility("0.1.0", { ...server, serverVersion: "0.0.1" });
    expect(result).toMatchObject({ compatible: false, code: "server_outdated" });
  });

  it("blocks mismatched API major/version", () => {
    expect(evaluateCompatibility("0.1.0", { ...server, apiVersion: "v2" })).toMatchObject({
      compatible: false,
      code: "api_version_unsupported",
    });
  });

  it("fails closed on malformed or missing versions", () => {
    expect(evaluateCompatibility("dev", server)).toMatchObject({ compatible: false, code: "invalid_version" });
    expect(evaluateCompatibility("0.1.0", { ...server, minimumClientVersion: "1.0" })).toMatchObject({
      compatible: false,
      code: "invalid_version",
    });
  });
});
