# Feature F5.2: Optional particle planning

**Status:** Ready  
**Epic:** E5  
**Requirements:** TPS-FR-126-137  
**Architecture baseline:** v0.3, proposed

## Objective and scope

Deliver the capability **Optional particle planning** through the implementation tasks below, maintaining clinical safety and interoperability constraints.

## Deliverables and interfaces

- Deliverables and interface changes are detailed in the linked task files.
- Review applicable client/backend contracts IF-01–IF-16 and typed clinical data models from architecture v0.3.
- Provide versioned interfaces, tests, diagnostic events and documentation where applicable.

## Dependencies and risks

- Depends on relevant foundation, canonical clinical data model and approved clinical requirements.
- Risks: clinical data integrity, interoperability semantics, numerical reproducibility, security, and regression impacts as applicable.
- Resolve exact cross-feature blockers during refinement; record them in the status register.

## Tasks (5)

- [T5.2.1: Implement particle capability gating](T5.2.1-implement-particle-capability-gating.md)
- [T5.2.2: Implement proton PBS geometry and dose](T5.2.2-implement-proton-pbs-geometry-and-dose.md)
- [T5.2.3: Implement robust proton optimization](T5.2.3-implement-robust-proton-optimization.md)
- [T5.2.4: Implement carbon and biological models](T5.2.4-implement-carbon-and-biological-models.md)
- [T5.2.5: Implement particle QA and export](T5.2.5-implement-particle-qa-and-export.md)

## Feature acceptance and evidence

- All child tasks Done with evidence links and reviewed exceptions.
- Feature-level integration and negative-path tests pass.
- Requirements, risk controls and architecture/interface traceability reviewed.

## Reviewer and approval

- Owner: TBD
- Engineering/clinical reviewers: TBD
- Approval record: TBD
