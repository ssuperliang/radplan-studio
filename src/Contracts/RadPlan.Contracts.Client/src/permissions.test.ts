import { describe, expect, expectTypeOf, it } from "vitest";
import {
  PermissionDeniedError,
  PermissionGate,
  createPermissionGate,
  type SessionInfo,
} from "./index.js";

const session: SessionInfo = {
  userId: "4b1b6b8e-3c7a-4a9b-9f3e-1e2d3c4b5a69",
  issuer: "https://identity.example",
  subject: "alice",
  displayName: "Alice Planner",
  roles: ["planner"],
  expiresAt: "2026-12-31T12:00:00Z",
  permissions: ["patient.read", "plan.edit", "plan.read"],
};

describe("PermissionGate", () => {
  it("grants only exact server-issued permissions and preserves distinct entries", () => {
    const gate = createPermissionGate({ permissions: ["plan.edit", "plan.read", "plan.edit", ""] });

    expect(gate.permissions).toEqual(["plan.edit", "plan.read"]);
    expect(gate.has("plan.edit")).toBe(true);
    expect(gate.has("system.schema.read")).toBe(false);
    expect(gate.has("")).toBe(false);
    expect(() => gate.require("plan.edit")).not.toThrow();
  });

  it("throws PermissionDeniedError naming the permission when access is denied", () => {
    const gate = createPermissionGate(session);

    expect(() => gate.require("system.schema.read")).toThrow(PermissionDeniedError);
    try {
      gate.require("system.schema.read");
    } catch (error) {
      expect(error).toBeInstanceOf(PermissionDeniedError);
      expect((error as PermissionDeniedError).permission).toBe("system.schema.read");
      expect((error as PermissionDeniedError).message).toContain("system.schema.read");
    }
  });

  it("fails closed when the session is missing or has no permissions", () => {
    expect(createPermissionGate(null).has("patient.read")).toBe(false);
    expect(createPermissionGate(undefined).permissions).toEqual([]);
    expect(createPermissionGate({ permissions: [] }).has("patient.read")).toBe(false);
    expect(new PermissionGate(null).permissions).toEqual([]);
    expect(() => createPermissionGate(null).require("patient.read")).toThrow(PermissionDeniedError);
  });

  it("exposes the generated session and schema types", () => {
    expectTypeOf<SessionInfo["permissions"]>().toEqualTypeOf<string[]>();
    expectTypeOf<SessionInfo["roles"]>().toEqualTypeOf<string[]>();
  });
});
