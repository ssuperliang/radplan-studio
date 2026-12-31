# Backup, restore and safe reactivation runbook

**Status:** Implemented by [T1.5.5](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.5-observability-audit-and-operations/T1.5.5-implement-backup-restore-drills.md) (2026-12-31), in review.  
**Requirements:** TPS-FR-167 (verified backup/restore of approved data and audit history before clinical activation) and TPS-FR-188 (safe read-only downtime); [ADR-009](../adr/ADR-009-structured-logs-and-clinical-audit.md).  
**Related:** [persistence](../architecture/persistence.md), [artifacts](../architecture/artifacts.md), [clinical audit](../architecture/clinical-audit.md), [observability](../architecture/observability.md), [controlled deployment](controlled-deployment.md).

This runbook defines the backup bundle contract, the consistent restore-point procedure, restore verification, the safe-reactivation gate and the downtime semantics a site must follow. The repository ships the manifest builder and restore verifier; **the actual `pg_dump`, storage snapshot and off-site copy run on site infrastructure with credentials injected there** and are never run by CI or stored in this repository.

## 1. Bundle contract (`schemaVersion: 1`)

A backup bundle is a directory containing a `backup-manifest.json` and the members it describes:

| Field | Meaning |
|---|---|
| `schemaVersion` | `1` — the manifest contract version; a verifier rejects unknown versions. |
| `application` | Always `"radplan"`. |
| `generatedAt` | ISO-8601 timestamp when the manifest was built. |
| `toolVersions` | Builder version (`backupBundle`) and Node runtime version (`node`). |
| `restorePoint` | `timestamp` (the consistent restore point), `sourceSystem` (non-identifying site label, e.g. `radplan-site-primary`) and `description` (must not contain secret-like material). |
| `members.databaseDump` | `path`, `size`, `sha256` of the application-schema PostgreSQL dump (`pg_dump` output covering everything except the `audit` schema). |
| `members.auditSchema` | `path`, `size`, `sha256` of the `audit` schema dump **plus** `chainHeadDigest` — the audit chain head digest at the restore point (`audit.audit_chain_state.head_digest` for `id = 'audit-chain'`). **Mandatory:** a manifest without audit coverage is rejected. |
| `members.artifactStore` | `path` (snapshot directory), `files[]` (`path`, `size`, `sha256` for every stored artifact) and `fileCount` (must equal `files.length`). |
| `members.configuration` | `path`, `size`, `sha256` and `secretReferencesOnly: true`. The snapshot must contain **secret references only**; secret-like keys fail the build. |
| `reactivationGate` | `state: "pending"` with `confirmedBy: null`, `confirmedAt: null`; or `state: "confirmed"` with the operator identity and ISO-8601 confirmation timestamp. |
| `manifestDigest` | Lowercase hex SHA-256 of the canonical JSON of the manifest **without** `manifestDigest` (ordinal-sorted keys, no whitespace — same convention as the release/promotion tooling). |

Invariants enforced by the tooling:

- `databaseDump`, `auditSchema`, `artifactStore` and `configuration` are all required; `artifactStore.files` and artifact snapshots must be non-empty.
- All member paths are bundle-relative with no `..` traversal; artifact files are snapshot-relative without traversal.
- Secret-like keys fail closed unless the key carries a reference suffix (`...Reference`, `...Ref`, `...Name`, `...Path`, `...Uri`, `...Provider`); secret-like words in `description` fail closed.
- The `manifestDigest` is an integrity checksum over the manifest payload, not a digital signature: it detects edits and inconsistent bundles. Authenticity of the bundle storage (access control, encrypted at-rest/off-site copies, optional detached signing with `deployment/release/sign-file.mjs`) is a site-operations control recorded as a release gate.
- Neither the manifest nor the tooling stores PHI or credentials.

## 2. Building a consistent restore point

Choose a maintenance window. The goal is **one** restore point across PostgreSQL, artifacts and configuration:

1. **Quiesce clinical writes.** Put the application into maintenance/read-only mode at the site's entry point (load balancer, ingress or service stop). Confirm no plan creation, release or promotion is in progress. Do not rely on deleting data to repair a restore point.
2. **Record the restore point timestamp** (`--timestamp`) and the source system label (`--source-system`). Never put patient identifiers, site hostnames with credentials or secrets in the label/description.
3. **Dump PostgreSQL** into the bundle directory. Run `pg_dump` against a read-only snapshot/transaction (e.g. `pg_dump --serializable-deferrable` or a quiesced database) so application and audit tables are from the same point:
   - application dump: `pg_dump --schema=platform --schema=public ...` plus any module schemas excluding `audit` → `database-dump.sql`;
   - audit dump: `pg_dump --schema=audit ...` → `audit-schema-dump.sql` — **must include data**, i.e. the `audit.audit_chain_state` row (plain SQL, not `-Fc` custom format): the manifest builder cross-checks the chain head against the digest parsed from this dump and fails closed when the row is missing;
   - exact schema lists follow the deployed `SchemaCatalog` version; the bundle requires the `audit` schema to exist (T1.5.3, schema ≥ `1.4.0`).
4. **Read the audit chain head** at the restore point:
   ```sql
   SELECT head_digest FROM audit.audit_chain_state WHERE id = 'audit-chain';
   ```
   Record the 64-hex digest as `--audit-chain-head` (optional since the review fix: when omitted, the builder derives it from the audit dump; when declared, it is cross-checked against the dump and a mismatch fails the build). If there is no chain state (no audit events yet), the deployment is not eligible for a clinical backup — investigate before proceeding.
5. **Snapshot the artifact store** to a bundle directory (e.g. filesystem copy or object-store sync) preserving the content-addressed relative paths; the snapshot must contain every published artifact and no quarantine leftovers. Do not modify snapshot bytes after the manifest is built.
6. **Snapshot configuration** with secret references only, e.g. `EncryptionMasterKeyReference: "file:secrets/encryption.key"`, `ConnectionStringReference: "file:secrets/db.url"`. **Never** include resolved keys, connection strings, tokens or passwords; the builder fails closed if secret-like keys are found.
7. **Build the manifest** (atomic write; prints the digest, artifact count and pending gate):
   ```bash
   node deployment/operations/backup-bundle.mjs \
     --bundle-dir /backup/radplan-2026-12-31 \
     --database-dump /backup/radplan-2026-12-31/database-dump.sql \
     --audit-dump /backup/radplan-2026-12-31/audit-schema-dump.sql \
     --audit-chain-head <64-hex-chain-head-digest> \
     --artifact-root /backup/radplan-2026-12-31/artifact-store \
     --config /backup/radplan-2026-12-31/configuration.json \
     --source-system radplan-site-primary \
     --timestamp 2026-12-31T00:00:00.000Z \
     --description "pre-upgrade clinical restore point" \
     --output /backup/radplan-2026-12-31/backup-manifest.json
   ```
8. **Copy the bundle off-site** using the site's backup infrastructure and encryption policy (encrypted, access-controlled, replicated per site policy). The manifest remains `pending` until a restore drill confirms reactivation.
9. **Lift the maintenance/read-only mode** only after the dump and manifest are verified as written (the production system was never modified by the backup).

The artefact-store directory is optional in the CLI only if you pass an existing directory; an empty snapshot or missing member fails. The CLI never contacts PostgreSQL or storage.

## 3. Verify and restore

1. **Stage the bundle** on the recovery host in a clean directory.
2. **Verify before restoring** (`verify-restore.mjs` is read-only; exit code 1 and actionable per-member problems on any failure):
   ```bash
   node deployment/operations/verify-restore.mjs \
     --manifest /backup/radplan-2026-12-31/backup-manifest.json \
     --bundle-dir /backup/radplan-2026-12-31 \
     --report /backup/radplan-2026-12-31/verify-report.json
   ```
   Verification checks: manifest structure and mandatory audit member; manifest digest re-computation; existence, size and SHA-256 of every file member; artifact snapshot coverage (missing files, size/SHA-256 mismatches **and extra files not listed in the manifest**); audit chain head digest format. The verdict/report is written atomically — an interrupted run leaves either the previous report or no report, never a partial file.
3. **Restore into a recovery instance** (maintenance mode; no clinical traffic):
   - create a fresh database from a verified empty PostgreSQL instance compatible with the deployment version;
   - restore `database-dump.sql`, then `audit-schema-dump.sql` (the `audit` guard trigger and chain-state row come from the audit dump; do not re-run application migrations over restored tables unless the deployment procedure explicitly requires it — record any migration step in the drill record);
   - restore `artifact-store/` to the artifact store root with original relative paths and permissions;
   - apply the configuration snapshot with secret **references** resolved by the site secret provider (never copy resolved secrets into the bundle).
4. **Read-only checks before reactivation** — all must pass:
   - `GET /health/ready` returns healthy with every `ready`-tagged check (including `postgresql` and `audit-schema`) passing;
   - `GET /api/v1/system/schema` reports the deployed schema version compatible (no pending/incompatible migration);
   - `GET /api/v1/audit/verify` (permission `audit.read`) reports `verified: true`, `eventCount` consistent with the restore point and `firstBrokenSequence: null`; a chain break blocks reactivation and must be investigated (the backup bundle must be quarantined and an earlier restore point selected);
   - the artifact service confirms the snapped artifacts verify as published and no file is quarantined;
   - authenticated read-only access works (e.g. a permitted user can read capabilities/session with no write).
5. **Record the safe-reactivation decision explicitly.** Only after every check passes:
   ```bash
   node deployment/operations/verify-restore.mjs \
     --manifest /backup/radplan-2026-12-31/backup-manifest.json \
     --bundle-dir /backup/radplan-2026-12-31 \
     --confirm-safe-reactivation \
     --operator "<operator identity>" \
     --confirmed-at 2026-12-31T01:00:00.000Z \
     --report /backup/radplan-2026-12-31/reactivation-report.json
   ```
   The CLI re-runs full verification first; it refuses to confirm a failed bundle, refuses an empty operator, refuses an `--output` that targets the pending manifest path, and refuses to re-confirm an already-confirmed manifest (one recorded decision). On success it writes the confirmed manifest to a **new** file — `<manifest>.confirmed.json` by default, or `--output <path>` — leaving the original pending manifest untouched, so the pre-reactivation digest stays on record as evidence; the confirmed file carries `reactivationGate.state = "confirmed"`, `confirmedBy`/`confirmedAt` and a recomputed `manifestDigest`. Do not hand-edit gate fields — an edited manifest fails digest verification unless rebuilt, so record the confirmation through the CLI.
6. **Lift maintenance mode** only with the confirmed manifest linked in the restore record; resume clinical operations and monitor readiness/metrics.

## 4. Read-only downtime semantics (TPS-FR-188)

When PostgreSQL (or the audit schema) is unavailable, the platform degrades **read-only/fail-closed**, not into an offline write mode:

- `/health/ready` reports unhealthy/degraded for the `postgresql` and `audit-schema` checks; the diagnostics endpoint reports the failing check and reason (`observability.md`).
- Endpoints that need persistence fail with ProblemDetails `503`/`500` error taxonomy; writes are **never** queued, buffered or silently accepted without the database. In particular, **no plan creation, approval, release or promotion is possible in degraded mode** — those workflows depend on persistence and audit append (F2+ clinical flows enforce the same rule).
- Authenticated read access continues only where the requested data is available (e.g. capability/configuration reads, cached static client assets). A site may serve a separate read-only replica/reporting copy under its own procedure, clearly labelled, never as the clinical system of record.
- Operators follow §2–§3 to restore from a verified bundle; until the reactivation gate is confirmed, the restored instance is not clinical-ready.
- The current host has **no offline clinical fallback UI**; clinical downtime workflows are owned by F2+ and remain a release gate. T1.5.5 delivers the platform write-refusal/readiness semantics, the restore/verification tooling and this procedure.

## 5. Drill schedule and evidence template

Drills are **site operations** activities. Minimum schedule (starting point, site policy may require more):

| Drill | Frequency | Scope |
|---|---|---|
| Manifest build + verification | Weekly, automated on backup infrastructure | Build over real dumps/snapshots, verify, store report; alert on verification failure (T1.5.4 rules). |
| Full restore drill (isolated recovery host) | Quarterly, or after any schema/upgrade change | §2–§3 end-to-end on a copy of the latest bundle; confirm audit chain and artifact coverage; record gate confirmation. |
| Off-site / disaster recovery drill | Annually, per site DR plan | Restore from off-site copy; measure RTO/RPO against the site's approved targets (site-defined; not set by the repository). |

**Drill record template** (store with the bundle/report, redacted of PHI/secrets):

```text
Drill ID:                 DR-<site>-<yyyy-mm-dd>-<n>
Restore point / manifest: <path + manifestDigest (pending → confirmed)>
Source system:            <non-identifying label>
Operators:                <names/roles, at least one independent verifier>
Start / end (UTC):        <ISO-8601> / <ISO-8601>   Duration: <hh:mm>
Bundle verification:      pass | fail (attach verify-report.json)
Restored components:      PostgreSQL application schema [ ], audit schema [ ], artifact store [ ], configuration [ ]
Readiness/schema checks:  /health/ready OK [ ], /api/v1/system/schema OK [ ] (schema version: ____)
Audit chain verification: /api/v1/audit/verify verified=true [ ], eventCount: ____, chain head: ____
Reactivation gate:        pending at start [ ] → confirmed by ____ at ____ (attach reactivation-report.json)
Issues / deviations:      <list; link incident/ticket>
Evidence links:           <report paths, redacted log excerpts, screenshots>
Follow-up actions:        <owner + due date>
```

The automated Node tests (`tools/ci/tests/backup-restore.test.mjs`) serve as the **tool-level drill** in CI: deterministic manifest build, independent SHA-256 recomputation, negative matrix (missing/tampered/size/extra/forged digest), mandatory audit coverage, secret fail-closed, gate state machine and atomic interrupted write.

## 6. Release gates (not claimed by T1.5.5)

- Real site backup infrastructure: scheduled `pg_dump`, storage snapshotting, encrypted off-site replication and retention/rotation policy.
- Disaster-recovery drills on production-scale data and verification of RTO/RPO against site-approved targets.
- Bundle authenticity/signing policy and key management for manifests beyond the integrity checksum.
- WORM/external anchoring of audit chain head digests for tamper evidence independent of site storage.
- Clinical downtime mode UX and fallback workflows (F2+); this task delivers platform read-only/fail-closed semantics only.

## 7. Tests and evidence

- `tools/ci/tests/backup-restore.test.mjs` — 9 tests: canonical JSON/manifest digest; schema validator negatives (including audit-less bundle and gate state rules); deterministic build over a synthetic bundle; fail-closed bad chain digest, secret configuration and secret description; clean restore verification + checklist; missing/tampered/size/extra/artifact-directory/forged-digest detection; pending gate + explicit operator/timestamp confirmation + re-confirmation refusal + tampered bundle CLI exit 1; atomic interrupted write leaves no partial verdict or staging file; both CLIs end-to-end via `spawnSync`.
- Implementation: `deployment/operations/backup-manifest-contract.mjs`, `operations-io.mjs`, `backup-bundle.mjs`, `verify-restore.mjs`.
