# Feature F3.5: Dose/beam visualization and comparison

**Status:** Ready  
**Epic:** E3  
**Requirements:** TPS-FR-056,092-099,181  
**Architecture baseline:** v0.3, proposed

## Objective and scope

Deliver the capability **Dose/beam visualization and comparison** through the implementation tasks below, maintaining clinical safety and interoperability constraints.

## Deliverables and interfaces

- Deliverables and interface changes are detailed in the linked task files.
- Review applicable client/backend contracts IF-01–IF-16 and typed clinical data models from architecture v0.3.
- Provide versioned interfaces, tests, diagnostic events and documentation where applicable.

## Dependencies and risks

- Depends on relevant foundation, canonical clinical data model and approved clinical requirements.
- Risks: clinical data integrity, interoperability semantics, numerical reproducibility, security, and regression impacts as applicable.
- Resolve exact cross-feature blockers during refinement; record them in the status register.

## Tasks (5)

- [T3.5.1: Implement dose overlay renderer](T3.5.1-implement-dose-overlay-renderer.md)
- [T3.5.2: Implement local dose probe and hotspots](T3.5.2-implement-local-dose-probe-and-hotspots.md)
- [T3.5.3: Implement beam geometry views](T3.5.3-implement-beam-geometry-views.md)
- [T3.5.4: Implement DVH presentation](T3.5.4-implement-dvh-presentation.md)
- [T3.5.5: Implement synchronized plan comparison](T3.5.5-implement-synchronized-plan-comparison.md)

## Feature acceptance and evidence

- All child tasks Done with evidence links and reviewed exceptions.
- Feature-level integration and negative-path tests pass.
- Requirements, risk controls and architecture/interface traceability reviewed.

## Reviewer and approval

- Owner: TBD
- Engineering/clinical reviewers: TBD
- Approval record: TBD
