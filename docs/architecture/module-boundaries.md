# Module boundaries

**Status:** Baseline — established by [T1.1.3](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.1-monorepo-and-modular-backend/T1.1.3-define-module-boundaries.md) (2026-12-31).  
**Sources:** [Software Architecture Design v0.3](../Software%20Architecture%20Design%20v0.3.md) §2.1 (internal module boundaries), §12 (monorepo layout); AR-003/004.  
**Executable form:** [ModuleBoundaries.cs](../../tests/unit/RadPlan.Architecture.Tests/ModuleBoundaries.cs) and [ModuleBoundaryRules.cs](../../tests/unit/RadPlan.Architecture.Tests/ModuleBoundaryRules.cs). If this page and the test disagree, the test wins and this page must be corrected.

## Module set

The backend is a modular monolith. Each module is split into two assemblies:

- `RadPlan.Modules.<Name>.Contracts` — the **public** application boundary: interfaces, DTOs, events and error codes other modules and the host may use.
- `RadPlan.Modules.<Name>` — the **implementation**: domain invariants, persistence and handlers. It is only referenced by composition roots (`apps/server`) and its own tests.

| Module | Contracts project | Implementation project | Owns (invariant) | May reference contracts of |
|---|---|---|---|---|
| Patient | `src/Modules/Patient/RadPlan.Modules.Patient.Contracts` | `src/Modules/Patient/RadPlan.Modules.Patient` | Patient, course and task identity and reconciliation | — (only `RadPlan.Contracts`) |
| Imaging | `src/Modules/Imaging/RadPlan.Modules.Imaging.Contracts` | `src/Modules/Imaging/RadPlan.Modules.Imaging` | Imaging series, DICOM instances, registration and image geometry | Patient |
| Structures | `src/Modules/Structures/RadPlan.Modules.Structures.Contracts` | `src/Modules/Structures/RadPlan.Modules.Structures` | Structure sets, contour definitions and derived geometry | Patient, Imaging |
| Planning | `src/Modules/Planning/RadPlan.Modules.Planning.Contracts` | `src/Modules/Planning/RadPlan.Modules.Planning` | Prescription, beam and machine models, plan intent and planning workflow | Patient, Structures |
| Dose | `src/Modules/Dose/RadPlan.Modules.Dose.Contracts` | `src/Modules/Dose/RadPlan.Modules.Dose` | Dose calculation, optimization and calculation provenance | Patient, Planning |
| Approval | `src/Modules/Approval/RadPlan.Modules.Approval.Contracts` | `src/Modules/Approval/RadPlan.Modules.Approval` | Plan evaluation, QA, approval gates and release decisions | Patient, Planning, Dose |
| Interoperability | `src/Modules/Interoperability/RadPlan.Modules.Interoperability.Contracts` | `src/Modules/Interoperability/RadPlan.Modules.Interoperability` | Import/export (DICOM folder, DIMSE, DICOMweb, custom API) mapped onto clinical contracts | Patient, Imaging, Structures, Planning, Dose, Approval |
| Workspace | `src/Modules/Workspace/RadPlan.Modules.Workspace.Contracts` | `src/Modules/Workspace/RadPlan.Modules.Workspace` | Workspace navigation, sessions, collaboration and crash recovery | Patient, Imaging, Structures, Planning, Dose, Approval |

The dependency order is acyclic: `Patient → Imaging → Structures → Planning → Dose → Approval`, with Interoperability and Workspace as leaf consumers that may read all clinical contracts. A module never depends on Workspace or Interoperability contracts.

## Dependency matrix

Rows may reference columns marked `C` (contracts only). Empty means no reference at all.

| Consumer ↓ / Provider → | Patient | Imaging | Structures | Planning | Dose | Approval | Interoperability | Workspace |
|---|---|---|---|---|---|---|---|---|
| Patient | — | | | | | | | |
| Imaging | C | — | | | | | | |
| Structures | C | C | — | | | | | |
| Planning | C | | C | — | | | | |
| Dose | C | | | C | — | | | |
| Approval | C | | | C | C | — | | |
| Interoperability | C | C | C | C | C | C | — | |
| Workspace | C | C | C | C | C | C | | — |

## Rules (enforced)

1. **Contracts are the only public surface.** A `*.Contracts` project may reference only `RadPlan.Contracts` and the `*.Contracts` projects listed in the matrix above. It may never reference any implementation project — including its own.
2. **Implementations never see each other.** A `RadPlan.Modules.<Name>` project may reference `RadPlan.Contracts`, its own `*.Contracts`, and the dependency `*.Contracts` listed in the matrix. It may never reference another module's implementation, any `apps/` host, `src/Infrastructure`, `native/`, `connectors/` or a test project.
3. **No shared-state shortcuts.** No module modifies another module's tables behind that module's invariants. Cross-module reads/writes go through contract interfaces (synchronous in-process calls for ordinary operations), domain events for local coordination, and a transactional outbox for durable external effects. Kafka/RabbitMQ are not added by default (architecture §2.1).
4. **Composition roots wire implementations.** `apps/server` (and `apps/compute-worker` when it exists) are the only places that reference implementation projects; they resolve modules through their contract interfaces.
5. **Shared primitives live in `RadPlan.Contracts`.** Stable identifiers, units/frame-of-reference descriptors, error envelopes, pagination and the `IModule`/`ModuleDescriptor` marker used by all module contracts belong there — not in a module.

## Enforcement

[`tests/unit/RadPlan.Architecture.Tests`](../../tests/unit/RadPlan.Architecture.Tests) fails the build when a rule is violated. It checks two views of the same matrix:

- **Project view** — parses every `*.csproj` `ProjectReference` in the repository and evaluates the graph against `ModuleBoundaries.All`. This is the primary guard: it catches a bad reference even when no type from the target is used yet.
- **Assembly view** — inspects the compiled module assemblies' `AssemblyName` references, catching a hand-edited binary reference path or a project file that bypasses the parser.

The rule engine is pure (graph in, violations out) and is also tested against synthetic graphs that must fail: contracts → undeclared contract, contracts → implementation, implementation → another implementation, implementation → transitively allowed module's implementation, implementation → host project, and a missing module project.

```bash
dotnet test tests/unit/RadPlan.Architecture.Tests/RadPlan.Architecture.Tests.csproj -c Release
```

## Current state (T1.1.3)

The module projects contain **boundary scaffolding only**; no clinical behaviour exists yet:

- Each `*.Contracts` project contains `I<Name>Module : IModule` — the single entry point later features extend with operations, DTOs and events.
- Each implementation project contains `<Name>Module` publishing a `ModuleDescriptor` (name, implementation assembly, responsibility).
- No persistence, HTTP endpoints, authorization or DICOM handling exists in the modules yet; those arrive with their features (E2–E4). The host (`apps/server`) does not reference module implementations yet — wiring is a later composition step.

## Changing boundaries

A boundary change is an architecture change, not a refactor:

1. Agree the dependency direction (and confirm it keeps the graph acyclic) — record the rationale in the relevant ADR or work item.
2. Update the matrix on this page and `ModuleBoundaries.All` in the same commit.
3. Add or remove projects and solution entries; remove the `ModuleBoundary` and test assembly instances for retired modules.
4. Run the architecture tests; the compiled-assembly view must stay green.

To add a module: create `<Name>/RadPlan.Modules.<Name>.Contracts` and `<Name>/RadPlan.Modules.<Name>` under `src/Modules/`, add both to `RadPlanStudio.slnx`, add a `ModuleBoundary` entry, register the new assemblies/instances in `ModuleBoundaryTests`, and update this page.
