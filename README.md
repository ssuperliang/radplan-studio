# RadPlan Studio

**A proposed next-generation external-beam radiotherapy treatment planning system (TPS).**

RadPlan Studio reconsiders the planning workflow around clinical safety, reproducibility, interoperability and usability. It keeps the clinically valuable capabilities of the Monaco 6.3 baseline, retires avoidable legacy patterns (PC-to-PC patient transfers, manual beam-model folder deployment, opaque optimizer controls, print-based review), and adds modern foundations: one shared browser/desktop client, signed one-click installers, unified DICOM and custom-API ingestion, object-centric multi-dataset navigation, isolated compute workers and durable crash recovery.

> **Status: platform foundation complete — epic E1 Done, F1.1–F1.5 done, F1.6 deferred (2026-12-31).**
> The planning baseline (requirements, architecture, work breakdown) is in place and the platform-foundation features are complete: T1.1.1–T1.1.5 (monorepo layout, ASP.NET Core host, module boundaries, contract generation, capability registry), T1.2.1–T1.2.5 (shared React shell, Tauri desktop host prototype, signed installer packaging, first-run connection wizard, upgrade/rollback/repair), T1.3.1–T1.3.5 (PostgreSQL persistence and migrations, immutable artifact store, enterprise authentication, contextual authorization, secrets/encryption and threat model) and T1.4.1–T1.4.5 (multi-platform CI/release pipelines, automated test gates, digest-bound signed release evidence, clinical test dataset governance, controlled deployment workflow) are Done as of 2026-12-31, as are T1.5.1–T1.5.5 (structured logs, metrics/tracing, tamper-evident clinical audit, operational dashboards, backup/restore drills) — see [STATUS.csv](docs/WorkItems/STATUS.csv) for live task status. Epic E1 is Done as of 2026-12-31 (see the [E1 exit review](docs/WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/epic-exit-review.md)); F1.6 internal test environment deployment is Deferred — all engineering deliverables are merged on `main` and the deploy workflow re-activates on cloud-host provisioning plus `TESTENV_*` secrets configuration, with no code change required.
>
> **Designs are provisional.** The architecture, API surface and UI are working designs, not final versions; the repository is built to absorb design changes (see [design change tolerance](docs/engineering/design-change-tolerance.md)).

## Project status

| Area | State | Where |
|---|---|---|
| Functional requirements | Proposed baseline v1 — 189 requirements (`TPS-FR-001`–`TPS-FR-189`) | [Functional Requirements Specification](docs/Functional%20Requirements%20Specification.md) |
| Software architecture | Draft v0.3 for review — 25 sections, `AR-001`–`AR-012`, 22 proposed ADRs, 16 interface contracts (`IF-01`–`IF-16`) | [Software Architecture Design v0.3](docs/Software%20Architecture%20Design%20v0.3.md) |
| Work breakdown | Proposed backlog v1.0 — 5 epics, 25 features, 130 implementation tasks; F1.6 internal test environment deployment added 2026-12-31 (5 epics, 26 features, 133 tasks) | [Work Items](docs/WorkItems/README.md) |
| Tracking | Canonical status register — 164 items (F1.1–F1.5 and their tasks `Done`; F1.6 + T1.6.1–T1.6.3 `Deferred`; epic E1 `Done`) | [STATUS.csv](docs/WorkItems/STATUS.csv) · [STATUS.md](docs/WorkItems/STATUS.md) |
| Implementation | E1 Done (2026-12-31 exit review); F1.1–F1.5 Done; F1.6 Deferred — internal test environment deployment, re-activates on host provisioning + `TESTENV_*` secrets | [STATUS.csv](docs/WorkItems/STATUS.csv) |

## Scope

**In scope:** patient/course/task management, image review, registration and fusion, structure definition and contouring, prescription and clinical goals, beam setup, optimization, dose calculation, plan evaluation, physics QA, physician/physicist approval, and verified DICOM RT / OIS handoff — with photon and electron planning as the core, and adaptive, particle and AI/automation capabilities as separately gated optional modules.

**Out of scope (or intentionally not preserved):**

- Treatment delivery, machine interlock control, patient scheduling and full OIS charting — the TPS is not a delivery controller or an oncology information system.
- Reproducing Monaco's exact menu/ribbon layout, Windows file paths, local database schema or PC-to-PC transfer mechanism.
- Automatic clinical approval by AI or scripts, unvalidated deformable dose accumulation and universal biological dose equivalence.
- Forcing proton/carbon and online adaptive workflows into the first release — they remain separately commissioned capability packages.

See [Functional Requirements Specification §1 and §4](docs/Functional%20Requirements%20Specification.md) for the full scope statement.

## Architecture at a glance

One product, one monorepo, one authoritative clinical domain model: a **modular monolith** ASP.NET Core backend with **isolated compute workers** for heavy or GPU-bound numerical work.

| Layer | Technology (proposed) |
|---|---|
| Client | React + TypeScript, shared between browser and desktop; WebGL2 with evaluated WebGPU; desktop shell prototyped with Tauri (fallback: .NET WebView host) |
| Application server | ASP.NET Core / .NET — clinical modules, import/connectors, durable job coordinator, workspace service, audit and release gates |
| Persistence | PostgreSQL (transactional clinical metadata, revisions, job state) + S3-compatible object storage (immutable artifacts, images, dose) |
| Compute | Isolated CPU/GPU worker processes hosting native C++/CUDA engines behind a versioned ABI |
| Operations | Serilog structured logs, OpenTelemetry traces/metrics, separate tamper-evident clinical audit |

**Module boundaries:** patient/course/identity reconciliation · imaging, DICOM and registration · structures and geometry · prescription, planning, beam/machine models · dose, optimization and provenance · evaluation, QA, approval and export · workspace, navigation, collaboration and recovery · commissioning, capability gating and configuration · interoperability, automation and optional adaptive/particle modules. Modules communicate through explicit interfaces and a transactional outbox — no Kafka/RabbitMQ by default.

**Deployment modes:** connected desktop (preferred clinical deployment) · browser · optional standalone desktop · on-prem OCI containers · scaled compute (multiple workers). Kubernetes is not required.

Full detail: [Software Architecture Design v0.3](docs/Software%20Architecture%20Design%20v0.3.md).

## Work breakdown

| Epic | Focus | Features | Tasks | Primary outcome |
|---|---|---:|---:|---|
| [E1](docs/WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/epic.md) | Platform, Deployment and Engineering Foundation | 5 | 25 | Deployable, secure, observable product foundation |
| [E2](docs/WorkItems/work-items/E2-clinical-data-interoperability-and-workspace/epic.md) | Clinical Data, Interoperability and Workspace | 5 | 26 | Canonical clinical repository and recoverable navigation |
| [E3](docs/WorkItems/work-items/E3-client-rendering-imaging-and-contouring/epic.md) | Client Rendering, Imaging and Contouring | 5 | 27 | Low-latency client-side visualization and contouring |
| [E4](docs/WorkItems/work-items/E4-planning-computation-and-clinical-decision-workflow/epic.md) | Planning, Computation and Clinical Decision Workflow | 5 | 27 | Validated planning, computation and clinical release |
| [E5](docs/WorkItems/work-items/E5-advanced-workflows-verification-and-product-hardening/epic.md) | Advanced Workflows, Verification and Product Hardening | 5 | 25 | Advanced modules and release qualification |
| **Total** | | **25** | **130** | |

Every task file defines scope and non-goals, dependencies, constraints, acceptance criteria, test plan and required evidence. Status vocabulary: `Ready` → `In progress` → `Review` → `Done` (plus `Blocked` / `Deferred`).

**Tracking rules**

1. `STATUS.csv` is the canonical tracker; change the item status there with owner, date and blocker/evidence reference.
2. Keep the matching Markdown work item's `Status` field synchronized, then regenerate `STATUS.md`.
3. Mark a feature `Done` only after all child tasks are `Done` and feature integration evidence is accepted.
4. Mark an epic `Done` only after all features are `Done` and epic exit evidence is accepted.
5. A task in `Review` requires test evidence and a reviewer; blocked/deferred items require a rationale.
6. **Before a feature starts**, perform a feature entry review: compare the current design and completed work with the feature's goals, and record any design, requirement or task changes in `entry-review.md` before the first task begins. See [feature entry review](docs/engineering/feature-entry-review.md).

## Suggested delivery sequence

1. **Platform foundation** — monorepo, server host, React shell, desktop packaging proof of concept, PostgreSQL/object storage, authentication, logging, CI (E1).
2. **Ingestion and navigation vertical slice** — DICOM folder import first, then DIMSE/DICOMweb/custom API; patient identity reconciliation, multiple series/RTSS/plans, direct navigation and basic MPR/overlays (E2, E3.1–F3.2).
3. **Clinical persistence** — immutable revisions, typed references, dependency invalidation, concurrent editing, workspace recovery and audit (E2/F2.1, F2.5).
4. **Planning slice** — beam/machine models, native compute boundary, dose and optimization jobs, DVH, review and QA (E4).
5. **Clinical release** — approvals, DICOM RT export, OIS receiver reconciliation, backup/restore and failure testing (E4/F4.5, E2/F2.3).
6. **Advanced packages** — automation/AI, adaptive and particle planning, each separately validated (E5).

The critical path and the early proof-of-concept exit criteria are in the [implementation backlog](docs/WorkItems/references/implementation-backlog.md) and [architecture §14](docs/Software%20Architecture%20Design%20v0.3.md).

## Build from a clean checkout

Prerequisites: .NET SDK 10.0.1xx or later (see `global.json`), plus Node.js 22 and pnpm 12 for the client workspace.

```bash
dotnet build RadPlanStudio.slnx -c Release
dotnet test RadPlanStudio.slnx -c Release

# Run the server host (http://localhost:5080)
dotnet run --project apps/server/RadPlan.Server.csproj

# JavaScript workspace (contracts client + shared React shell)
pnpm install --frozen-lockfile
pnpm build
pnpm test

# Refresh the OpenAPI snapshot and regenerate the TypeScript client
RADPLAN_UPDATE_OPENAPI_SNAPSHOT=1 dotnet test tests/contract/RadPlan.Server.ContractTests/RadPlan.Server.ContractTests.csproj -c Release
pnpm --filter @radplan/contracts-client generate
```

The workspace contains the generated TypeScript client (`@radplan/contracts-client`) and shared React shell (`@radplan/web`); run the latter with `pnpm --filter @radplan/web dev`; the Tauri host prototype is `@radplan/desktop` (see [ADR-023](docs/adr/ADR-023-desktop-host-prototype.md)). See [docs/engineering/repository-layout.md](docs/engineering/repository-layout.md) for the toolchain and layout details, [apps/server/README.md](apps/server/README.md) for the host endpoints and configuration, and [docs/architecture/api-contract-conventions.md](docs/architecture/api-contract-conventions.md) for errors, IDs, units, pagination and the contract generation workflow.

## Repository layout

```text
apps/         web client · desktop host · server host · compute worker
src/          BuildingBlocks · Contracts (RadPlan.Contracts) · Modules · Infrastructure
native/       geometry · imaging · registration · optimization · dose
connectors/   dicom-folder · dimse · dicomweb · custom-api
tests/        unit · integration · contract · clinical-regression · performance · security · recovery · end-to-end
deployment/   containers · observability · operations · release · desktop-installers · on-prem
docs/         requirements and architecture · WorkItems/ · engineering/ · adr/ · risk-controls/ · verification/
tools/        repository automation
```

Directories belonging to later work items contain a `.gitkeep` placeholder. The annotated layout, toolchain and ownership rules are in [docs/engineering/repository-layout.md](docs/engineering/repository-layout.md); the eight module boundaries and their enforced dependency matrix are in [docs/architecture/module-boundaries.md](docs/architecture/module-boundaries.md); capability gating by licence, commissioning and region is in [docs/architecture/capability-registry.md](docs/architecture/capability-registry.md); API contract conventions and generation are in [docs/architecture/api-contract-conventions.md](docs/architecture/api-contract-conventions.md); the desktop host decision/platform matrix is in [ADR-023](docs/adr/ADR-023-desktop-host-prototype.md); the shared shell conventions are in [docs/architecture/client-shell.md](docs/architecture/client-shell.md), first-run setup in [docs/architecture/connection-setup.md](docs/architecture/connection-setup.md), version/upgrade rules in [docs/architecture/versioning-and-upgrades.md](docs/architecture/versioning-and-upgrades.md), persistence and schema rules in [docs/architecture/persistence.md](docs/architecture/persistence.md), immutable artifact storage in [docs/architecture/artifacts.md](docs/architecture/artifacts.md), authentication and session security in [docs/architecture/security.md](docs/architecture/security.md), roles, scoped grants and permission gates in [docs/architecture/authorization.md](docs/architecture/authorization.md), secrets, field encryption, certificates and artifact access in [docs/architecture/secrets-and-encryption.md](docs/architecture/secrets-and-encryption.md), the platform security threat model and control-to-test mapping in [docs/security/threat-model.md](docs/security/threat-model.md), CI/CD, build metadata and release evidence in [docs/architecture/release-pipeline.md](docs/architecture/release-pipeline.md), dataset lifecycle, manifest schema and synthetic PHI-free fixtures in [docs/engineering/test-dataset-governance.md](docs/engineering/test-dataset-governance.md), controlled promotion states, roles, separation of duties and audit ingest in [docs/engineering/controlled-deployment.md](docs/engineering/controlled-deployment.md), release bundle/SBOM/signing/promotion hooks in [deployment/release/README.md](deployment/release/README.md); the rules that keep architecture, API and UI changes cheap are in [docs/engineering/design-change-tolerance.md](docs/engineering/design-change-tolerance.md), and the pre-implementation review required for every feature is in [docs/engineering/feature-entry-review.md](docs/engineering/feature-entry-review.md); the target product tree is defined in [architecture §12](docs/Software%20Architecture%20Design%20v0.3.md).

The documents baseline remains:

```text
docs/
  Functional Requirements Specification.md     # TPS-FR-001–189 baseline
  Software Architecture Design v0.3.md         # architecture proposal and execution boundaries
  WorkItems/
    README.md                                  # how the work-item tree is organised
    STATUS.csv                                 # canonical tracker (160 rows)
    STATUS.md                                  # human-readable rollup
    references/implementation-backlog.md       # backlog v1.0 with deliverables and acceptance
    templates/                                 # epic / feature / task templates
    work-items/
      E1-.../ .../ ...                         # epic.md → feature.md → T#.#.# task files
```

## Document conventions

- `TPS-FR-###` — functional requirement (`shall` statement with acceptance focus); priorities `P0`/`P1`/`P2`, module labels `Core` / `Adaptive` / `Particle` / `Automation` / `Platform`, origin labels `B` (Monaco baseline) / `M` (modernized) / `N` (new).
- `AR-###` — architecture requirement; `ADR-###` — proposed architecture decision record; `IF-##` — interface contract.
- `E#` epic → `F#.#` feature → `T#.#.#` task.
- Requirement references in the backlog are feature-level starting points; refine exact requirement revisions and risk links before design baseline approval.

## Notices

- The documents in this repository are **proposed planning baselines** subject to change, not approved medical-device design inputs, and they do not establish regulatory compliance. Clinical use requires design controls, risk management, commissioned models, independent verification, usability validation and any required regulatory clearance.
- Nothing in this repository is a patient-specific clinical instruction.
- No license file is currently included in this repository.
