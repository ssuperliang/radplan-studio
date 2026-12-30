# Feature F3.4: RTSS contour editing and structure lifecycle

**Status:** Ready  
**Epic:** E3  
**Requirements:** TPS-FR-032-045  
**Architecture baseline:** v0.3, proposed

## Objective and scope

Deliver the capability **RTSS contour editing and structure lifecycle** through the implementation tasks below, maintaining clinical safety and interoperability constraints.

## Deliverables and interfaces

- Deliverables and interface changes are detailed in the linked task files.
- Review applicable client/backend contracts IF-01–IF-16 and typed clinical data models from architecture v0.3.
- Provide versioned interfaces, tests, diagnostic events and documentation where applicable.

## Dependencies and risks

- Depends on relevant foundation, canonical clinical data model and approved clinical requirements.
- Risks: clinical data integrity, interoperability semantics, numerical reproducibility, security, and regression impacts as applicable.
- Resolve exact cross-feature blockers during refinement; record them in the status register.

## Tasks (6)

- [T3.4.1: Implement ROI model and nomenclature](T3.4.1-implement-roi-model-and-nomenclature.md)
- [T3.4.2: Implement local contour tools](T3.4.2-implement-local-contour-tools.md)
- [T3.4.3: Implement geometry validation](T3.4.3-implement-geometry-validation.md)
- [T3.4.4: Implement derived structure operations](T3.4.4-implement-derived-structure-operations.md)
- [T3.4.5: Implement RTSS import/export reconciliation](T3.4.5-implement-rtss-import-export-reconciliation.md)
- [T3.4.6: Implement contour revision review](T3.4.6-implement-contour-revision-review.md)

## Feature acceptance and evidence

- All child tasks Done with evidence links and reviewed exceptions.
- Feature-level integration and negative-path tests pass.
- Requirements, risk controls and architecture/interface traceability reviewed.

## Reviewer and approval

- Owner: TBD
- Engineering/clinical reviewers: TBD
- Approval record: TBD
