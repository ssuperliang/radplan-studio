# Feature F2.2: DICOM folder and remote import

**Status:** In progress  
**Epic:** E2  
**Requirements:** TPS-FR-012,039,138-146  
**Architecture baseline:** v0.3, proposed  
**Entry review:** [entry-review.md](entry-review.md) — accepted 2026-12-31 (connector contract in Interoperability.Contracts; fo-dicom 5.2.6)

## Objective and scope

Deliver the capability **DICOM folder and remote import** through the implementation tasks below, maintaining clinical safety and interoperability constraints.

## Deliverables and interfaces

- Deliverables and interface changes are detailed in the linked task files.
- Review applicable client/backend contracts IF-01–IF-16 and typed clinical data models from architecture v0.3.
- Provide versioned interfaces, tests, diagnostic events and documentation where applicable.

## Dependencies and risks

- Depends on relevant foundation, canonical clinical data model and approved clinical requirements.
- Risks: clinical data integrity, interoperability semantics, numerical reproducibility, security, and regression impacts as applicable.
- Resolve exact cross-feature blockers during refinement; record them in the status register.

## Tasks (5)

- [T2.2.1: Implement folder scan and DICOM parser](T2.2.1-implement-folder-scan-and-dicom-parser.md)
- [T2.2.2: Implement DIMSE connector](T2.2.2-implement-dimse-connector.md)
- [T2.2.3: Implement DICOMweb connector](T2.2.3-implement-dicomweb-connector.md)
- [T2.2.4: Implement staged import pipeline](T2.2.4-implement-staged-import-pipeline.md)
- [T2.2.5: Build import status UX](T2.2.5-build-import-status-ux.md)

## Feature acceptance and evidence

- All child tasks Done with evidence links and reviewed exceptions.
- Feature-level integration and negative-path tests pass.
- Requirements, risk controls and architecture/interface traceability reviewed.

## Reviewer and approval

- Owner: TBD
- Engineering/clinical reviewers: TBD
- Approval record: TBD
