# Feature F2.3: Custom API and external integration contracts

**Status:** In progress  
**Entry review:** [entry-review.md](entry-review.md) — accepted 2027-01-01 (SDK v1 additive versioning; custom API maps to DicomInstanceHeader, no synthetic Part 10; capability profiles + outbound journal in imaging schema)
**Epic:** E2  
**Requirements:** TPS-FR-140-147,149  
**Architecture baseline:** v0.3, proposed

## Objective and scope

Deliver the capability **Custom API and external integration contracts** through the implementation tasks below, maintaining clinical safety and interoperability constraints.

## Deliverables and interfaces

- Deliverables and interface changes are detailed in the linked task files.
- Review applicable client/backend contracts IF-01–IF-16 and typed clinical data models from architecture v0.3.
- Provide versioned interfaces, tests, diagnostic events and documentation where applicable.

## Dependencies and risks

- Depends on relevant foundation, canonical clinical data model and approved clinical requirements.
- Risks: clinical data integrity, interoperability semantics, numerical reproducibility, security, and regression impacts as applicable.
- Resolve exact cross-feature blockers during refinement; record them in the status register.

## Tasks (5)

- [T2.3.1: Define versioned connector SDK](T2.3.1-define-versioned-connector-sdk.md)
- [T2.3.2: Implement custom API adapter](T2.3.2-implement-custom-api-adapter.md)
- [T2.3.3: Implement interface capability profiles](T2.3.3-implement-interface-capability-profiles.md)
- [T2.3.4: Implement outbound transfer journal](T2.3.4-implement-outbound-transfer-journal.md)
- [T2.3.5: Build connector security tests](T2.3.5-build-connector-security-tests.md)

## Feature acceptance and evidence

- All child tasks Done with evidence links and reviewed exceptions.
- Feature-level integration and negative-path tests pass.
- Requirements, risk controls and architecture/interface traceability reviewed.

## Reviewer and approval

- Owner: TBD
- Engineering/clinical reviewers: TBD
- Approval record: TBD
