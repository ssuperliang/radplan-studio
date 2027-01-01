# Workspace snapshot schema (IF-15 / F2.5 T2.5.1)

A workspace snapshot persists **presentation state only** for one authenticated owner and one
clinical context. It never writes `patient.clinical_objects`, `patient.object_revisions`,
approval metadata, dose results or the clinical active plan. Saving a snapshot referencing a draft
or approved revision never changes that revision's status, approval fields or immutability
guarantees.

## Three independent version layers

| Field | Example | Meaning |
|---|---|---|
| `stateSchemaVersion` (row + request/response envelope) | `"1.0.0"` | Snapshot envelope contract version; unknown versions are rejected with `400 validation_failed`. Current and minimum supported version: `"1.0.0"`. |
| `state.stateVersion` (inside `state_json`) | `1` | UI layout/state payload version defined by `WorkspaceSnapshotState` (`docs/architecture/schemas/workspace-snapshot-1.0.0.schema.json`). Must be `1`. |
| `snapshotVersion` / ETag `"v{n}"` (row) | `3` | Optimistic concurrency counter per workspace row. Starts at 1; every non-replay write increments it. `If-Match: "v{n}"` is mandatory on `PUT /api/v1/workspaces/{workspaceId}` (`428 precondition_required` when missing/weak; `412 precondition_failed` on mismatch). |

## Owner and context scoping

- `OwnerSubject` is `{Issuer}|{Subject}` from the authenticated account. Cross-owner reads/writes
  fail with `403 forbidden` and never leak snapshot content.
- `contextKind` is `"patient"` (default) or `"course"`. For `"course"`, `courseId` is required and
  must reference a course belonging to the same `patientId` (`400 validation_failed` otherwise);
  for `"patient"`, `courseId` must be omitted.
- Uniqueness is scoped per context: at most one patient-context snapshot and at most one snapshot
  per `(owner, courseId)` course context exist for a patient (partial unique indexes
  `ux_workspace_snapshots_owner_patient` and `ux_workspace_snapshots_owner_course`).
  `GET /api/v1/workspaces?patientId=...` accepts optional `contextKind` and `courseId` filters.

## Idempotent retry and interrupted writes

- Optional `Idempotency-Key` (≤ 128 chars) replays a prior write **without** incrementing
  `snapshotVersion` only when the key matches and the composite fingerprint over
  `(stateSchemaVersion, contextKind, courseId, state)` matches. Reusing the key with a different
  payload or context returns `409 conflict`.
- All validation and context checks run before any write; the row update/insert is a single
  atomic `SaveChanges`. A failure before commit leaves both the previous snapshot and all clinical
  tables unchanged.

## Schema compatibility for recovery

Startup recovery (F2.5 T2.5.3) must check `stateSchemaVersion` against the server's supported
version before hydrating UI state, and must still verify referenced object/revision ownership,
freshness and caller permissions — a syntactically valid schema never implies current clinical
content or authorization.
