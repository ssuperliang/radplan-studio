# Modern TPS Work Item Status Register

**Baseline:** backlog v1.0 / architecture v0.3  
**Status vocabulary:** Ready, In progress, Review, Done, Blocked, Deferred.  
**Initial state:** All work items Ready; no implementation completion is claimed.  
**Last updated:** 2027-01-01 — **Epic E2 In progress**: F2.1 Done (PR #139); F2.2 Done — owner adjudicated the three pending review items to the safest option (plan.import-only confirmed; large-batch async orchestration and RT-series canonical ImageSeries registration deferred with reactivation triggers, the latter must close before F2.4 Done); **F2.3 Done 2027-01-01** (owner approved) — entry review accepted, all five tasks (T2.3.1–T2.3.5) implemented on `main` one commit per task (ac280ac / 72200b4 / b117f28 / 30f45fd / cdbfd09), independent review fixes applied (8ea8852 / af50bfd / edcdeb6), both flagged design trade-offs resolved per owner direction (eeb5dc0 — destination-verification reconciliation; recorded-profile drive gate; SDK 1.1.0 optional verification capability), full regression green at eeb5dc0, CI run 53087775479 success; **F2.4 Done 2027-01-01** (owner approved, "3 个事项都按你判断的来，直接核准 Done" — all 5 tasks T2.4.1–T2.4.5 Done on main at d6ca885 / 22c591f / 9e6f3b7 / 2b576da / 8fbf71d (CI flake fix 66f0eef), schema 1.13.0, .NET 563 + web 88 + client 22 tests green, CI run 53100508093 success; owner resolved the 3 adjudication items per recommendation: F2.2 deferred RT-series trigger closed via explorer read-model series navigation, `roi` filter scoped to structure-set names, pixel/contour/dose rendering confirmed in F3.1); **F2.5 in Review 2027-01-01** (all 5 tasks T2.5.1–T2.5.5 implemented on `main` at `44ace3c` / `6784c5f` / `31a2e09` / `3d670c5` / `0a064f4`, schema 1.15.0, measured recovery fault RPO=0 and RTO 15–782 ms, local .NET 16 projects / 585 tests + web 99 + client 22 green, per-task CI runs on `main` all success up to run [53110041638](https://github.com/ssuperliang/radplan-studio/actions/runs/53110041638); 3 adjudication items in feature.md awaiting unified owner review). Epic E1 Done per [epic-exit-review.md](work-items/E1-platform-deployment-and-engineering-foundation/epic-exit-review.md).

## Rollup

| Type | Total | Ready | In progress | Review | Done | Blocked | Deferred |
|---|---:|---:|---:|---:|---:|---:|---:|
| Epic | 5 | 3 | 1 | 0 | 1 | 0 | 0 |
| Feature | 26 | 15 | 0 | 1 | 9 | 0 | 1 |
| Task | 133 | 79 | 0 | 5 | 46 | 0 | 3 |

## All epics and features

| ID | Type | Title | Status | File |
|---|---|---|---|---|
| E1 | Epic | Platform, Deployment and Engineering Foundation | Done | [E1](work-items/E1-platform-deployment-and-engineering-foundation/epic.md) |
| F1.1 | Feature | Monorepo and modular backend | Done | [F1.1](work-items/E1-platform-deployment-and-engineering-foundation/F1.1-monorepo-and-modular-backend/feature.md) |
| F1.2 | Feature | Cross-platform client and one-click install | Done | [F1.2](work-items/E1-platform-deployment-and-engineering-foundation/F1.2-cross-platform-client-and-one-click-install/feature.md) |
| F1.3 | Feature | Persistence, identity and security | Done | [F1.3](work-items/E1-platform-deployment-and-engineering-foundation/F1.3-persistence-identity-and-security/feature.md) |
| F1.4 | Feature | CI/CD, quality and release evidence | Done | [F1.4](work-items/E1-platform-deployment-and-engineering-foundation/F1.4-ci-cd-quality-and-release-evidence/feature.md) |
| F1.5 | Feature | Observability, audit and operations | Done | [F1.5](work-items/E1-platform-deployment-and-engineering-foundation/F1.5-observability-audit-and-operations/feature.md) |
| F1.6 | Feature | Internal test environment deployment | Deferred | [F1.6](work-items/E1-platform-deployment-and-engineering-foundation/F1.6-internal-test-environment-deployment/feature.md) |
| E2 | Epic | Clinical Data, Interoperability and Workspace | In progress | [E2](work-items/E2-clinical-data-interoperability-and-workspace/epic.md) |
| F2.1 | Feature | Canonical clinical graph and revision model | Done | [F2.1](work-items/E2-clinical-data-interoperability-and-workspace/F2.1-canonical-clinical-graph-and-revision-model/feature.md) |
| F2.2 | Feature | DICOM folder and remote import | Done | [F2.2](work-items/E2-clinical-data-interoperability-and-workspace/F2.2-dicom-folder-and-remote-import/feature.md) |
| F2.3 | Feature | Custom API and external integration contracts | Done | [F2.3](work-items/E2-clinical-data-interoperability-and-workspace/F2.3-custom-api-and-external-integration-contracts/feature.md) |
| F2.4 | Feature | Object explorer and multi-dataset navigation | Done | [F2.4](work-items/E2-clinical-data-interoperability-and-workspace/F2.4-object-explorer-and-multi-dataset-navigation/feature.md) |
| F2.5 | Feature | Workspace persistence and crash recovery | Review | [F2.5](work-items/E2-clinical-data-interoperability-and-workspace/F2.5-workspace-persistence-and-crash-recovery/feature.md) |
| E3 | Epic | Client Rendering, Imaging and Contouring | Ready | [E3](work-items/E3-client-rendering-imaging-and-contouring/epic.md) |
| F3.1 | Feature | Display manifests, chunk streaming and cache | Ready | [F3.1](work-items/E3-client-rendering-imaging-and-contouring/F3.1-display-manifests-chunk-streaming-and-cache/feature.md) |
| F3.2 | Feature | 2D/3D medical image viewer | Ready | [F3.2](work-items/E3-client-rendering-imaging-and-contouring/F3.2-2d-3d-medical-image-viewer/feature.md) |
| F3.3 | Feature | Registration and spatial geometry | Ready | [F3.3](work-items/E3-client-rendering-imaging-and-contouring/F3.3-registration-and-spatial-geometry/feature.md) |
| F3.4 | Feature | RTSS contour editing and structure lifecycle | Ready | [F3.4](work-items/E3-client-rendering-imaging-and-contouring/F3.4-rtss-contour-editing-and-structure-lifecycle/feature.md) |
| F3.5 | Feature | Dose/beam visualization and comparison | Ready | [F3.5](work-items/E3-client-rendering-imaging-and-contouring/F3.5-dose-beam-visualization-and-comparison/feature.md) |
| E4 | Epic | Planning, Computation and Clinical Decision Workflow | Ready | [E4](work-items/E4-planning-computation-and-clinical-decision-workflow/epic.md) |
| F4.1 | Feature | Prescription, protocols and machine commissioning | Ready | [F4.1](work-items/E4-planning-computation-and-clinical-decision-workflow/F4.1-prescription-protocols-and-machine-commissioning/feature.md) |
| F4.2 | Feature | Compute worker and durable orchestration | Ready | [F4.2](work-items/E4-planning-computation-and-clinical-decision-workflow/F4.2-compute-worker-and-durable-orchestration/feature.md) |
| F4.3 | Feature | Dose calculation and physical modeling | Ready | [F4.3](work-items/E4-planning-computation-and-clinical-decision-workflow/F4.3-dose-calculation-and-physical-modeling/feature.md) |
| F4.4 | Feature | Optimization and automated planning | Ready | [F4.4](work-items/E4-planning-computation-and-clinical-decision-workflow/F4.4-optimization-and-automated-planning/feature.md) |
| F4.5 | Feature | Plan evaluation and clinical safety gates | Ready | [F4.5](work-items/E4-planning-computation-and-clinical-decision-workflow/F4.5-plan-evaluation-and-clinical-safety-gates/feature.md) |
| E5 | Epic | Advanced Workflows, Verification and Product Hardening | Ready | [E5](work-items/E5-advanced-workflows-verification-and-product-hardening/epic.md) |
| F5.1 | Feature | Adaptive planning workflows | Ready | [F5.1](work-items/E5-advanced-workflows-verification-and-product-hardening/F5.1-adaptive-planning-workflows/feature.md) |
| F5.2 | Feature | Optional particle planning | Ready | [F5.2](work-items/E5-advanced-workflows-verification-and-product-hardening/F5.2-optional-particle-planning/feature.md) |
| F5.3 | Feature | System interoperability and migration hardening | Ready | [F5.3](work-items/E5-advanced-workflows-verification-and-product-hardening/F5.3-system-interoperability-and-migration-hardening/feature.md) |
| F5.4 | Feature | Clinical safety, cybersecurity and usability validation | Ready | [F5.4](work-items/E5-advanced-workflows-verification-and-product-hardening/F5.4-clinical-safety-cybersecurity-and-usability-validation/feature.md) |
| F5.5 | Feature | Operational readiness and release validation | Ready | [F5.5](work-items/E5-advanced-workflows-verification-and-product-hardening/F5.5-operational-readiness-and-release-validation/feature.md) |

## Task status inventory

All 133 tasks are tracked individually in [STATUS.csv](STATUS.csv), including parent epic/feature, file path, requirement references, owner, updated date and blockers. Update the CSV as the **canonical tracker**, then regenerate this Markdown rollup to avoid divergence.

## Status maintenance

1. Change the item status in `STATUS.csv` and add owner, date and blockers/evidence reference.
2. Keep the corresponding Markdown work item `Status` field synchronized.
3. Mark a feature Done only after all child tasks are Done and feature integration evidence is accepted.
4. Mark an epic Done only after all features are Done and epic exit evidence is accepted.
5. A task in Review requires test evidence and reviewer; blocked/deferred items require a rationale.
6. Before the first task of a feature starts, complete and commit its feature entry review (`entry-review.md`); the feature stays `Ready` until the review is recorded, and any resulting design, requirement or task edits precede implementation. See [feature entry review](../engineering/feature-entry-review.md).
