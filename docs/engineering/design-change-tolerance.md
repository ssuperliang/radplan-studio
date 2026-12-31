# Design Change Tolerance

**Status:** working agreement (2026-12-31)
**Applies to:** every architecture, API and UI design produced in this repository
**Related:** [repository layout](repository-layout.md) · [module boundaries](../architecture/module-boundaries.md) · [API contract conventions](../architecture/api-contract-conventions.md) · [capability registry](../architecture/capability-registry.md)

## Principle

The current architecture (v0.3), API surface (OpenAPI v1), capability catalog and client UI are **working designs, not final versions**. The project is expected to absorb design changes continuously — including changes to module boundaries, contract shapes, endpoint paths, workflow steps and screens — without large rewrites, lost evidence or broken clinical safety controls.

A design decision is provisional until it is explicitly baselined for a release. Nothing in the repository should make a provisional decision expensive to reverse.

## How the repository stays change-tolerant

| Mechanism | What it protects | Where |
|---|---|---|
| Modular monolith with contract-only cross-module references | Module boundaries and ownership can change without untangling implementation code | `src/Contracts`, `src/Modules/*/RadPlan.Modules.*.Contracts`, [module boundaries](../architecture/module-boundaries.md) |
| Architecture tests over project and compiled-assembly reference graphs | A boundary change is an explicit, reviewed edit to the dependency matrix — never silent drift | `tests/unit/RadPlan.Architecture.Tests` |
| OpenAPI v1 snapshot plus generated TypeScript client | API shape changes are visible as a deliberate diff; client and server stay in step | `src/Contracts/openapi/radplan-api-v1.json`, `@radplan/contracts-client`, [API conventions](../architecture/api-contract-conventions.md) |
| Stable error, ID, pagination and units conventions | Endpoint redesign does not leak into client error handling or identity semantics | [API conventions](../architecture/api-contract-conventions.md) |
| Capability registry as site configuration and read model | Enabling/blocking modalities, engines and workflows changes through data and catalog entries, not scattered code branches | [capability registry](../architecture/capability-registry.md) |
| Server-side capability gate shared with the UI gate | UI changes cannot accidentally expose a blocked workflow; safety controls travel with the capability key | `RadPlan.Capabilities`, `createCapabilityGate` |
| Separate client package (`@radplan/contracts-client`) and shell (`apps/web`) | UI framework, component structure and screens can be reworked without touching server contracts | `src/Contracts/RadPlan.Contracts.Client`, `apps/web` |
| Layered tests (unit, contract, integration) | Refactors are checked by behaviour and contract conformance rather than by internal structure | `tests/` |

## Rules when a design change arrives

1. **Record the decision before the diff.** Add or update an ADR in `docs/adr/` (or the relevant design doc) stating what changes, why, what supersedes it and which work items are affected. For early-provisional changes, an ADR entry plus the commit message is sufficient; for changes affecting clinical safety controls, authorization or contracts, the record is mandatory.
2. **Change the contract first, then regenerate.** Edit the contract/endpoint, refresh the OpenAPI snapshot (`RADPLAN_UPDATE_OPENAPI_SNAPSHOT=1`) and regenerate the TypeScript client in the same change. Never hand-edit `schema.d.ts` or relax the snapshot drift test.
3. **Make boundary changes explicit.** If a module gains or loses a dependency, update the documented matrix and the architecture tests together, with a rationale. Do not weaken a test to make a change pass.
4. **Preserve compatibility within a contract version unless a version bump is intentional.** Additive fields and endpoints are preferred; removing or renaming fields or paths requires an OpenAPI version decision and client regeneration.
5. **Keep clinical rules out of presentation layers.** Safety-relevant gating, validation and provenance stay server-side or in shared contract logic; UI screens consume them. A UI redesign must not require re-implementing a safety rule.
6. **Update every affected tracker entry and doc in the same commit.** Task status, evidence, `STATUS.csv`, the feature/epic rollups and the relevant architecture/engineering docs are part of the change, not follow-up work.
7. **Mark superseded work, don't hide it.** When a later change replaces an accepted design, keep the earlier evidence and add a superseding note (ADR link or task note) so traceability survives.
8. **Re-run the full gate.** Clean build, all .NET and TypeScript tests, and the contract snapshot test are the minimum local gate for any design change.

## What is deliberately deferred or replaceable

- **Architecture v0.3** — proposed baseline; ADR-001–ADR-022 are proposals and may be revised or replaced.
- **API v1** — first contract; fields, endpoints and capability keys may be added, reshaped or versioned as clinical workflows are elaborated.
- **UI** — the React shell (T1.2.1) establishes structure and design tokens only; component libraries, navigation layout and screen flows are expected to change.
- **Persistence and identity** — provider schemas and auth integration (F1.3) are hidden behind module interfaces; migrations are additive unless explicitly re-baselined.
- **Capability catalog** — keys and evaluation rules may grow with commissioned modalities and workflows; the registry evaluates a documented catalog rather than hard-coded flags.

## Feature entry review

Every feature starts with an explicit [feature entry review](feature-entry-review.md): the current design and completed work are compared against the feature's goals, and design, requirement or task changes are decided and applied **before** the first implementation task. The resulting changes follow the rules above; the review record (`entry-review.md` in the feature folder) is committed with every affected tracker and design document.

## Review triggers

A change requires explicit reviewer attention when it touches: module dependency direction, the OpenAPI snapshot or shared contract types, capability gating or authorization, clinical data provenance/immutability, or anything already baselined for a release. Cosmetic UI and internal refactoring changes still follow rules 2 and 8 where contracts are touched, but do not need an ADR.
