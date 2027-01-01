# Feature F2.5: Workspace persistence and crash recovery

**Status:** Review  
**Epic:** E2  
**Requirements:** TPS-FR-006,009-010,188  
**Architecture baseline:** v0.3, proposed

## Objective and scope

Deliver the capability **Workspace persistence and crash recovery** through the implementation tasks below, maintaining clinical safety and interoperability constraints.

## Deliverables and interfaces

- Deliverables and interface changes are detailed in the linked task files.
- Review applicable client/backend contracts IF-01–IF-16 and typed clinical data models from architecture v0.3.
- Provide versioned interfaces, tests, diagnostic events and documentation where applicable.

## Dependencies and risks

- Depends on relevant foundation, canonical clinical data model and approved clinical requirements.
- Risks: clinical data integrity, interoperability semantics, numerical reproducibility, security, and regression impacts as applicable.
- Resolve exact cross-feature blockers during refinement; record them in the status register.

## Tasks (5)

- [T2.5.1: Define workspace snapshot schema](T2.5.1-define-workspace-snapshot-schema.md) — Review (`44ace3c`, CI [53105577437](https://github.com/ssuperliang/radplan-studio/actions/runs/53105577437) success)
- [T2.5.2: Implement durable command journal](T2.5.2-implement-durable-command-journal.md) — Review (`6784c5f`, CI [53106404405](https://github.com/ssuperliang/radplan-studio/actions/runs/53106404405) success)
- [T2.5.3: Implement startup recovery](T2.5.3-implement-startup-recovery.md) — Review (`31a2e09`, CI [53106970323](https://github.com/ssuperliang/radplan-studio/actions/runs/53106970323) success)
- [T2.5.4: Handle disconnected and stale state](T2.5.4-handle-disconnected-and-stale-state.md) — Review (`3d670c5`, CI [53109171324](https://github.com/ssuperliang/radplan-studio/actions/runs/53109171324) success)
- [T2.5.5: Automate recovery fault tests](T2.5.5-automate-recovery-fault-tests.md) — Review (`0a064f4`, CI [53110041638](https://github.com/ssuperliang/radplan-studio/actions/runs/53110041638) success)

## Implementation summary (2027-01-01 — submitted for owner Review)

All five tasks implemented on `main` with one commit per task and moved to **Review** (none self-approved
to `Done`). The feature persists and recovers **user workspace state and unapproved clinical draft edits**
and enforces safe disconnected/downtime handling. It never promotes a draft to approved during recovery,
never mutates immutable approved revisions (ADR-007), never fabricates outbound delivery, and never queues
clinical writes offline for silent replay.

| Interface / surface | Contract | Guard / permission |
|---|---|---|
| `GET /api/v1/workspaces` (extended `contextKind`, `courseId`), `GET/PUT /api/v1/workspaces/{id}` | versioned UI snapshot envelope (`stateSchemaVersion = "1.0.0"`, `contextKind` `patient`/`course`, optional `courseId`; IF-15) | `patient.read` + `plan.read`, owner isolation (403 cross-owner), strong `If-Match` (`"v0"` on create; version token), `Idempotency-Key` replay |
| `POST /api/v1/workspace-commands`, `GET /api/v1/workspace-commands[/{commandId}]` | durable clinical draft command journal (`draft_create` / `draft_update`), `200` only after atomic DB commit, `isReplay = true` on idempotent replay | `plan.edit` on POST (`patient.read` + `plan.read` on GET), `Idempotency-Key` mandatory (428), `If-Match` mandatory for `draft_update` (428), lease 423, legacy 409, conflict 409 with `currentRevisionToken` |
| `POST /api/v1/workspaces/{workspaceId}/recovery` | startup recovery report (`canRestoreUi`, sanitized `restoredState`, per-reference classification, command/job reconciliation, `summaryMessage`) | `patient.read` + `plan.read`, owner isolation, fail-closed on unsupported schema or inactive patient |
| `GET /api/v1/clinical/mode`, `POST /api/v1/clinical/revisions/freshness` | effective mode (`normal` / `downtime_read_only`) and batch freshness oracle (`isSafeAsCurrent` true only for verified non-stale current approved matching revision) | `plan.read`, batch limit 200, read-only (no revision mutation) |
| Existing clinical write endpoints (`content`, `approval`, `compatibility/migration`, `edit-lease` POST) | downtime read-only guard refusal (`503`, code `clinical_downtime_read_only`, `mode`, `action` guidance, nothing queued) | `Clinical:DowntimeReadOnly` config switch or unreachable PostgreSQL (`CanConnectAsync`); audited clinical actions unchanged |

Schema version advanced from `1.13.0` (F2.4 baseline) to **1.15.0**:
- `1.14.0` (`AddWorkspaceSnapshotContextSchema`): `state_schema_version`, `context_kind`, `course_id` on
  `workspace.workspace_snapshots` plus filtered unique indexes `ux_workspace_snapshots_owner_patient` and
  `ux_workspace_snapshots_owner_course`; composite idempotency fingerprint over `{schema, context, course, state}`.
- `1.15.0` (`AddWorkspaceCommandJournal`): `workspace.command_journal` table with unique
  `ux_command_journal_owner_key` on `(owner_subject, idempotency_key)` and owner/patient/object query indexes.
- T2.5.3, T2.5.4 and T2.5.5 introduce no further migrations.

Audit trail additions (both registered in `AuditActions` and `docs/architecture/clinical-audit.md`):
`workspace.command_committed` (committed inside the command transaction via server-supplied same-context
`IAuditTrail.AppendAsync` callback — fail-closed atomic commit of draft mutation + journal row + audit event)
and `workspace.recovery_completed` (recovery outcome summary, integer/bool/string payload only).

Frontend additions:
- Workspace snapshot `recover()` integration and "Run startup recovery" button/summary in
  `WorkspaceNavigationPanel` (draft-still-draft notice, en + zh-CN).
- Offline/downtime/stale rules (`offline-state.ts`), `useClinicalFreshness` hook (mount, browser `online`/`offline`
  events and 30 s polling; 401/403 clears cached freshness evidence) and `ClinicalFreshnessBanner` mounted in
  `MultiViewWorkspaceView` for the active pinned plan revision. Approval is gated by `canPerformClinicalAction`
  (never offline, never in downtime, requires `plan.approve` from server session, verified draft/in_review target
  with matching server-verified and viewed revision tokens and no unsynced local edits).

## Feature acceptance and evidence

- All five child task documents have their acceptance criteria checked, evidence recorded and status **Review**,
  pending unified owner review and adjudication of the items below.
- OpenAPI v1 snapshot and `@radplan/contracts-client` regenerated for every API addition; contract tests assert
  new path coverage, bearer protection, `If-Match`/`Idempotency-Key` header declarations and problem responses
  (16/16 contract tests green). Client tests 22/22 green. Web vitest 99/99 green and `tsc --noEmit` clean.
- Schema artifact: [`docs/architecture/schemas/workspace-snapshot-1.0.0.schema.json`](../../../architecture/schemas/workspace-snapshot-1.0.0.schema.json)
  and [`workspace-snapshot-schema.md`](../../../architecture/workspace-snapshot-schema.md), plus
  [`clinical-downtime-and-stale-state.md`](../../../architecture/clinical-downtime-and-stale-state.md).
- Recovery fault evidence: [`F2.5-recovery-fault-report.md`](../../../verification/F2.5-recovery-fault-report.md)
  and raw measured JSONL `F2.5-recovery-fault-measurements.jsonl` — measured `rpoAcknowledgedLost = 0` and
  `uncommittedRowsLeaked = 0` in all 6 scenarios, measured reference RTO 15–782 ms, audit hash chain verified intact
  after every crash/outage scenario.
- Full regression at `0a064f4` (schema `1.15.0`): local `dotnet test RadPlanStudio.slnx -c Release` green across
  **16 .NET test projects / 585 tests, 0 failed, 0 skipped** (Persistence 205, Server 143, Recovery 6, Contract 16,
  Security 37, Architecture 12, Audit 18, etc.); `@radplan/web` vitest **99/99** + `tsc --noEmit` clean;
  `@radplan/contracts-client` **22/22** green. Per-task CI runs on `main` all green: T2.5.1 `53105577437`,
  T2.5.2 `53106404405`, T2.5.3 `53106970323`, T2.5.4 `53109171324`, T2.5.5 [`53110041638`](https://github.com/ssuperliang/radplan-studio/actions/runs/53110041638) (closure docs commit CI run recorded in `STATUS.csv` / commit history).
- Traceability: TPS-FR-006 (versioned snapshot schema + atomic persistence + snapshot restore), TPS-FR-009/010
  (draft lifecycle preserved, durable draft edit journal, stale/draft reference flags via dependency sweep and
  freshness oracle), TPS-FR-188 (safe read-only downtime on operator switch or DB outage, offline approval blocked
  at both client and server); architecture v0.3 §6/§7 (separation of authoritative clinical revisions, user
  workspace state and compute execution), IF-15 and ADR-007/ADR-008.

## Items submitted for owner adjudication

1. **Command journal and recovery scope limited to draft revisions; compute-job checkpoint/resume stays in F4.2/F4.3.**
   `draft_create` and `draft_update` are journaled and recovered; dose/beam compute execution jobs are not resumed
   by this feature. Worker death only flags orphaned outbound transfers to `NeedsReconciliation` and keeps import
   batches unpublished. *Recommended resolution:* accept this architecture §6 boundary; F4.2 compute orchestration
   consumes the journal/lease patterns later.
2. **No offline write queue: downtime/offline forbids clinical writes and approvals, with two 503 codes depending on where refusal fires.**
   Client UI blocks offline approval and never queues edits for silent later write; server refuses with 503 when
   `Clinical:DowntimeReadOnly=true` or PostgreSQL is unreachable. When the whole database is unreachable, platform
   `UserProvisioner` fails during token validation first (503 `service_unavailable`, per T1.5.5 runbook §4); when the
   request reaches `ClinicalDowntimeGuard` (operator switch or guard-level DB check) it returns 503 `clinical_downtime_read_only`
   with `action` text. *Recommended resolution:* accept both canonical 503 codes under TPS-FR-188 and document client
   handling as "503 on clinical write during degraded/downtime state = not applied, do not auto-approve on reconnect".
3. **Fault-injection fidelity and RPO/RTO evidence scope.** T2.5.5 measures RPO = 0 and reference RTO 15–782 ms using
   application-session kills (`pg_terminate_backend`), network-drop faults and database `disk_full` trigger injection.
   It does not power off a physical PostgreSQL host, run physical media destruction, or execute site-level DR failover;
   production site RTO/RPO targets and backup/restore drills remain site release gates (`operations-backup-restore.md` §5–§6).
   *Recommended resolution:* accept T2.5.5 as software fault-injection verification and keep physical DR/failover drills
   on the release-gate checklist (F5.5 / site commissioning).

Owner adjudication record: TBD (awaiting unified owner review of F2.5).

## Reviewer and approval

- Owner: TBD
- Engineering/clinical reviewers: TBD
- Approval record: TBD
