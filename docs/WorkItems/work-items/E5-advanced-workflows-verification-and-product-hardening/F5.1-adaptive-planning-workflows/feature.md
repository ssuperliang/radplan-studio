# Feature F5.1: Adaptive planning workflows

**Status:** Ready  
**Epic:** E5  
**Requirements:** TPS-FR-114-125  
**Architecture baseline:** v0.3, proposed

## Objective and scope

Deliver the capability **Adaptive planning workflows** through the implementation tasks below, maintaining clinical safety and interoperability constraints.

## Deliverables and interfaces

- Deliverables and interface changes are detailed in the linked task files.
- Review applicable client/backend contracts IF-01–IF-16 and typed clinical data models from architecture v0.3.
- Provide versioned interfaces, tests, diagnostic events and documentation where applicable.

## Dependencies and risks

- Depends on relevant foundation, canonical clinical data model and approved clinical requirements.
- Risks: clinical data integrity, interoperability semantics, numerical reproducibility, security, and regression impacts as applicable.
- Resolve exact cross-feature blockers during refinement; record them in the status register.

## Tasks (5)

- [T5.1.1: Implement adaptive session/course model](T5.1.1-implement-adaptive-session-course-model.md)
- [T5.1.2: Implement daily image and anatomy validation](T5.1.2-implement-daily-image-and-anatomy-validation.md)
- [T5.1.3: Implement position/shape adaptation](T5.1.3-implement-position-shape-adaptation.md)
- [T5.1.4: Implement time-budget and fallback](T5.1.4-implement-time-budget-and-fallback.md)
- [T5.1.5: Implement accumulated dose review](T5.1.5-implement-accumulated-dose-review.md)

## Feature acceptance and evidence

- All child tasks Done with evidence links and reviewed exceptions.
- Feature-level integration and negative-path tests pass.
- Requirements, risk controls and architecture/interface traceability reviewed.

## Reviewer and approval

- Owner: TBD
- Engineering/clinical reviewers: TBD
- Approval record: TBD
