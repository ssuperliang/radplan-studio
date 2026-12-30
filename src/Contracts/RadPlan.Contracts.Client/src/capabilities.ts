import type { components } from "./schema.js";

/** Generated capability types (schemas `CapabilityBlocker`, `CapabilityAvailability`, `CapabilityOverview`). */
export type CapabilityBlocker = components["schemas"]["CapabilityBlocker"];
export type CapabilityAvailability = components["schemas"]["CapabilityAvailability"];
export type CapabilityOverview = components["schemas"]["CapabilityOverview"];

/**
 * Raised by {@link CapabilityGate.require} when a UI action needs a capability that is not
 * enabled. Carries the same blocker list the server-side gate returns, so the UI can show why
 * the action is unavailable instead of failing on a request.
 */
export class CapabilityUnavailableError extends Error {
  readonly capability: string;
  readonly blockers: readonly CapabilityBlocker[];

  constructor(capability: string, blockers: readonly CapabilityBlocker[]) {
    const detail =
      blockers.length > 0
        ? blockers.map((blocker) => `${blocker.code}: ${blocker.message}`).join(" ")
        : "not present in the capability overview";
    super(`Capability '${capability}' is not enabled for this site (${detail}).`);
    this.name = "CapabilityUnavailableError";
    this.capability = capability;
    this.blockers = blockers;
  }
}

/**
 * UI-side gate built from `GET /api/v1/capabilities`. It mirrors the server-side
 * `RequireCapability` filter: unknown keys fail closed, and {@link require} throws with the same
 * blockers the API would return. Use `isEnabled` to hide/disable uncommissioned workflows and
 * `require` to guard client-side actions before calling the API (the API still enforces).
 */
export class CapabilityGate {
  readonly siteId: string;
  readonly siteName: string;
  readonly region: string;
  readonly asOf: string;

  private readonly byKey: ReadonlyMap<string, CapabilityAvailability>;

  constructor(overview: CapabilityOverview) {
    this.siteId = overview.siteId;
    this.siteName = overview.siteName;
    this.region = overview.region;
    this.asOf = overview.asOf;
    this.byKey = new Map(overview.capabilities.map((capability) => [capability.key, capability]));
  }

  /** True only when the overview explicitly reports the capability as enabled. */
  isEnabled(key: string): boolean {
    return this.byKey.get(key)?.enabled === true;
  }

  /** Returns the evaluated availability, or `undefined` for keys missing from the overview. */
  get(key: string): CapabilityAvailability | undefined {
    return this.byKey.get(key);
  }

  /** Returns the blockers for a capability; unknown keys return an empty list. */
  blockers(key: string): readonly CapabilityBlocker[] {
    return this.byKey.get(key)?.blockers ?? [];
  }

  /** Keys currently enabled for the site, in overview order. */
  get enabledKeys(): string[] {
    return [...this.byKey.values()].filter((capability) => capability.enabled).map((capability) => capability.key);
  }

  /** Throws {@link CapabilityUnavailableError} unless the capability is enabled. */
  require(key: string): void {
    if (!this.isEnabled(key)) {
      throw new CapabilityUnavailableError(key, this.blockers(key));
    }
  }
}

/** Creates a {@link CapabilityGate} from the API overview payload. */
export function createCapabilityGate(overview: CapabilityOverview): CapabilityGate {
  return new CapabilityGate(overview);
}
