# Feature F1.1: Monorepo and modular backend

**Status:** In progress  
**Progress:** T1.1.1–T1.1.5 in review (2026-12-31) — all 5 tasks implemented  
**Epic:** E1  
**Requirements:** AR-003/004; TPS-FR-147,186  
**Architecture baseline:** v0.3, proposed

## Objective and scope

Deliver the capability **Monorepo and modular backend** through the implementation tasks below, maintaining clinical safety and interoperability constraints.

## Deliverables and interfaces

- Deliverables and interface changes are detailed in the linked task files.
- Review applicable client/backend contracts IF-01–IF-16 and typed clinical data models from architecture v0.3.
- Provide versioned interfaces, tests, diagnostic events and documentation where applicable.

## Dependencies and risks

- Depends on relevant foundation, canonical clinical data model and approved clinical requirements.
- Risks: clinical data integrity, interoperability semantics, numerical reproducibility, security, and regression impacts as applicable.
- Resolve exact cross-feature blockers during refinement; record them in the status register.

## Tasks (5)

- [T1.1.1: Create monorepo solution layout](T1.1.1-create-monorepo-solution-layout.md)
- [T1.1.2: Bootstrap ASP.NET Core host](T1.1.2-bootstrap-asp-net-core-host.md)
- [T1.1.3: Define module boundaries](T1.1.3-define-module-boundaries.md)
- [T1.1.4: Establish contract generation](T1.1.4-establish-contract-generation.md)
- [T1.1.5: Implement feature/capability registry](T1.1.5-implement-feature-capability-registry.md)

## Feature acceptance and evidence

- All child tasks Done with evidence links and reviewed exceptions.
- Feature-level integration and negative-path tests pass.
- Requirements, risk controls and architecture/interface traceability reviewed.

## Reviewer and approval

- Owner: TBD
- Engineering/clinical reviewers: TBD
- Approval record: TBD
