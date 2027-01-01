# Clinical Audit: Tamper-Evident Trail (T1.5.3)

**Status:** Implemented by T1.5.3 (2026-12-31, in review); clinical event sources (F2–F4), retention
enforcement and WORM/external anchoring remain release gates.
**Decisions:** [ADR-009](../adr/ADR-009-structured-logs-and-clinical-audit.md) (accepted for F1.5) —
structured logs and a separate, append-only clinical audit trail.

## Purpose and boundaries

The audit trail records **who did what to which object, when, with what outcome** as
tamper-evident evidence for clinical-operations and security review (TPS-FR-113, TPS-FR-183,
TPS-FR-187). It is deliberately separate from diagnostic logs ([observability](observability.md)):

| Property | Diagnostic logs (T1.5.1) | Clinical audit trail (T1.5.3) |
|---|---|---|
| Storage | JSON console/file sinks, ephemeral | PostgreSQL `audit` schema, append-only |
| Integrity | None expected | SHA-256 hash chain + chain state, verifiable |
| Access control | Operator infrastructure | `audit.read` permission; reads self-recorded |
| Content | May reference opaque IDs | Opaque stable IDs only; payload stored as digest |

**No PHI rule:** actor is an `issuer|subject` identity pair plus role; targets are opaque stable
IDs (artifact SHA-256 digests, user IDs); payload content is never stored raw — only its canonical
SHA-256 digest. Justification text is caller-supplied, length-limited to 512 characters and never
auto-populated from patient data. Tests assert the taxonomy carries no `patient` namespace and
captured events stay free of PHI markers.

## Storage and append protocol

`audit.audit_events` (one row per event) + `audit.audit_chain_state` (one row: head digest + event
count). The events table is append-only **at the database level**: a guard trigger
(`audit_events_append_only`) rejects every UPDATE and DELETE; the application exposes no mutation
path. Ordering uses a database identity column (`sequence`), allocated inside the append
transaction.

Append protocol (`AuditTrail.AppendAsync`, single transaction):

1. **Serialize writers** — `pg_advisory_xact_lock(7000000000001)` so concurrent appends chain onto
   exactly one head digest (the chain stays linear, no branches).
2. **Read head** — `event_digest` of the last event (null on an empty trail).
3. **Compute digests** — `payloadDigest = SHA-256(canonical JSON of the payload)`;
   `eventDigest = SHA-256(canonical JSON of the event fields with the previous digest bound in)`.
4. **Insert** (identity allocates `sequence`) and update the chain state (`head_digest`,
   `event_count + 1`) in the same transaction.
5. **Commit.** Any failure leaves the chain intact; the caller's operation is aborted (fail
   closed).

Timestamps are normalized to UTC microsecond precision before hashing, matching PostgreSQL
`timestamptz` storage exactly, so recomputation sees the stored value bit-for-bit.

### Canonical JSON and digest fields

Canonical JSON: object keys sorted with **ordinal** comparison, no whitespace, standard JSON string
escaping (the .NET `Utf8JsonWriter` default, including `+` → `\u002B`), integral numbers only —
floating-point values are rejected so serialization is deterministic. The same convention is used
by the F1.4.5 controlled-promotion ledger.

Event digest fields (`AuditChain.DigestFields`, documented contract):

```json
{"action","actor_identity","actor_role","correlation_id","event_id","justification","outcome",
 "payload_digest","previous_event_digest","target_object_id","target_revision","timestamp","trace_id"}
```

`sequence` is deliberately excluded (the identity column cannot be updated — the guard trigger
enforces it — and the chain state binds ordering); `previous_event_digest` binds the chain, so
editing any historical event **even with a recomputed own digest** breaks verification at the
successor.

### Event taxonomy (T1.5.3 platform/security events)

| Action slug | Emitted by |
|---|---|
| `auth.challenge_failed` | JWT bearer `OnChallenge` (best-effort: the deny decision must always reach the caller; audit-store degradation is logged, and the readiness check keeps the gap observable) |
| `auth.forbidden` | JWT bearer `OnForbidden` (same best-effort semantics) |
| `user.provisioned` | `UserProvisioner` first JIT provisioning (fail closed: append failure aborts the request) |
| `user.updated` | `UserProvisioner` identity/role refresh (fail closed) |
| `artifact.published` | `ArtifactService.PublishAsync` (fail closed) |
| `artifact.quarantined` | `ArtifactService` integrity-failure quarantine (fail closed) |
| `audit.read` | `GET /api/v1/audit/events` (self-recording; fail closed — an unrecorded read never returns trail data) |
| `audit.verify` | `GET /api/v1/audit/verify` (self-recording) |
| `system.configuration_applied` | Host startup fingerprint (environment, service version, expected schema version — no secret values) |
| `diagnostics.read` | `GET /api/v1/diagnostics/operations` (self-recording) |
| `clinical.revision_content_updated` | `PUT /api/v1/clinical/revisions/{id}/content` success (F2.1 T2.1.5; target is the opaque revision id + new token) |
| `clinical.revision_conflict_denied` | Optimistic-concurrency refusal on the same endpoint: If-Match token mismatch, 409 (no mutation happened) |
| `clinical.revision_approved` | `POST /api/v1/clinical/revisions/{id}/approval` success, with the downstream invalidation counts in the payload (F2.1 T2.1.5) |
| `clinical.edit_lease_acquired` | Edit-lease acquisition/renewal success (`POST .../edit-lease`, `POST .../edit-leases/{id}/renewal`) |
| `clinical.edit_lease_released` | Edit-lease release success (`DELETE /api/v1/clinical/edit-leases/{id}`) |
| `clinical.edit_lease_denied` | Write/acquisition refused because another actor holds an unexpired lease, 423 (no mutation happened) |
| `clinical.plan_migration_recorded` | Historical plan revision migrated into a new draft revision (`POST .../compatibility/migration`, F2.1 T2.1.6; payload carries source revision, unsupported-feature count and idempotent-replay flag) |
| `clinical.stale_state_reconciled` | Admin-triggered stale-state reconcile sweep (`POST /api/v1/diagnostics/operations/stale-reconcile`, F2.1 review F7; payload carries `newly_stale`, `restored_current`, `waves` counters — opaque, no clinical content) |
| `import.staged` | DICOM instances staged into an import batch (`POST /api/v1/import/staging`, F2.2 T2.2.4; payload carries `staged`/`duplicates_absorbed`/`collisions` counts and the source kind — never any identifier) |
| `import.resolution_run` | Identity matching + reference resolution ran for an import batch (`POST .../batches/{id}/resolution`; payload carries the resolved count and the batch status) |
| `import.published` | Staged import batch published into the canonical graph atomically (`POST .../batches/{id}/publish`; payload carries the object count, the idempotent-replay flag and the key-presence flag) |
| `workspace.command_committed` | Durable workspace edit command committed together with its journal row (`POST /api/v1/workspace-commands`, F2.5 T2.5.2; target is the opaque object id + resulting revision token, payload carries `command_kind`/`revision_no`/`replay` only) |
| `workspace.recovery_completed` | Workspace startup recovery completed reconciliation (`POST /api/v1/workspaces/{workspaceId}/recovery`, F2.5 T2.5.3; payload carries reference/job/reconciliation counters only — opaque, no PHI) |
| `import.publish_refused` | Publish refused because flagged instances remain non-releasable, 409 (red line; no mutation happened; payload carries the refusal count) |

New event sources add slugs to `AuditActions` and a row to this table; `AppendAsync` rejects
unknown slugs (fail closed). Configuration/capability changes are deployment-controlled: the
effective configuration is fingerprinted at startup and change evidence flows from the F1.4.5
promotion ledger (below).

## Verification and tamper detection

`AuditTrail.VerifyAsync` (read-only) recomputes every digest from the stored columns and reports:

- **Own-digest mismatch** at sequence *n* — the row was altered after append (any column covered by
  the digest, including `previous_event_digest`).
- **Chain break** at sequence *n* — the event's `previous_event_digest` does not match the digest
  of the preceding stored event (row deleted, reordered or a foreign row inserted).
- **Chain-state mismatch** — stored `event_count`/`head_digest` disagree with the trail, which
  detects deletion of any row **including the head** (a pure chain re-walk cannot see a truncated
  tail). The state table is intentionally mutable; consistent tampering with both tables is
  detectable only by external anchoring, which remains an explicit release gate.

The report names the **first broken sequence** with an actionable reason; a tamper signal must be
escalated, never retried or silenced. Verification is O(n) over the full trail today; streamed/
chunked verification and periodic verification jobs are follow-up operational work.

## Access control and API

| Endpoint | Permission | Behavior |
|---|---|---|
| `GET /api/v1/audit/events?limit=&cursor=` | `audit.read` | Paged, forward-only opaque cursor (base64url of the last sequence); unknown/expired cursors restart from the beginning rather than returning an empty page. The read is self-recorded (payload carries pagination shape only, never event content). |
| `GET /api/v1/audit/verify` | `audit.read` | Runs chain verification and returns the report; the verification is self-recorded. |

Fail closed: a missing/incompatible audit schema fails the `audit` readiness check (traffic gate)
and every `AppendAsync`/`VerifyAsync`/`ListAsync` throws `AuditTrailUnavailableException` with an
actionable message — audit endpoints surface problems, never an empty trail.

## Retention

`Audit:RetentionDays` (default 3650) documents the retention policy and validates at startup, but
**enforcement is an operations task**: the application never deletes audit rows (append-only by
trigger). Retention jobs, archival and WORM/external hash anchoring are release gates (F5).

## Promotion-ledger ingestion mapping (F1.4.5 → audit)

The controlled-deployment ledger (`deployment/release/promote.mjs`, `promotion-record.json`) is
append-only and hash-chained with the same canonical-JSON SHA-256 convention. Ingestion into the
clinical audit trail maps one ledger record to one audit event per deployment stage:

| Ledger record | Audit event |
|---|---|
| `verified` / `approved` / `site_qualified` / `activated` / `rejected` / `rolled_back` | `AuditEventDraft { action: "release.stage_transition" (future slug), actorIdentity: record.actor.identity, targetObjectId: promotionId, targetRevision: manifestSha256, payload: { stage, fromState, evidence.reference } }` |

The ingestion job is future work (F5 operations); the mapping is fixed here so both formats stay
compatible. The shared canonical form is exercised by `RadPlan.Audit.Tests` and the promotion
ledger tests.

## F2–F4 event sources (not implemented here)

Plan edits, structure modifications, dose computations, approvals and exports will append through
`IAuditTrail.AppendAsync` transactionally with the clinical operation (same-context insert or
post-commit append with fail-closed semantics). No audit code changes are expected beyond new
taxonomy slugs and call sites.

## Explicit release gates not claimed here

- WORM storage / external hash anchoring of the chain head.
- Retention enforcement and archival jobs.
- Clinical workflow event sources (F2–F4) and grant-administration UX.
- Audit UI/dashboards (T1.5.4 covers operational dashboards only).
- Periodic automated verification and alerting on tamper signals.

## Tests and evidence

- `tests/unit/RadPlan.Audit.Tests` (18 tests): canonical JSON oracle (ordinal sort, nested
  objects/arrays, integral-number rejection) with independent SHA-256 recomputation; digest chain
  binds previous digest and is tamper-sensitive; documented-field independent recomputation;
  UTC-microsecond timestamp form; taxonomy accepts known slugs and rejects unknown/`patient`
  slugs; options validation negatives.
- `tests/integration/RadPlan.Server.Tests/Audit/AuditTrailIntegrationTests.cs` (10 tests, PostgreSQL):
  append → verify clean with digest-shaped stored columns; tamper matrix (outcome edit → exact
  broken sequence; digest edit; linkage edit; middle-row deletion → `Chain break`; head deletion →
  state mismatch; foreign-row insert → detected); append-only trigger rejects UPDATE/DELETE; 8
  concurrent appends stay sequential (1..8) and verifiable; invalid drafts fail closed with
  actionable messages; missing schema fails closed for append/verify/list; endpoint permission
  enforcement (401/403/200) with `audit.read`; audit reads self-recorded and verification reports
  clean over HTTP.
- Local verification (2026-12-31): full gate run passes with `RADPLAN_TEST_POSTGRES` — .NET 224
  tests (including 28 new audit tests), workspace 131 tests; OpenAPI snapshot and TypeScript
  client regenerated (`@radplan/contracts-client` 22 tests).
