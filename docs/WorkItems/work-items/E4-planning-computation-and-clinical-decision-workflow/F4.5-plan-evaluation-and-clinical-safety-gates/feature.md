# Feature F4.5: Plan evaluation and clinical safety gates

**Status:** Ready  
**Epic:** E4  
**Requirements:** TPS-FR-092-113,179-181  
**Architecture baseline:** v0.3, proposed

## Objective and scope

Deliver the capability **Plan evaluation and clinical safety gates** through the implementation tasks below, maintaining clinical safety and interoperability constraints.

## Deliverables and interfaces

- Deliverables and interface changes are detailed in the linked task files.
- Review applicable client/backend contracts IF-01–IF-16 and typed clinical data models from architecture v0.3.
- Provide versioned interfaces, tests, diagnostic events and documentation where applicable.

## Dependencies and risks

- Depends on relevant foundation, canonical clinical data model and approved clinical requirements.
- Risks: clinical data integrity, interoperability semantics, numerical reproducibility, security, and regression impacts as applicable.
- Resolve exact cross-feature blockers during refinement; record them in the status register.

## Tasks (6)

- [T4.5.1: Implement authoritative DVH and metrics](T4.5.1-implement-authoritative-dvh-and-metrics.md)
- [T4.5.2: Implement QA workflow](T4.5.2-implement-qa-workflow.md)
- [T4.5.3: Implement physician/physicist approvals](T4.5.3-implement-physician-physicist-approvals.md)
- [T4.5.4: Implement release preflight](T4.5.4-implement-release-preflight.md)
- [T4.5.5: Implement DICOM RT export and OIS reconciliation](T4.5.5-implement-dicom-rt-export-and-ois-reconciliation.md)
- [T4.5.6: Implement clinical reporting](T4.5.6-implement-clinical-reporting.md)

## Feature acceptance and evidence

- All child tasks Done with evidence links and reviewed exceptions.
- Feature-level integration and negative-path tests pass.
- Requirements, risk controls and architecture/interface traceability reviewed.

## Reviewer and approval

- Owner: TBD
- Engineering/clinical reviewers: TBD
- Approval record: TBD
