# API contract conventions (v1)

**Status:** Baseline — established by [T1.1.4](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.1-monorepo-and-modular-backend/T1.1.4-establish-contract-generation.md) (2026-12-31).  
**Sources:** [Software Architecture Design v0.3](../Software%20Architecture%20Design%20v0.3.md) §18 (interface catalog, protocol strategy), §20 (data contracts and schema governance); AR-003/004.  
**Machine-readable contract:** middleware snapshot [src/Contracts/openapi/radplan-api-v1.json](../../src/Contracts/openapi/radplan-api-v1.json), generated TypeScript types in [src/Contracts/RadPlan.Contracts.Client](../../src/Contracts/RadPlan.Contracts.Client).

## Versioning

- The contract is versioned by document: `radplan-api-v1.json` (`info.version` `1.0.0`). Business endpoints live under `/api/v1`; the current document covers the host's health endpoints, the capability read model (`/api/v1/capabilities`), session (`/api/v1/session`), schema status (`/api/v1/system/schema`), artifact access (`/api/v1/artifacts/{sha256}` and `/api/v1/artifacts/{sha256}/access-tokens`), the clinical revision/edit-lease surface (F2.1 T2.1.5: `/api/v1/clinical/revisions/{revisionId}`, `/api/v1/clinical/revisions/{revisionId}/content`, `/api/v1/clinical/revisions/{revisionId}/approval`, `/api/v1/clinical/objects/{objectId}/edit-lease`, `/api/v1/clinical/edit-leases/{leaseId}` and `/api/v1/clinical/edit-leases/{leaseId}/renewal`), the historical-plan compatibility surface (F2.1 T2.1.6: `/api/v1/clinical/revisions/{revisionId}/compatibility` and `/api/v1/clinical/revisions/{revisionId}/compatibility/migration`) and the shared components below.
- Additive, backwards-compatible changes (new optional fields, new endpoints, new error codes) bump the minor version inside v1.
- Breaking changes (removed/renamed fields, changed types or required semantics) require a new document (`radplan-api-v2.json`) and a new `/api/v2` prefix; v1 stays available until clients migrate.
- Payload-level schema versions for geometry/dose/manifests follow architecture §20 (`schemaVersion`), independently of the HTTP document version.

## Authentication contract

The v1 document declares a `bearerAuth` HTTP security scheme (`scheme: bearer`, `bearerFormat: JWT`) and records `security` on every operation from endpoint metadata: operations annotated `.AllowAnonymous()` (health probes, version, capability read model) declare an empty `security` array, while every other operation requires `bearerAuth`. The contract therefore mirrors the host's secure-by-default authorization instead of a hand-maintained path allowlist; a contract test asserts the scheme and that each route is classified as anonymous or bearer-protected.

## Errors

All non-2xx responses use RFC 9457 `application/problem+json` with a stable `code` member in addition to `traceId`:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.5",
  "title": "Not Found",
  "status": 404,
  "code": "not_found",
  "traceId": "00-87dda2243bb2a7a9f295c44f32b2bda2-3a28f6aef16d80f8-00"
}
```

| Member | Required | Meaning |
|---|---|---|
| `title` | yes | Short human-readable summary (for humans, not branching). |
| `status` | yes | HTTP status code. |
| `code` | yes | Stable machine-readable code; clients branch on this only. |
| `traceId` | yes | Correlates the response with server logs and the audit trail. |
| `type` / `detail` / `instance` | no | RFC 9457 details; `detail` must be actionable for this occurrence. |
| `errors` | no | Field-level validation failures, keyed by JSON path (`{"beams[0].energyMv": ["must be greater than 0"]}`). |

Codes are defined in `RadPlanErrorCodes` (`src/Contracts/RadPlan.Contracts/Errors`): `validation_failed` (400), `unauthorized` (401), `forbidden` (403), `not_found` (404), `method_not_allowed` (405), `conflict` (409), `revision_conflict` (409/412), `precondition_failed` (412), `unsupported_media_type` (415), `rate_limited` (429), `capability_unavailable` (403, set explicitly when a capability gate blocks an endpoint), `artifact_not_found` (404), `artifact_integrity_failed` (409), `internal_error` (5xx), `service_unavailable` (503). Expired bearer tokens return `401` with `code: session_expired` and `WWW-Authenticate: Bearer error="invalid_token"`. Permission denials return `403` with `code: forbidden` and a `permission` extension naming the required key (see [authorization](authorization.md)); capability denials carry `capability` and `blockers` extensions. Artifact downloads require the `X-RadPlan-Artifact-Token` header referencing a short-lived `ArtifactAccessGrant`; token failures return `401`/`403` problems (see [secrets and encryption](secrets-and-encryption.md)). Extensions are informational — branch on `code`. Unknown statuses fall back to `http_<status>` so `code` is always present. The wire shape is mirrored by `ProblemDocument`, the OpenAPI `Problem` schema and the generated TypeScript `components["schemas"]["Problem"]`; a contract test asserts the property sets match.

Clinical concurrency and locking (F2.1 T2.1.5) add four codes: `precondition_required` (428), `edit_lease_held` (423), `edit_lease_expired` (409) and `edit_lease_not_held` (409). A clinical content write **must** be conditional: a missing or malformed `If-Match` header is rejected with `428` + `precondition_required` rather than `400` because RFC 9110 defines 428 exactly for "this resource requires conditional requests" — the status distinguishes a *missing precondition* from a malformed body, is understood by generic clients/intermediaries without parsing the problem body, and lets the fail-closed rule be enforced uniformly per resource. If-Match carries the revision token (ETag); a mismatch returns `409` + `revision_conflict` with a `currentRevisionToken` extension naming the token to rebase on — never silent last-write-wins. An unexpired edit lease held by another editor rejects writes with `423` + `edit_lease_held` (extensions: `currentHolder`, `leaseExpiresAt`).

Historical plan compatibility (F2.1 T2.1.6) adds two codes: `legacy_revision_read_only` (409 — a revision without the current plan content schema marker is read-only; edit by migrating into a new draft revision) and `unsupported_features_pending` (409 — approval refused because the revision manifest still reports unsupported plan features; the report is structured, API-visible via the compatibility endpoint and can never be rewritten away because provenance is append-only).

Trust boundary for migration reports (F2.1 review): the `unsupportedFeatures` array on `POST /api/v1/clinical/revisions/{id}/compatibility/migration` is client-supplied and the server cannot verify plan content semantics there — it is therefore size-bounded (at most 100 feature codes per report, at most 256 characters per detail) and a violation is rejected with 400 `validation_failed`; the accepted report is then recorded append-only in the manifest and audit-logged. A closed feature catalog lands with F3.x.

Stale-state recovery (F2.1 review, T2.1.4): `POST /api/v1/diagnostics/operations/stale-reconcile` exposes the idempotent dependency-invalidation reconcile sweep as an operator operation gated by `system.settings.manage` (admin). It recomputes dependency edges from the current approved revisions after an interrupted propagation and returns `{ newlyStale, restoredCurrent, waves }`; the run is audited (`clinical.stale_state_reconciled`, opaque counters only). Without persistence configured it returns `503 service_unavailable`.

Conflict handling follows architecture §18.2: clinical writes carry an expected revision and an idempotency key; concurrent edits return 409/412 (`conflict` / `revision_conflict`) — never silent last-write-wins. Long-running operations return `202 Accepted` with a job URI.

## Identifiers

- Every externally visible identifier is a canonical lowercase UUID string (schema `EntityId`, pattern `^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$`, 36 characters).
- Identifiers are opaque to clients: never parse, sort by or infer meaning from them; never expose database integers or composite keys.
- A mutation that produces a new immutable revision returns a new revision identifier; the object identifier is stable across revisions.

## Units and coordinates

- Units are explicit in field names via a unit suffix (`lengthMm`, `doseGy`, `angleDeg`, `durationMilliseconds`) or an explicit unit field; no field carries an implicit unit.
- Geometry uses DICOM patient coordinates in millimetres (LPS); conversion to display RAS conventions happens at the presentation boundary (see architecture §19–20). Angles are degrees; doses are Gy in API payloads (cGy only at DICOM `DoseGridScaling` boundaries); durations are milliseconds as `double`.
- Geometry, dose and contour payload contracts (axis order, voxel centres, interpolation, dose-to-medium vs water) are baselined in the imaging/planning/dose work items (F3.x/F4.x); this page fixes the naming and unit convention they must follow.

## Pagination

- Collection endpoints use forward-only cursor pagination: query parameters `limit` (integer, 1–200, default 50) and `cursor` (opaque string returned by the previous page). See reusable OpenAPI parameters `Limit` and `Cursor`.
- Responses use `{ "items": [...], "nextCursor": "..." }`; `nextCursor` is `null` on the last page and is the only end-of-collection signal.
- Server validation uses `PageRequest.Create(limit, cursor)` from `RadPlan.Contracts.Pagination`; out-of-range limits fail with 400 `validation_failed` and actionable `errors` rather than being silently clamped. `PageResponse<T>` serializes `items` and `nextCursor` only (derived `HasMore` is not on the wire).
- Offset/page-number pagination is not offered for clinical lists because revisions and inserts make offsets unstable.

## Generation workflow

The server owns generation of the OpenAPI document (`GET /openapi/v1.json`); the committed snapshot is the input to the TypeScript client.

```bash
# 1. Refresh the contract snapshot from the server-generated document (only after an intentional API change)
RADPLAN_UPDATE_OPENAPI_SNAPSHOT=1 dotnet test tests/contract/RadPlan.Server.ContractTests/RadPlan.Server.ContractTests.csproj -c Release

# 2. Regenerate the TypeScript schema from the snapshot
pnpm --filter @radplan/contracts-client generate

# 3. Verify server + client contracts
dotnet test RadPlanStudio.slnx -c Release
pnpm --filter @radplan/contracts-client test
```

- `tests/contract/RadPlan.Server.ContractTests` fails when the server document, the committed snapshot and the live problem/health payloads diverge, or when the `Problem` schema and `ProblemDocument` properties differ.
- Declared `application/problem+json` responses always reference the canonical `Problem` schema; the host transformer replaces the framework `ProblemDetails` reference and removes the duplicate schema.
- The client package's `schema.test.ts` fails when `src/schema.d.ts` is stale relative to the snapshot. CI (T1.4.1) will run both checks and reject drift.
- The TypeScript package exposes `createRadPlanClient` (typed `openapi-fetch` client), `toProblemError` (normalizes any problem response to `RadPlanApiError` preserving `code` and `traceId`) and `createCapabilityGate` (UI gate built from `GET /api/v1/capabilities`, see [capability-registry.md](capability-registry.md)) plus `createPermissionGate`/`PermissionGate` (UI gate built from `SessionInfo.permissions`, see [authorization.md](authorization.md)). Do not hand-write transport types in application code; import them from `@radplan/contracts-client`.
