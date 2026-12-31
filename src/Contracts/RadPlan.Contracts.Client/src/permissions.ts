import type { components } from "./schema.js";

/** Generated session payload (schema `SessionInfo`). */
export type SessionInfo = components["schemas"]["SessionInfo"];

/** Schema status payload returned by `GET /api/v1/system/schema` (schema `SchemaStatus`). */
export type SchemaStatus = components["schemas"]["SchemaStatus"];

/**
 * Raised by {@link PermissionGate.require} when the server-issued session does not contain the
 * required permission. The API remains the enforcement point; this lets the UI block the action
 * with the same decision before issuing a request.
 */
export class PermissionDeniedError extends Error {
  readonly permission: string;

  constructor(permission: string) {
    super(`Permission '${permission}' is not granted for the current session.`);
    this.name = "PermissionDeniedError";
    this.permission = permission;
  }
}

/**
 * UI-side permission gate built from `SessionInfo.permissions` (`GET /api/v1/session`). It mirrors
 * the server-side `RequirePermission` filter: only the exact server-issued permission list grants
 * access, missing/empty/unknown entries deny (fail closed), and permissions are never re-derived
 * from roles on the client. The API still enforces every call.
 */
export class PermissionGate {
  private readonly granted: ReadonlySet<string>;

  /** Effective global permissions issued by the server, preserving server order with duplicates removed. */
  readonly permissions: readonly string[];

  constructor(permissions: readonly string[] | null | undefined) {
    const unique: string[] = [];
    const seen = new Set<string>();
    for (const permission of permissions ?? []) {
      if (typeof permission === "string" && permission.length > 0 && !seen.has(permission)) {
        seen.add(permission);
        unique.push(permission);
      }
    }
    this.permissions = unique;
    this.granted = seen;
  }

  /** True only when the session explicitly carries the permission key. */
  has(permission: string): boolean {
    return typeof permission === "string" && permission.length > 0 && this.granted.has(permission);
  }

  /** Throws {@link PermissionDeniedError} unless the session carries the permission key. */
  require(permission: string): void {
    if (!this.has(permission)) {
      throw new PermissionDeniedError(permission);
    }
  }
}

/** Creates a {@link PermissionGate} from a session payload; a missing session denies everything. */
export function createPermissionGate(session: Pick<SessionInfo, "permissions"> | null | undefined): PermissionGate {
  return new PermissionGate(session?.permissions);
}
