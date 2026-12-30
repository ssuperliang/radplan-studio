# Feature F4.4: Optimization and automated planning

**Status:** Ready  
**Epic:** E4  
**Requirements:** TPS-FR-079-091,148-156  
**Architecture baseline:** v0.3, proposed

## Objective and scope

Deliver the capability **Optimization and automated planning** through the implementation tasks below, maintaining clinical safety and interoperability constraints.

## Deliverables and interfaces

- Deliverables and interface changes are detailed in the linked task files.
- Review applicable client/backend contracts IF-01–IF-16 and typed clinical data models from architecture v0.3.
- Provide versioned interfaces, tests, diagnostic events and documentation where applicable.

## Dependencies and risks

- Depends on relevant foundation, canonical clinical data model and approved clinical requirements.
- Risks: clinical data integrity, interoperability semantics, numerical reproducibility, security, and regression impacts as applicable.
- Resolve exact cross-feature blockers during refinement; record them in the status register.

## Tasks (5)

- [T4.4.1: Implement optimizer objective model](T4.4.1-implement-optimizer-objective-model.md)
- [T4.4.2: Integrate IMRT/VMAT optimizer](T4.4.2-integrate-imrt-vmat-optimizer.md)
- [T4.4.3: Implement optimization run history](T4.4.3-implement-optimization-run-history.md)
- [T4.4.4: Implement Pareto and sensitivity review](T4.4.4-implement-pareto-and-sensitivity-review.md)
- [T4.4.5: Implement controlled automation hooks](T4.4.5-implement-controlled-automation-hooks.md)

## Feature acceptance and evidence

- All child tasks Done with evidence links and reviewed exceptions.
- Feature-level integration and negative-path tests pass.
- Requirements, risk controls and architecture/interface traceability reviewed.

## Reviewer and approval

- Owner: TBD
- Engineering/clinical reviewers: TBD
- Approval record: TBD
