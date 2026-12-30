# Feature F4.3: Dose calculation and physical modeling

**Status:** Ready  
**Epic:** E4  
**Requirements:** TPS-FR-065-078  
**Architecture baseline:** v0.3, proposed

## Objective and scope

Deliver the capability **Dose calculation and physical modeling** through the implementation tasks below, maintaining clinical safety and interoperability constraints.

## Deliverables and interfaces

- Deliverables and interface changes are detailed in the linked task files.
- Review applicable client/backend contracts IF-01–IF-16 and typed clinical data models from architecture v0.3.
- Provide versioned interfaces, tests, diagnostic events and documentation where applicable.

## Dependencies and risks

- Depends on relevant foundation, canonical clinical data model and approved clinical requirements.
- Risks: clinical data integrity, interoperability semantics, numerical reproducibility, security, and regression impacts as applicable.
- Resolve exact cross-feature blockers during refinement; record them in the status register.

## Tasks (6)

- [T4.3.1: Integrate photon dose engine](T4.3.1-integrate-photon-dose-engine.md)
- [T4.3.2: Integrate electron dose engine](T4.3.2-integrate-electron-dose-engine.md)
- [T4.3.3: Implement density/material mapping](T4.3.3-implement-density-material-mapping.md)
- [T4.3.4: Implement dose grid and MC precision](T4.3.4-implement-dose-grid-and-mc-precision.md)
- [T4.3.5: Implement dose result semantics](T4.3.5-implement-dose-result-semantics.md)
- [T4.3.6: Implement deterministic regression](T4.3.6-implement-deterministic-regression.md)

## Feature acceptance and evidence

- All child tasks Done with evidence links and reviewed exceptions.
- Feature-level integration and negative-path tests pass.
- Requirements, risk controls and architecture/interface traceability reviewed.

## Reviewer and approval

- Owner: TBD
- Engineering/clinical reviewers: TBD
- Approval record: TBD
