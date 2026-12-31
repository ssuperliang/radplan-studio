# Feature F2.1: Canonical clinical graph and revision model

**Status:** In progress  
**Entry review:** [entry-review.md](entry-review.md) (2026-12-31) — schema placement, graph-core ownership and migration plan decided there; ADR-007/ADR-013 formalized.  
**Epic:** E2  
**Requirements:** TPS-FR-001-011,180-181  
**Architecture baseline:** v0.3, proposed

## Objective and scope

Deliver the capability **Canonical clinical graph and revision model** through the implementation tasks below, maintaining clinical safety and interoperability constraints.

## Deliverables and interfaces

- Deliverables and interface changes are detailed in the linked task files.
- Review applicable client/backend contracts IF-01–IF-16 and typed clinical data models from architecture v0.3.
- Provide versioned interfaces, tests, diagnostic events and documentation where applicable.

## Dependencies and risks

- Depends on relevant foundation, canonical clinical data model and approved clinical requirements.
- Risks: clinical data integrity, interoperability semantics, numerical reproducibility, security, and regression impacts as applicable.
- Resolve exact cross-feature blockers during refinement; record them in the status register.

## Tasks (6)

- [T2.1.1: Design patient/course identity schema](T2.1.1-design-patient-course-identity-schema.md)
- [T2.1.2: Implement typed object/reference graph](T2.1.2-implement-typed-object-reference-graph.md)
- [T2.1.3: Implement immutable revision entities](T2.1.3-implement-immutable-revision-entities.md)
- [T2.1.4: Implement dependency invalidation](T2.1.4-implement-dependency-invalidation.md)
- [T2.1.5: Implement concurrency and edit leases](T2.1.5-implement-concurrency-and-edit-leases.md)
- [T2.1.6: Implement historical plan compatibility](T2.1.6-implement-historical-plan-compatibility.md)

## Feature acceptance and evidence

- All child tasks Done with evidence links and reviewed exceptions.
- Feature-level integration and negative-path tests pass.
- Requirements, risk controls and architecture/interface traceability reviewed.

## Reviewer and approval

- Owner: TBD
- Engineering/clinical reviewers: TBD
- Approval record: TBD
