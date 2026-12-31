# Feature F1.1: Monorepo and modular backend

**Status:** Done  
**Progress:** T1.1.1–T1.1.5 Done (closed 2026-12-31) — foundation accepted; subsequent design changes are expected and handled as follow-up work  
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

- All child tasks Done with evidence links and reviewed exceptions. — T1.1.1–T1.1.5 are Done (approved by @ssuperliang, 2026-12-31).
- Feature-level integration and negative-path tests pass. — Clean-clone build (`dotnet build RadPlanStudio.slnx -c Release`, 0 warnings / 0 errors; `pnpm install --frozen-lockfile && pnpm build && pnpm typecheck`); 76 .NET tests (12 architecture, 21 contracts, 20 capabilities, 13 server host/gate, 10 OpenAPI contract) and 10 TypeScript tests pass; negative probes confirm forbidden module references are rejected, OpenAPI snapshot drift fails the contract test, and capability-blocked handlers never run.
- Requirements, risk controls and architecture/interface traceability reviewed. — AR-003/004 and TPS-FR-126,147,164,186 traced in task files and architecture docs: `docs/engineering/repository-layout.md`, `docs/architecture/module-boundaries.md`, `docs/architecture/api-contract-conventions.md`, `docs/architecture/capability-registry.md`.

## Reviewer and approval

- Owner: @ssuperliang
- Engineering/clinical reviewers: @ssuperliang (engineering, 2026-12-31); clinical/physics review deferred to clinical deployment milestones (F4.1/F5.4)
- Approval record: Accepted as Done on 2026-12-31 with the understanding that architecture, APIs and UI are not final and will evolve; see [design change tolerance](../../../../engineering/design-change-tolerance.md).
