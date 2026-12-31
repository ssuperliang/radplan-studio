# Feature Entry Review: F2.1 Canonical clinical graph and revision model

**Date:** 2026-12-31  
**Reviewer:** data modeling engineer (store/clinical data) on behalf of the fullstack architecture delivery team  
**Baseline reviewed:** `main` @ `0702a38` (E1 closed); Architecture v0.3 (proposed); OpenAPI snapshot `radplan-api-v1.json` @ v1; schema contract 1.4.0 (`AddAuditEvents`)

## Inputs reviewed

- Design docs / ADRs:
  - Architecture v0.3 §5 (multi-series/multi-RTSS/multi-plan object model), §6 (clinical data integrity, revisions and dependencies), §17–19 (presentation/backend boundary, interface catalog, persistent storage model), §20 (data contracts and schema governance).
  - ADR-007 *Immutable clinical revisions and dependency graph* (Proposed) and ADR-013 *Typed clinical reference graph, not strict RTSS/plan hierarchy* (Proposed) — this feature is their first implementation; formal ADR files are landed with this review.
  - [module boundaries](../../../architecture/module-boundaries.md), [persistence](../../../architecture/persistence.md) (schema contract, compatibility rules, rollback rehearsal), [clinical audit](../../../architecture/clinical-audit.md).
- Completed work / evidence:
  - Persistence foundation T1.3.1–T1.3.4: `RadPlanDbContext`, `SchemaCatalog` (CurrentVersion 1.4.0), `DatabaseSchemaService` apply/rollback rehearsal, `platform.schema_versions`.
  - Audit trail T1.5.3: append-only guard trigger pattern (`audit.reject_mutation`), hash-chained events.
  - Artifacts T1.3.2 (content-addressed blob metadata), Security T1.3.3/T1.3.4 (users, roles, scoped grants), module boundary scaffolding T1.1.3 (no module implementation references another module or a host).
- Feature and task files: `feature.md`, T2.1.1–T2.1.6 as of `0702a38`; requirements TPS-FR-001-011/180-181.

## Findings

- **Goal fit:** the six tasks map cleanly onto architecture §5.2/§19.3 (canonical entities, immutable revisions, typed references, dependency graph) and §6 (approved revisions immutable, dependency manifest + content hashes, optimistic revision tokens). T2.1.1–T2.1.4 build the persistence/domain backbone; T2.1.5 (concurrency/leases) and T2.1.6 (historical compatibility) build on it. Requirements are satisfiable with the planned scope.
- **Design fit:** the eight module schemas are already provisioned but empty; every clinical table lands with F2.1 onward. Two gaps require decisions recorded below: (1) where the *generic* graph core tables live, and (2) how clinical domain services access the database without loosening module-implementation boundaries. Both are resolved inside the persistence building block (precedent: the audit trail is a building-block-owned schema written only through its services), so no module boundary change is needed in this feature.
- **Reuse and simplification:** reuse the audit guard-trigger pattern for approved-revision immutability; reuse `ClinicalActor`-style actor provenance conventions from the audit trail; reuse `RadPlan.Contracts.Errors` code taxonomy in diagnostics; reuse `PostgresTestDatabase` harness and `DatabaseSchemaService` tests as the template for schema tests. No planned work is redundant.
- **Dependencies and sequencing:** all E1 prerequisites are `Done`. Task order (identity → graph → revisions → invalidation → concurrency → compatibility) matches the data dependency order; invalidation (T2.1.4) needs revisions (T2.1.3), concurrency (T2.1.5) needs revision tokens reserved in T2.1.3.
- **Interface impact:** **no OpenAPI/HTTP surface in T2.1.1–T2.1.4.** This segment delivers schema + domain services only; HTTP endpoints, ETags/revision tokens on the wire and lease semantics are T2.1.5/T2.1.6 work and will extend the OpenAPI snapshot then. `RadPlan.Contracts` is not extended in this segment; structured diagnostics are carried as typed .NET records at the service boundary.
- **Safety, security and clinical controls:** ambiguous patient identity must never merge silently (unique `(issuer, identifier)` backstop + explicit conflict records + explicit resolution); approved revisions must be immutable at the database level (guard trigger, audit pattern) *and* in the service layer; every persistent clinical mutation carries explicit actor identity (server-side authorization lands with the HTTP surface in T2.1.5/T2.1.6; the service layer already fails closed on missing actor identity); DICOM UIDs are never used as primary keys — internal UUIDs are stable identifiers.
- **Testability and evidence:** specification-based oracles are defined as pure rule engines (identity reconciliation, reference compatibility, revision state machine, invalidation propagation) that run without a database, plus PostgreSQL integration tests exercising the real migrations, the guard trigger and error paths. PostgreSQL integration tests skip when `RADPLAN_TEST_POSTGRES` is absent (CI supplies it). No clinical numerical thresholds are introduced.
- **Documentation and tracking:** ADR-007/ADR-013 formal files land with this review; `docs/architecture/persistence.md` gains one bullet per migration; no `STATUS.*` changes (owner maintains the register).

## Decisions

- [x] **No change** — task breakdown, order and scope confirmed as written.
- [x] **Design change** — recorded below (schema placement table, graph-core ownership, migration plan); formal ADR-007 and ADR-013 files added; architecture §13 table updated to link them.
- [ ] Requirement change — none; TPS-FR-001-011/180-181 unchanged.
- [x] **Task/scope change** — clarification only: T2.1.1–T2.1.4 are explicitly **service/domain + persistence layer**; no HTTP endpoints, no OpenAPI changes (recorded in each task's non-goals during implementation).
- [ ] Deferral / blocker — none.

### Decision D1 — module schema placement (entity → schema)

Cross-schema foreign keys are forbidden (module schemas are independent units; cross-module references travel as **typed references over internal UUIDs**, never as database FKs). Every clinical object is rooted at a patient, so the canonical graph core lives next to the patient root, keeping its patient FK intra-schema.

| Entity / table | Schema | Rationale |
|---|---|---|
| `patients`, `patient_identifiers`, `patient_identity_conflicts`, `courses` | `patient` | Patient module invariant: identity and reconciliation. |
| `studies`, `series` | `imaging` | Imaging module invariant. `patient_id` is a typed internal UUID, service-enforced, **no cross-schema FK**. |
| `clinical_objects`, `object_references`, `object_revisions`, `revision_provenance`, `object_dependencies` | `patient` | Canonical graph core (ADR-007/ADR-013). Every object is rooted at a patient (`patient_id` is a real intra-schema FK); Patient is the bottom of the module dependency order; the tables are written **only** through canonical graph services (never by module SQL), so no module modifies another module's tables behind its invariants. |
| Concrete domain tables (`image_volumes`, `structure_sets`, `plans`, `beams`, `dose_results`, `registrations`, …) | `imaging` / `structures` / `planning` / `dose` | Owned by F2.2–F2.4; they attach to the graph via typed internal UUID references to `object_revisions`. |

**Rejected alternatives:**

- *Generic graph core in `platform`* — `platform` is reserved for platform tables (schema versions, users, artifacts); putting clinical tables there breaks the documented contract.
- *New dedicated schema (e.g. `clinical`)* — schema names are part of the database contract; adding a schema without an owning module creates contract churn that a later feature (with a real module owner) should decide.
- *Per-module revision tables (structures/planning/dose each own their revisions now)* — defensible long-term, but it forces T2.1.4's cross-domain invalidation to traverse per-module schemas through four different services before any of them exist; the generic registry keeps the revision/dependency backbone in one schema and concrete domain tables remain free to specialize later.
- *DICOM UIDs as graph node keys* — UIDs are external identifiers, not stable internal identity; they are stored as typed attributes with partial unique indexes and never used as primary keys.

### Decision D2 — canonical graph services live in the persistence building block

Domain services (identity reconciliation, graph, revisions, invalidation) are implemented in `RadPlan.Persistence` next to `RadPlanDbContext`, like the audit trail lives in `RadPlan.Audit`. Rationale: module implementation assemblies are currently forbidden from referencing building blocks (executable boundary rules), the graph spans all clinical modules, and clinical behaviour does not exist in modules yet. Module contracts may wrap these services when features F2.2+ give modules real capabilities; transferring ownership then is additive.

**Rejected alternative:** implementing the services inside `RadPlan.Modules.Patient` (et al.) and relaxing the boundary rules to allow building-block references — rejected for now because it changes an approved boundary rule set in the same commit as the first clinical tables; revisit at the next boundary change with the full matrix in hand.

### Decision D3 — migration and version plan

One additive migration per task, each bumping `SchemaCatalog.CurrentVersion` in the same commit (fail-closed compatibility rules unchanged):

| Migration | Version | Task | Content |
|---|---|---|---|
| `AddPatientIdentityAndCourses` | 1.5.0 | T2.1.1 | `patient.patients/identifiers/identity_conflicts/courses`, `imaging.studies/series` |
| `AddClinicalObjectGraph` | 1.6.0 | T2.1.2 | `patient.clinical_objects`, `patient.object_references` |
| `AddClinicalRevisions` | 1.7.0 | T2.1.3 | `patient.object_revisions` (+ approved-immutability guard trigger), `patient.revision_provenance` (+ append-only trigger) |
| `AddRevisionDependencies` | 1.8.0 | T2.1.4 | `patient.object_dependencies` |

Each migration carries a working `Down()`; the existing apply → rollback-to-0 → re-apply rehearsal continues to cover the new tables.

### Decision D4 — revision immutability and invalidation semantics

- Approved revisions are immutable: PostgreSQL guard trigger rejects `UPDATE`/`DELETE` on `object_revisions` rows with `status = 'approved'`; the service layer independently refuses invalid transitions (double protection, tested).
- `revision_provenance` is append-only from creation (provenance must never be rewritten, even for drafts).
- Dependency invalidation fires when a new revision is **approved**: dependencies pinned to older revisions of the same upstream object become `stale` (reason `upstream_superseded`) and staleness propagates transitively; content-hash drift (`expected_content_hash` ≠ upstream revision hash) is an independent staleness source; a full idempotent reconcile sweep (`ReconcileStaleStateAsync`) repairs partially-propagated state after an interruption. Stale flags live on `object_dependencies` rows, never on immutable revision rows.
- Revision tokens: `object_revisions.revision_token` (stable per revision) is reserved now; ETag/`If-Match` semantics and renewable edit leases are T2.1.5.

### Decision D5 — actor identity and authorization (minimal surface)

Every service mutation requires an explicit `ClinicalActor` (non-empty identity; no implicit `system` writes). HTTP authorization, audit-trail wiring (the trail is appended atomically with approval rows once endpoints exist) and lease enforcement are T2.1.5/T2.1.6 deliverables; the service signatures are shaped so those tasks only add composition, not rework.

## Risks

| Risk | Control |
|---|---|
| Silent patient identity merge | Unique `(issuer, identifier)` constraint; conflicts materialize as rows with explicit resolution; no merge without an explicit decision + actor; ambiguous identity lookups return `Ambiguous` and refuse mutation. |
| Approved revision overwritten | Guard trigger (database) + state-machine guard (service) + tests that prove both reject mutation. |
| Cross-schema integrity drift | No cross-schema FKs; services validate referenced UUIDs; typed reference graph records `validated/invalid/unresolved` states explicitly. |
| Stale propagation incompleteness after crash | Hash-based currency rule + idempotent full reconcile sweep + chain-propagation and interrupted-recovery tests. |
| Contract drift | No OpenAPI/HTTP changes in this segment; contract types deferred to T2.1.5/T2.1.6. |

## Resulting edits

- Files changed before implementation: this review; `docs/adr/ADR-007-immutable-clinical-revisions-and-dependency-graph.md` (new); `docs/adr/ADR-013-typed-clinical-reference-graph.md` (new); architecture v0.3 §13 table links; `feature.md` and T2.1.1–T2.1.6 task files `Status: In progress`.
- Follow-ups or release gates: HTTP surface + OpenAPI snapshot + generated client (T2.1.5/T2.1.6); audit-trail wiring on approval endpoints (T2.1.5/T2.1.6); concrete per-domain clinical tables (F2.2–F2.4); PHI-bearing demo data and identity-verification baseline remain release-gated.

## Post-merge review addendum (PR #139, F2.1 review fixes)

- **Trust boundary (unsupported-feature reports):** the migration report is client-supplied and the server cannot verify plan content semantics there; it is therefore size-bounded (≤ 100 feature codes, ≤ 256 characters per detail, rejected with 400 `validation_failed`), audit-logged, and recorded append-only in the manifest so it can never be rewritten away. A closed feature catalog is a follow-up with F3.x.
- **Approval atomicity (entry-review D5 completed):** approval, downstream invalidation and the audit event commit in ONE database transaction (same-context service overloads + same-transaction audit append); a failing audit sink rolls the whole approval back — the audit trail can never show a gap for a committed approval.
- **Legacy approval guard (F4):** a revision without the current schema marker (or with an outdated one) can never be approved directly — migration first, keeping the red line "a legacy plan never silently changes clinical meaning".

## Acceptance mapping

| Task | Acceptance criterion | Evidence plan |
|---|---|---|
| T2.1.1 | Ambiguous patient identity cannot merge silently | Unique constraint backstop + conflict records + explicit-resolution tests (rule engine unit tests always run; PostgreSQL integration tests for the service paths, incl. error paths) |
| T2.1.2 | Multiple series/RTSS/plans and cross-references represented | Typed reference compatibility matrix (pure rules) + graph service integration tests incl. multi-series/multi-RTSS/multi-plan scenario |
| T2.1.3 | Approved revision cannot be overwritten | Guard trigger integration tests (raw `UPDATE`/`DELETE` rejected) + state-machine unit tests |
| T2.1.4 | Upstream change invalidates stale downstream results | Pure propagation engine tests (chains, cycles, idempotency) + service integration tests incl. interrupted-propagation recovery |
| All | Error/conflict/interrupted paths produce actionable diagnostics without corrupting state | Structured diagnostics on every result; negative-path tests per task; full `dotnet test` green before each commit |
