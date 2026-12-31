# Feature F1.2: Cross-platform client and one-click install

**Status:** In progress  
**Progress:** T1.2.1–T1.2.3 Review (implemented 2026-12-31); T1.2.4–T1.2.5 Ready; feature-level review follows T1.2.5  
**Epic:** E1  
**Requirements:** AR-001/009; TPS-FR-168-178,165  
**Architecture baseline:** v0.3, proposed

## Objective and scope

Deliver the capability **Cross-platform client and one-click install** through the implementation tasks below, maintaining clinical safety and interoperability constraints.

## Deliverables and interfaces

- Deliverables and interface changes are detailed in the linked task files.
- Review applicable client/backend contracts IF-01–IF-16 and typed clinical data models from architecture v0.3.
- Provide versioned interfaces, tests, diagnostic events and documentation where applicable.

## Dependencies and risks

- Depends on relevant foundation, canonical clinical data model and approved clinical requirements.
- Risks: clinical data integrity, interoperability semantics, numerical reproducibility, security, and regression impacts as applicable.
- Resolve exact cross-feature blockers during refinement; record them in the status register.

## Tasks (5)

- [T1.2.1: Bootstrap shared React shell](T1.2.1-bootstrap-shared-react-shell.md)
- [T1.2.2: Prototype desktop host](T1.2.2-prototype-desktop-host.md)
- [T1.2.3: Package signed installers](T1.2.3-package-signed-installers.md)
- [T1.2.4: Implement first-run connection wizard](T1.2.4-implement-first-run-connection-wizard.md)
- [T1.2.5: Implement upgrade, rollback and repair](T1.2.5-implement-upgrade-rollback-and-repair.md)

## Feature acceptance and evidence

- All child tasks Done with evidence links and reviewed exceptions.
- Feature-level integration and negative-path tests pass.
- Requirements, risk controls and architecture/interface traceability reviewed.

## Reviewer and approval

- Owner: TBD
- Engineering/clinical reviewers: TBD
- Approval record: TBD
