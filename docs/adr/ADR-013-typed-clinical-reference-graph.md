# ADR-013: Typed Clinical Reference Graph, Not Strict RTSS/Plan Hierarchy

**Status:** Accepted for F2.1 (2026-12-31)  
**Requirements:** TPS-FR-001-011; AR-004  
**Related:** [architecture v0.3 §5/§18/§19.2](../Software%20Architecture%20Design%20v0.3.md) · [persistence](../architecture/persistence.md) · [module boundaries](../architecture/module-boundaries.md) · [ADR-007](ADR-007-immutable-clinical-revisions-and-dependency-graph.md)

## Context

The classic RT workflow tree (patient → course → study/series → RTSS → plan → dose) is a
navigation projection, not the authoritative schema: an RTSS references many image
instances/series, plans may reference structure sets and registered volumes from different
studies, dose references plans, and a plan may use multiple registered image volumes (§5.1).
Modeling these as single-parent foreign keys makes legitimate multi-series/multi-RTSS/multi-plan
datasets unrepresentable and breaks import of real DICOM RT objects. Architecture v0.3 §5.1
prescribes a typed reference graph with primary associations as projections plus explicit
cross-links, unresolved references and provenance.

## Decision

1. **Typed references, not hierarchy:** relations between clinical objects are explicit
   `object_references` rows with a **strongly typed relation enum** (for example
   `contour_references_image_series`, `plan_uses_structure_set`, `dose_for_plan`,
   `registration_links_series`), a role (primary/source/target/derived) and an explicit validation
   state (`unresolved`/`validated`/`invalid`). Bare-string relation names are forbidden in code
   and contracts; the set of `(source kind, relation, target kind)` triples is a closed,
   rule-enforced compatibility matrix.
2. **Many-to-many everywhere:** any object may reference any compatible object; the classic tree
   remains available as a navigation projection computed from the graph, never enforced by schema.
3. **Internal UUIDs vs external UIDs:** references bind internal object/revision UUIDs. DICOM UIDs
   are typed attributes used for external resolution; importing resolves DICOM references (§19.2)
   into graph edges, preserving original UIDs as provenance.
4. **Validation is explicit:** a reference is `unresolved` until its target is registered and
   checked; incompatible kind combinations are rejected at write time; an invalid reference is
   recorded with state `invalid` rather than silently dropped, so unresolved/missing references
   surface in the workspace (§5.3 dependency visibility).
5. **Placement and access:** reference rows live with the canonical graph core in the `patient`
   schema and are written only through canonical graph services; modules never write another
   module's tables behind its invariants (module boundaries rule 3).

## Consequences

- Multi-series, multi-RTSS and multi-plan datasets, cross-study registration and dose/plan
  comparisons are representable without re-import or duplication (§5.4 scenarios 1–3).
- Missing or invalid references are first-class states the UI must display; nothing fabricates an
  overlay or silently re-parents an object.
- Traversals (patient graph, dependency chains) are explicit queries; consumers cannot rely on a
  single-parent tree shortcut, and the navigation projection must be computed and tested.
- The closed relation matrix grows additively with new object kinds; adding a relation requires a
  compatibility-matrix entry and tests, preventing semantic drift of reference semantics.
