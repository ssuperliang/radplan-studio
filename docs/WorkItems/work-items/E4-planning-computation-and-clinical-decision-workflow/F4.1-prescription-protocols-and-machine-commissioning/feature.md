# Feature F4.1: Prescription, protocols and machine commissioning

**Status:** Ready  
**Epic:** E4  
**Requirements:** TPS-FR-046-064,157-162  
**Architecture baseline:** v0.3, proposed

## Objective and scope

Deliver the capability **Prescription, protocols and machine commissioning** through the implementation tasks below, maintaining clinical safety and interoperability constraints.

## Deliverables and interfaces

- Deliverables and interface changes are detailed in the linked task files.
- Review applicable client/backend contracts IF-01–IF-16 and typed clinical data models from architecture v0.3.
- Provide versioned interfaces, tests, diagnostic events and documentation where applicable.

## Dependencies and risks

- Depends on relevant foundation, canonical clinical data model and approved clinical requirements.
- Risks: clinical data integrity, interoperability semantics, numerical reproducibility, security, and regression impacts as applicable.
- Resolve exact cross-feature blockers during refinement; record them in the status register.

## Tasks (5)

- [T4.1.1: Implement prescription model](T4.1.1-implement-prescription-model.md)
- [T4.1.2: Implement clinical goals and protocol templates](T4.1.2-implement-clinical-goals-and-protocol-templates.md)
- [T4.1.3: Implement versioned machine models](T4.1.3-implement-versioned-machine-models.md)
- [T4.1.4: Implement beam editor](T4.1.4-implement-beam-editor.md)
- [T4.1.5: Implement configuration release and mapping](T4.1.5-implement-configuration-release-and-mapping.md)

## Feature acceptance and evidence

- All child tasks Done with evidence links and reviewed exceptions.
- Feature-level integration and negative-path tests pass.
- Requirements, risk controls and architecture/interface traceability reviewed.

## Reviewer and approval

- Owner: TBD
- Engineering/clinical reviewers: TBD
- Approval record: TBD
