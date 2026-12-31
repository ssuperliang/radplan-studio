import type { components } from "./schema.js";
import { toProblemError, type RadPlanClient } from "./client.js";

/** Generated audit event (schema `AuditEvent`) — no PHI; targets are opaque stable IDs. */
export type AuditEvent = components["schemas"]["AuditEvent"];

/** Generated chain-verification report (schema `AuditVerificationReport`). */
export type AuditVerificationReport = components["schemas"]["AuditVerificationReport"];

/** Generated paged audit-event envelope (schema `PageResponseOfAuditEvent`). */
export type AuditEventPage = components["schemas"]["PageResponseOfAuditEvent"];

/**
 * Reads one page of audit events (`GET /api/v1/audit/events`, `audit.read` permission required).
 * Access to the trail is itself audited by the server; cursors are opaque forward-only values
 * from {@link AuditEventPage.nextCursor}.
 */
export async function listAuditEvents(
  client: RadPlanClient,
  options: { limit?: number; cursor?: string } = {},
): Promise<AuditEventPage> {
  const { data, error, response } = await client.GET("/api/v1/audit/events", {
    params: {
      query: {
        ...(options.limit !== undefined ? { limit: options.limit } : {}),
        ...(options.cursor !== undefined ? { cursor: options.cursor } : {}),
      },
    },
  });
  if (error || !data) throw toProblemError(response, error);
  return data;
}

/**
 * Verifies the full audit digest chain (`GET /api/v1/audit/verify`, `audit.read` permission
 * required). A report with `verified=false` names the first broken sequence — a tamper signal
 * that must be escalated, never retried or silenced.
 */
export async function verifyAuditTrail(client: RadPlanClient): Promise<AuditVerificationReport> {
  const { data, error, response } = await client.GET("/api/v1/audit/verify");
  if (error || !data) throw toProblemError(response, error);
  return data;
}
