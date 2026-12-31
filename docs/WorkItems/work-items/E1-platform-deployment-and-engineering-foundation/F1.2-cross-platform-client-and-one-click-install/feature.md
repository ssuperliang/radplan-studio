# Feature F1.2: Cross-platform client and one-click install

**Status:** Done  
**Progress:** T1.2.1–T1.2.5 Done — all tasks implemented and accepted 2026-12-31  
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

- All child tasks Done with evidence links and reviewed exceptions. — T1.2.1–T1.2.5 are Done (approved by @ssuperliang, 2026-12-31).
- Feature-level integration and negative-path tests pass. — Clean-clone JS workspace (contracts client 15 tests, web 31 tests, desktop 19 Node tests), all .NET suites (79 tests), typecheck and Vite production build pass. Negative paths: forbidden routes redirect to setup, incompatibility closes workspace, TLS never bypassed, unsigned/tampered packages and downgrades rejected, failed activation/rollback restores pointers, data stays byte-identical.
- Requirements, risk controls and architecture/interface traceability reviewed. — AR-001/009 and TPS-FR-165,168–178 traced in task files, ADR-023, `client-shell.md`, `connection-setup.md`, `versioning-and-upgrades.md` and installer README.

**Known limits carried as release gates:** signed/notarized artifacts and fresh-VM installs require Windows/macOS release agents; native GPU qualification is an ADR-023 hard gate; background Tauri self-update wiring is release-pipeline work (T1.4.3/F5.5). These are stated in task evidence, not silently claimed.

## Reviewer and approval

- Owner: @ssuperliang
- Engineering/clinical reviewers: @ssuperliang (engineering, 2026-12-31); clinical/physics review deferred to clinical deployment milestones (F4.1/F5.4)
- Approval record: Accepted as Done on 2026-12-31 with the understanding that architecture, APIs and UI are not final and will evolve; target-OS signing/install, native GPU qualification and background self-update remain tracked release gates (T1.4.3/F5.5). See [design change tolerance](../../../../engineering/design-change-tolerance.md).
