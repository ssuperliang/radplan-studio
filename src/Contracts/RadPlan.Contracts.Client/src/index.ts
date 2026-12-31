export {
  RadPlanApiError,
  createRadPlanClient,
  toProblemError,
  type Problem,
  type RadPlanClient,
  type RadPlanClientOptions,
} from "./client.js";
export {
  CapabilityGate,
  CapabilityUnavailableError,
  createCapabilityGate,
  type CapabilityAvailability,
  type CapabilityBlocker,
  type CapabilityOverview,
} from "./capabilities.js";
export type { components, operations, paths } from "./schema.js";
export {
  PermissionDeniedError,
  PermissionGate,
  createPermissionGate,
  type SchemaStatus,
  type SessionInfo,
} from "./permissions.js";
export {
  listAuditEvents,
  verifyAuditTrail,
  type AuditEvent,
  type AuditEventPage,
  type AuditVerificationReport,
} from "./audit.js";
export type { ServiceVersion } from "./version.js";
export { evaluateCompatibility, type CompatibilityCode, type VersionCompatibility } from "./version.js";
