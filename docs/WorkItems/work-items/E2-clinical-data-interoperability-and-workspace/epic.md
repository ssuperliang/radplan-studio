# Epic E2: Clinical Data, Interoperability and Workspace

**Status:** Ready  
**Architecture baseline:** v0.3  
**Functional baseline:** TPS-FR-001–189 (applicability by module)

## Outcome and scope

Deliver the clinical data, interoperability and workspace workstream as part of the Modern TPS product architecture. Clinical deployment is conditional on risk control, verification and approved release evidence.

## Features (5)

- [F2.1: Canonical clinical graph and revision model](F2.1-canonical-clinical-graph-and-revision-model/feature.md)
- [F2.2: DICOM folder and remote import](F2.2-dicom-folder-and-remote-import/feature.md)
- [F2.3: Custom API and external integration contracts](F2.3-custom-api-and-external-integration-contracts/feature.md)
- [F2.4: Object explorer and multi-dataset navigation](F2.4-object-explorer-and-multi-dataset-navigation/feature.md)
- [F2.5: Workspace persistence and crash recovery](F2.5-workspace-persistence-and-crash-recovery/feature.md)

## Cross-epic dependencies and risks

- Integrate with common domain contracts, immutable clinical revisions, authorization and CI evidence.
- Track unresolved cross-epic dependencies and interface changes in the central status register.
- Optional modalities remain independently commissioned and capability-gated.

## Epic acceptance and release evidence

- Every feature Done, reviewed and integrated.
- End-to-end demonstrator, regression results, risk traceability and deployment/operation evidence accepted.
- No outstanding critical patient safety or data integrity defect.

## Reviewer and approval

- Epic owner: TBD
- Architecture/clinical/quality approval: TBD
