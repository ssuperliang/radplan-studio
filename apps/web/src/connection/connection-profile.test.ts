import { describe, expect, it } from "vitest";
import {
  createProfile,
  loadStoredProfile,
  normalizeProxyUrl,
  normalizeServerUrl,
  PROFILE_STORAGE_KEY,
  saveProfile,
  validateProfile,
} from "./connection-profile";

describe("connection profile rules", () => {
  it("requires HTTPS except for localhost development and trims to an origin", () => {
    expect(normalizeServerUrl("https://radplan.example.org/subpath")).toEqual({ ok: false, message: expect.stringContaining("origin only") });
    expect(normalizeServerUrl("http://radplan.example.org")).toEqual({ ok: false, message: expect.stringContaining("Use HTTPS") });
    expect(normalizeServerUrl("http://localhost:5080")).toEqual({ ok: true, url: "http://localhost:5080" });
    expect(normalizeServerUrl("https://radplan.example.org/")).toEqual({ ok: true, url: "https://radplan.example.org" });
  });

  it("rejects credentials, query strings and unsupported protocols in addresses", () => {
    expect(normalizeServerUrl("https://user:secret@radplan.example.org").ok).toBe(false);
    expect(normalizeServerUrl("https://radplan.example.org/?token=x").ok).toBe(false);
    expect(normalizeServerUrl("ftp://radplan.example.org").ok).toBe(false);
    expect(normalizeServerUrl("")).toEqual({ ok: false, message: expect.stringContaining("Enter the managed server") });
  });

  it("never stores proxy credentials and accepts explicit proxy origins only", () => {
    expect(normalizeProxyUrl("http://proxy.example.org:8080")).toEqual({ ok: true, url: "http://proxy.example.org:8080" });
    expect(normalizeProxyUrl("http://user:pass@proxy.example.org:8080").ok).toBe(false);
    expect(normalizeProxyUrl("http://proxy.example.org/path").ok).toBe(false);
    expect(normalizeProxyUrl("")).toEqual({ ok: true });
  });

  it("rejects standalone selection in this connected-client release", () => {
    const profile = createProfile({ name: "Standalone", mode: "standalone", serverUrl: "https://unused.example" });
    expect(validateProfile(profile).join(" ")).toContain("Standalone mode requires a managed local service");
    const managed = createProfile({ name: " Site ", mode: "managed", serverUrl: "https://radplan.example" });
    expect(validateProfile(managed)).toEqual([]);
  });

  it("fails closed on corrupt persisted profiles", () => {
    window.localStorage.setItem(PROFILE_STORAGE_KEY, "{not-json");
    const loaded = loadStoredProfile();
    expect(loaded.profile).toBeNull();
    expect(loaded.problem?.code).toBe("profile_corrupt");
    expect(loaded.problem?.action).toContain("Re-enter");
  });

  it("round-trips a valid profile without secrets", () => {
    const profile = createProfile({ name: "Main", mode: "managed", serverUrl: "https://radplan.example" });
    expect(saveProfile(profile)).toBeNull();
    expect(loadStoredProfile().profile).toEqual(profile);
    expect(window.localStorage.getItem(PROFILE_STORAGE_KEY)).not.toMatch(/password|token/i);
  });
});
