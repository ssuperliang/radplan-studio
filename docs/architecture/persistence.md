# Persistence Foundation

**Status:** Implemented by [T1.3.1](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.3-persistence-identity-and-security/T1.3.1-provision-postgresql-and-migrations.md) (2026-12-31); extended by [T1.3.2](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.3-persistence-identity-and-security/T1.3.2-implement-immutable-artifact-store.md) (artifact metadata), [T1.3.3](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.3-persistence-identity-and-security/T1.3.3-integrate-enterprise-authentication.md) (user accounts/roles) and [T1.3.4](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.3-persistence-identity-and-security/T1.3.4-enforce-contextual-authorization.md) (scoped permission grants), all in review.  
**Sources:** Architecture v0.3 §5, §6, §11, §18–19; AR-004; TPS-FR-163/164/183/184/185.  
**Implementation:** [src/BuildingBlocks/RadPlan.Persistence](../../src/BuildingBlocks/RadPlan.Persistence) and [RadPlanDbContext](../../src/BuildingBlocks/RadPlan.Persistence/RadPlanDbContext.cs).  
**Contracts:** [ModuleSchemas](../../src/Contracts/RadPlan.Contracts/Persistence/ModuleSchemas.cs), [SchemaStatus](../../src/Contracts/RadPlan.Contracts/Persistence/SchemaStatus.cs).

## Purpose

PostgreSQL is the authoritative store for transactional clinical metadata, revisions and job state; large immutable artifacts live in object storage (T1.3.2). This foundation owns the **schema contract** and the safe way to change it:

- one PostgreSQL database;
- nine schemas — `platform` plus the eight module schemas (`patient`, `imaging`, `structures`, `planning`, `dose`, `approval`, `interoperability`, `workspace`) — provisioned by the initial EF Core migration, plus the `audit` schema (T1.5.3) provisioned by its own migration;
- platform tables in `platform`; clinical tables are added only by the feature that owns them (F2.1/F2.5 onward) via additive migrations;
- EF Core/Npgsql migrations with an application-level schema version table and fail-closed compatibility checks.

Modules never read or write another module's schema directly (architecture §2.1, rule 3 of [module boundaries](module-boundaries.md)). Cross-module reads go through contracts and explicit jobs.

## Schema and versioning

- `platform.schema_versions` records, per schema, the semantic schema version, the EF Core migration that produced it and the UTC timestamp. Rows are written by `DatabaseSchemaService` after a successful migrate/rollback, never by application requests.
- Schema `1.1.0` (`AddArtifactMetadata`, T1.3.2) adds `platform.artifacts` for immutable blob metadata.
- Schema `1.2.0` (`AddUsersAndRoles`, T1.3.3) adds `platform.users` (unique `(issuer, subject)`, display name, `is_active`, timestamps) and `platform.user_roles` (composite key `(user_id, role)`), backing JIT user provisioning for authentication; see [security](security.md).
- Schema `1.3.0` (`AddUserScopes`, T1.3.4) adds `platform.user_scopes` (PK `(user_id, scope_type, scope_id, permission)`, index `(user_id, permission)`, cascade FK to `platform.users`) for additive site/patient/course-scoped permission grants; see [authorization](authorization.md).
- Schema `1.4.0` (`AddAuditEvents`, T1.5.3) adds the `audit` schema: `audit.audit_events` (append-only hash-chained audit trail with a guard trigger rejecting UPDATE/DELETE) and `audit.audit_chain_state` (one-row head digest + event count making head deletion detectable); see [clinical audit](clinical-audit.md).
- Schema `1.5.0` (`AddPatientIdentityAndCourses`, F2.1 T2.1.1) adds the first clinical tables: `patient.patients` (canonical root identity), `patient.patient_identifiers` (unique `(issuer, identifier)` binding), `patient.patient_identity_conflicts` (explicit reconciliation decisions — ambiguous identity is never merged silently), `patient.courses`, plus `imaging.studies`/`imaging.series` anchors. The canonical clinical graph core (objects, references, revisions, dependencies) also lives in the `patient` schema (entry review F2.1 decision D1); cross-schema references are internal UUIDs validated by services, never database foreign keys.
- Schema `1.6.0` (`AddClinicalObjectGraph`, F2.1 T2.1.2) adds `patient.clinical_objects` (canonical object registry: internal UUID keys, kind, external DICOM UID as a typed attribute with a per-kind partial unique index) and `patient.object_references` (typed many-to-many reference graph with a closed relation compatibility matrix and explicit validation state); see ADR-013.
- Schema `1.7.0` (`AddClinicalRevisions`, F2.1 T2.1.3) adds `patient.object_revisions` (immutable content revisions: draft → in_review → approved lifecycle, SHA-256 content hash, provenance manifest hash, stable revision token, idempotency keys) with a guard trigger rejecting UPDATE/DELETE on approved rows, and `patient.revision_provenance` (append-only typed provenance manifest guarded by its own trigger); see ADR-007.
- Schema `1.8.0` (`AddRevisionDependencies`, F2.1 T2.1.4) adds `patient.object_dependencies` (typed dependency edges pinning results to exact approved upstream revisions with the expected content hash; stale flags and invalidation provenance live here, never on immutable revision rows). Invalidation is computed by a pure rule engine and applied idempotently; a reconcile sweep repairs partially propagated state; see ADR-007. The sweep is exposed to operators as the admin-gated `POST /api/v1/diagnostics/operations/stale-reconcile` (audited, idempotent, no schema change) for recovery after an interrupted propagation.
- Schema `1.9.0` (`AddClinicalEditLeases`, F2.1 T2.1.5) adds `patient.object_edit_leases` (renewable edit leases: one row per clinical object enforced by a unique index, holder identity, absolute expiry, renewal counter). Leases expire lazily — acquisition, renewal and write-side checks compare the stored expiry with the current instant; there is no background sweeper. The lease is an advisory edit-session lock; the revision token (`object_revisions.revision_token`) remains the authoritative optimistic-concurrency guard (ETag/If-Match), so two editors can never silently overwrite the same revision; see ADR-007.
- Historical plan compatibility (F2.1 T2.1.6) needs no new schema: the plan content schema version marker and the unsupported-feature report live as **typed provenance entries** on `patient.revision_provenance` (`SchemaVersion` — external reference holds the schema version, e.g. `2.0.0`; `UnsupportedFeature` — external reference holds the feature code, the detail holds the explanation). Provenance is append-only and covered by the manifest hash, so a compatibility report can never be rewritten away. A revision **without** a current `SchemaVersion` marker is treated as historical: read-only, never edited in place — editing goes through the migration adapter, which copies the legacy revision into a new draft of the same object and records the source, the target marker and every unsupported feature in the new revision's manifest. A revision whose manifest still reports `UnsupportedFeature` entries is refused at approval. See `HistoricalPlanRules`/`PlanCompatibilityService`.
- Schema `1.10.0` (`AddImportStaging`, F2.2 T2.2.4) adds `imaging.import_batches` (staged import batches: source kind/label, batch status, publish idempotency key) and `imaging.staged_instances` (quarantined DICOM instances: DICOM UIDs, minimal PHI columns kept until publish, checksums, per-instance object state, matched patient reference, parsed reference list and diagnostics). PHI never leaves the staging tables in logs; publish happens in one transaction into the canonical graph and marks rows published. See `ImportStagingRules`/`ImportStagingService`/`ImportPublishService`.
- Rolling back to an earlier migration removes only the tables introduced after it (`RollbackToAsync("0")` drops all schemas); the version row records the target migration's version.
- `SchemaCatalog` (server code) holds the expected `CurrentVersion`, the `MinimumSupportedVersion` and the migration-to-version mapping. Bump them in the same commit as a migration.
- EF Core's own migration history table tracks applied migrations and is used for pending/unknown detection. Do not edit or delete history rows manually.

### Compatibility rules

`GET /api/v1/system/schema` returns `SchemaStatus`; the `postgresql` readiness check uses the same evaluation:

| Condition | Result |
|---|---|
| `Persistence:ConnectionString` empty | `configured=false`, endpoint 200; readiness stays healthy with "check skipped" (contract-only hosts/tests) |
| PostgreSQL unreachable | `reachable=false`, `compatible=false`, actionable detail; readiness `Unhealthy` |
| Migrations pending (database older than server) | `compatible=false`, `pendingMigrations` listed; readiness `Unhealthy` |
| Migrations applied that this server does not know (database newer than server) | `compatible=false`, `unknownMigrations` listed; readiness `Unhealthy` |
| `platform.schema_versions` version ≠ `CurrentVersion` or below `MinimumSupportedVersion` | `compatible=false` with explicit version detail |

A deployment never silently serves traffic against an incompatible schema: readiness fails and the operator must deploy the matching build or apply/roll the schema.

## Migrations and rehearsed rollback

`DatabaseSchemaService` (`src/BuildingBlocks/RadPlan.Persistence`) exposes:

- `GetStatusAsync` — read-only status/health evaluation;
- `ApplyMigrationsAsync` — applies pending migrations and records versions;
- `RollbackToAsync(targetMigration | "0")` — migrates down to a known, already-applied earlier migration or `"0"` (removes all migrations and schemas). Unknown targets, unapplied targets and already-at-target requests fail with actionable messages.

The initial migration creates `platform` and the eight module schemas and **drops them in reverse order** on rollback. The integration test suite rehearses `apply → rollback to 0 → re-apply` against a real PostgreSQL database and verifies the schemas and version rows.

### Running against PostgreSQL

Local development and CI use PostgreSQL 16. Start a disposable container and point tests at the **server** (the test helper creates and drops an isolated database per test):

```bash
docker run -d --name radplan-test-pg \
  -e POSTGRES_USER=radplan -e POSTGRES_PASSWORD=radplan -e POSTGRES_DB=radplan_test \
  -p 5432:5432 postgres:16-alpine

export RADPLAN_TEST_POSTGRES="Host=localhost;Port=5432;Database=radplan_test;Username=radplan;Password=radplan"
dotnet test tests/integration/RadPlan.Persistence.Tests/RadPlan.Persistence.Tests.csproj -c Release
```

Without `RADPLAN_TEST_POSTGRES`, PostgreSQL integration tests return early so `dotnet test` still works on a workstation without a database; CI (`.github/workflows/ci.yml`) always starts a PostgreSQL service and sets the variable so the tests run on every push.

### Configuring the server

`Persistence` section (`PersistenceOptions`):

| Key | Default | Notes |
|---|---|---|
| `Persistence:ConnectionString` | empty | PostgreSQL connection string. Empty = persistence disabled (contract-only host/dev). Deployments must set it (environment variable `Persistence__ConnectionString` or secret mount). |
| `Persistence:ApplyMigrationsOnStartup` | `false` | Off by default: schema changes are controlled operations. When enabled the connection string must use `Pooling=false`. |
| `Persistence:CommandTimeoutSeconds` | `30` | 1–300; applies to migrations and queries. |

Validation runs at startup (`ValidateOnStart`): an invalid connection string or out-of-range timeout fails the boot with an actionable message. Migration application is an explicit operation (`ApplyMigrationsAsync`) or a controlled deployment step; not an implicit request-time action.

## Backup and restore

PostgreSQL is backed up as part of the [backup/restore runbook](../engineering/operations-backup-restore.md) (T1.5.5): the application-schema dump and the `audit` schema dump are bundled separately with one consistent restore point, the audit chain head digest (`audit.audit_chain_state.head_digest`) is recorded in the manifest, and restore verification checks every member's SHA-256 before the safe-reactivation gate can be confirmed. When PostgreSQL is unavailable the `postgresql` readiness check fails and the server refuses writes by design (TPS-FR-188); see the runbook for downtime semantics.

## Testing

- Unit/validation tests in [RadPlan.Persistence.Tests](../../tests/integration/RadPlan.Persistence.Tests/DatabaseSchemaServiceTests.cs) cover unconfigured status, migration apply, schema/version rows, rollback-to-zero and re-apply, rollback to the initial migration restoring `1.0.0` and removing later tables (artifact, user and scope tables), unknown migration detection, invalid rollback targets and configuration validation.
- [PersistenceHostTests](../../tests/integration/RadPlan.Server.Tests/PersistenceHostTests.cs) verifies host wiring, `/api/v1/system/schema`, and the `postgresql` readiness check.
- Contract tests assert the `SchemaStatus` schema and endpoint coverage in the OpenAPI snapshot.
