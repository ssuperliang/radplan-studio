/**
 * Pure helpers for the staged import status UX (F2.2 T2.2.5). The server sends diagnostics as
 * `"code: message"` strings (`StagedDiagnostic.ToString()`), so structured rendering splits on the
 * first separator without guessing at codes. Nothing here touches PHI: the wire views are
 * PHI-free and the UI must not pull patient names or MRNs from anywhere else.
 */

/** Permission enforced by every staged-import endpoint (`ImportEndpoints.cs`). */
export const IMPORT_PERMISSION = "plan.import";

export interface ParsedDiagnostic {
  /** Stable diagnostic code, e.g. `import.unresolved_series_reference`. */
  code: string;
  /** Human-readable explanation that follows the code. */
  message: string;
}

/**
 * Splits a wire diagnostic (`"code: message"`) into its stable code and message. A value without
 * the separator is treated as a bare code so unknown formats still render instead of crashing.
 */
export function parseDiagnostic(raw: string): ParsedDiagnostic {
  const separator = raw.indexOf(": ");
  if (separator === -1) {
    return { code: raw, message: "" };
  }
  return { code: raw.slice(0, separator), message: raw.slice(separator + 2) };
}

/** Short display form of a UUID (first segment) for tables and headings. */
export function shortId(id: string): string {
  const head = id.split("-")[0] ?? id;
  return head.length > 0 ? head : id;
}

/** Locale-independent byte size with an explicit unit (never a bare number). */
export function formatByteLength(bytes: number): string {
  if (!Number.isFinite(bytes) || bytes < 0) {
    return "0 B";
  }
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KiB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MiB`;
}

/**
 * Generates the publish idempotency key. Publish replays are safe by contract, so the key only
 * needs to be unique per confirmation click, never persisted by the UI. Falls back to a
 * timestamp+random key in environments without `crypto.randomUUID` (jsdom, older browsers).
 */
export function createIdempotencyKey(): string {
  const webCrypto = globalThis.crypto;
  if (webCrypto && typeof webCrypto.randomUUID === "function") {
    return webCrypto.randomUUID();
  }
  return `publish-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 12)}`;
}

/** Instance states that block publish and therefore need operator attention. */
export const ATTENTION_STATES = ["unresolved", "partial", "conflicting", "quarantined"] as const;

/** True when at least one instance still needs diagnosis before publish. */
export function needsAttention(batch: { unresolved: number; partial: number; conflicting: number; quarantined: number }): boolean {
  return batch.unresolved + batch.partial + batch.conflicting + batch.quarantined > 0;
}
