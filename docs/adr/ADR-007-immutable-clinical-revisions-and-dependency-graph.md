# ADR-007: Immutable Clinical Revisions and Dependency Graph

**Status:** Accepted for F2.1 (2026-12-31)  
**Requirements:** TPS-FR-001-011, 180–181; AR-004  
**Related:** [architecture v0.3 §5/§6/§19.3](../Software%20Architecture%20Design%20v0.3.md) · [persistence](../architecture/persistence.md) · [clinical audit](../architecture/clinical-audit.md) · [ADR-009](ADR-009-structured-logs-and-clinical-audit.md) · [ADR-013](ADR-013-typed-clinical-reference-graph.md)

## Context

Clinically significant objects (image series, structure sets, plans, dose, registrations) change
over a patient's course while earlier states must remain reproducible and provable: an approved
plan defines delivered treatment history and cannot be edited in place. Architecture v0.3 §6
prescribes immutable approved revisions, edits as new draft revisions referencing exact upstream
versions, dependency manifests with content hashes determining whether derived results remain
current, optimistic revision tokens, and idempotent durable operations. §19.3 models this as
`clinical_objects` / `object_revisions` / `object_references` plus per-domain tables.

At F2.1 entry review (2026-12-31) no clinical tables existed; the persistence foundation provided
the schema contract (nine module schemas), apply/rollback rehearsal and the append-only guard
trigger pattern from the audit trail (ADR-009).

## Decision

1. **Stable identity:** every clinically significant object is a `clinical_objects` row keyed by an
   internal UUID, independent of any external identifier. DICOM UIDs are typed attributes
   (partial-unique per object kind), never primary keys.
2. **Immutable revisions:** each object's content versions are `object_revisions` rows with a
   monotonic revision number, a status state machine (`draft → in_review → approved`), a SHA-256
   content hash, a provenance manifest (append-only `revision_provenance` entries + manifest hash)
   and a stable revision token reserved for optimistic concurrency (T2.1.5). **Approved revisions
   are immutable**: a PostgreSQL guard trigger rejects `UPDATE`/`DELETE` on approved rows and the
   service state machine independently refuses invalid transitions. Editing an approved object
   creates a new draft revision; approval state is never edited.
3. **Provenance:** every revision records its clinical/DICOM provenance as typed entries (source
   SOP instances, upstream revisions, artifact hashes, algorithm versions). Provenance is
   append-only from creation and covered by the manifest hash.
4. **Explicit dependency graph:** results record their inputs as typed dependency rows
   (`object_dependencies`) pinned to exact upstream revision IDs with the expected upstream content
   hash. A dependency is *current* only while its upstream revision is still the current approved
   revision of that object **and** the content hash matches. Approving a new revision of an object
   marks dependents pinned to older revisions stale (`upstream_superseded`) and propagates
   transitively; hash drift is detected independently. Staleness lives on dependency rows — never
   on immutable revision rows — and an idempotent reconcile sweep repairs partially propagated
   state after an interruption.
5. **Placement:** the generic graph core tables live in the `patient` schema next to the patient
   root (every object is patient-rooted; the FK stays intra-schema). Cross-module/cross-schema
   references travel as typed internal-UUID references, never cross-schema foreign keys. Concrete
   per-domain tables (F2.2–F2.4) attach to the graph by referencing `object_revisions` UUIDs.
6. **Actor and audit:** every persistent clinical mutation carries an explicit actor identity and
   fails closed without one. HTTP authorization, audit-trail wiring on approval/edit endpoints and
   lease semantics land with the API surface (F2.1 T2.1.5/T2.1.6).

## Consequences

- Treatment history is reproducible: an approved revision plus its provenance manifest and
  content hashes fully identify what was clinically used; deep links resolve to exact revisions.
- Stale derived results (dose, evaluation, exports) are detectable by data, not by convention:
  currency is recomputable from hashes and approved revisions at any time.
- The guard trigger makes accidental corruption impossible through any client, including raw SQL
  by operators; intentional administrative correction requires an explicit, audited out-of-band
  procedure, never a silent update.
- Approvals must record enough provenance to be meaningful; the manifest hash binds provenance to
  the revision, so post-hoc provenance edits are impossible (entries are append-only).
- Full-history storage grows monotonically; retention/archival of superseded revisions is an
  operations concern (backup/restore runbook) and remains a release gate.
