# Clinical freshness, disconnected state and safe downtime (F2.5 T2.5.4)

**Requirements:** TPS-FR-006 (workspace persistence), TPS-FR-009/010 (stale-result prevention and draft lifecycle), TPS-FR-188 (safe clinical downtime mode); TPS-FR-172 (actionable diagnostics).  
**Architecture & decisions:** Architecture v0.3 §6/§7 (authoritative clinical state vs. user workspace vs. compute state), ADR-007 (immutable clinical revisions and lineage), ADR-008 (durable operations), IF-15 (workspace snapshot boundary); builds on [operations-backup-restore.md §4](../engineering/operations-backup-restore.md) (T1.5.5 platform read-only/fail-closed semantics).

## 1. Safety invariants

1. **No cached result is silently used as current clinical result.** Cached viewport/workspace references are only usable as the current approved result when all of these hold simultaneously:
   - client connectivity is `online` (browser online and a successful server round-trip just completed),
   - effective server mode is `normal` (not downtime read-only, PostgreSQL reachable),
   - the authoritative freshness service classifies the exact pinned revision as `current_approved` with `isSafeAsCurrent = true` (revision belongs to requested object, status is `Approved`, highest approved `RevisionNo` for that object, no `ClinicalDependency` row with `Status = Stale`, and cached `revisionToken` still matches when supplied).
2. **Disconnected / unverified is never equivalent to current.** If connectivity drops, polling fails, or mode is unknown, previously verified references immediately revert to `isUsableAsCurrent = false` (labelled cached/unverified read-only) — last-known-good server state is never sufficient on its own.
3. **Access revocation purges trust.** A `401`/`403` on mode or freshness checks sets `accessRevoked = true`, clears `itemsByRevisionId` client-side and blocks cached references as current; UI instructs the user to close the view and clear local cache.
4. **Offline approval is impossible at two independent layers:**
   - Server-side (fail-closed even if a client ignores UI): `ClinicalDowntimeGuard` refuses clinical mutations with HTTP `503` and RFC 9457 `code = "clinical_downtime_read_only"` when `Clinical:DowntimeReadOnly=true` or PostgreSQL cannot be connected. Guarded endpoints: `PUT /api/v1/clinical/revisions/{id}/content`, `POST /api/v1/clinical/revisions/{id}/approval`, `POST /api/v1/clinical/revisions/{id}/compatibility/migration`, `POST /api/v1/clinical/objects/{id}/edit-lease` and `POST /api/v1/workspace-commands`.
   - Client-side: `canPerformClinicalAction` also requires online + normal mode + `plan.approve` (from server-issued `SessionInfo.permissions`), server-verified target state `draft`/`in_review`, matching `serverVerifiedRevisionToken == viewedRevisionToken` and no unsynced local edits ("never approve a different revision from the one the user sees").
5. **Approved state is immutable and downtime never queues writes.** The downtime refusal runs *before* any transaction, lease check, journal insert or audit append; nothing is buffered for silent replay. Persisted approved revisions and audit chain are untouched, and read-only access (`GET` revision, `POST` freshness, `GET /api/v1/clinical/mode`) remains available while PostgreSQL is reachable.

## 2. Server contracts

| Endpoint | Permission | Purpose |
|---|---|---|
| `GET /api/v1/clinical/mode` | `plan.read` | Effective `mode` (`normal` / `downtime_read_only`), `canApprove`, `canEditDrafts`, `canReadApproved`, `operatorDowntimeReadOnly`, `databaseReachable`, `reason`. |
| `POST /api/v1/clinical/revisions/freshness` | `plan.read` | Batch (max 200 items) verification of `{ items: [{ itemId, objectId, revisionId, expectedRevisionToken? }] }` → `checkedAt`, `mode`, `databaseReachable`, `items[]`. |

`POST /api/v1/clinical/revisions/freshness` is read-only (no audit event required; never mutates clinical rows). States returned by `ClinicalRevisionFreshnessService`:

| `state` | Meaning | `isSafeAsCurrent` |
|---|---|---|
| `object_missing` | `objectId` not in `ClinicalObjects` | `false` |
| `revision_missing` | `objectId` exists, `revisionId` not found | `false` |
| `cross_object_mismatch` | `revisionId` exists but belongs to a different `ObjectId` | `false` |
| `stale` | Dependency flag `Stale` (checked before supersession so invalidated approved revisions are called out explicitly) | `false` |
| `draft` / `in_review` | Unapproved working state (or `token_mismatch` if `expectedRevisionToken` differs) | `false` |
| `superseded` | Approved but `RevisionNo` below latest approved for the object | `false` |
| `token_mismatch` | Approved and current but caller token mismatch | `false` |
| `current_approved` | Current approved, non-stale, token matches | `true` |

## 3. Frontend state and UI

- `apps/web/src/workspace/offline-state.ts`: pure specification-tested rules (`evaluateCachedReference`, `canPerformClinicalAction`, `isRevisionFreshnessItem` runtime guard).
- `apps/web/src/workspace/useClinicalFreshness.ts`: hook refreshing on mount, `window` `online`/`offline` events and a 30 s poll; connectivity drops to `offline` synchronously on the `offline` event; network errors map to `offline`; downtime mode maps to `degraded_read_only`.
- `apps/web/src/components/ClinicalFreshnessBanner.tsx`: mounted in `MultiViewWorkspaceView` with the active tab's pinned plan revision. Shows distinct actionable notices (`clinical-offline-banner`, `clinical-downtime-banner`, `clinical-access-revoked-banner`, `clinical-unsynced-changes`) and per-reference classification labels (English + zh-CN localization). Per-reference assessments also expose the backend `diagnostic` and corrective `cacheAction` guidance.

## 4. Risk-control trace

- Patient identity: cross-object revision references (`cross_object_mismatch`) and cross-patient workspace references (T2.5.3 recovery `access_revoked`) are refused and removed rather than rendered together.
- Stale-result propagation: invalidated revisions (`stale`) are never restored or presented as current even when still marked `Approved` in the revision table (ADR-007 immutability is preserved — invalidation lives on dependencies, and the freshness oracle reads both).
- Authorization: server-side permission gates (`plan.read` on verification/mode, `plan.approve`/`plan.edit` on mutations) remain authoritative; client permission checks are UX gating only. Revocation clears cached freshness state.
- Approved clinical state integrity: downtime and staleness handling perform no `UPDATE` on approved revisions and never auto-approve recovered or cached drafts.
