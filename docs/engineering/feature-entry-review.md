# Feature Entry Review

**Status:** working agreement (2026-12-31)  
**Applies to:** every feature (`F#.#`) before its first implementation task starts  
**Related:** [design change tolerance](design-change-tolerance.md) · [work items](../WorkItems/README.md) · [feature template](../WorkItems/templates/feature.template.md) · [implementation backlog](../WorkItems/references/implementation-backlog.md)

## Principle

The backlog is a starting hypothesis, not a fixed specification. No feature starts implementation from its original scope text alone.

Before the first task of a feature moves to `In progress`, perform a **feature entry review**: re-read the current design and the work actually completed, compare both against the feature's objective, and decide whether the design, requirements or task breakdown need to change. A feature that still fits proceeds unchanged; a feature whose assumptions no longer hold is corrected **before** code is written, not discovered halfway through.

This is the regular point at which [design change tolerance](design-change-tolerance.md) is exercised. The review is lightweight for a small feature (a short record is enough) but is never skipped.

## Timing

- Perform once per feature after its prerequisite features/tasks are `Done` and the feature is authorized to start, but **before** the first child task starts.
- Repeat if material new information appears during the feature (for example a prerequisite changes, a contract proves unsuitable, or scope shifts).
- Keep the review separate from implementation: the review record and its resulting design/requirement/task edits are committed before the first task commit.

## Inputs

1. **Current design** — relevant sections of [architecture v0.3](../Software%20Architecture%20Design%20v0.3.md), accepted ADRs, and the architecture docs that cover the feature (module boundaries, API contract conventions, capability registry, client shell, connection setup, versioning and upgrades, and so on), plus the current OpenAPI snapshot and generated TypeScript client.
2. **Completed work** — code and tests from prior features, task evidence files, `STATUS.csv`, deferred items and release gates, and known technical debt or gaps recorded along the way.
3. **The next feature** — `feature.md` (objective, scope, deliverables, dependencies, acceptance), all child task files, referenced `TPS-FR` requirements, risk controls, and the matching entry in the implementation backlog.
4. **Cross-cutting constraints** — clinical safety, security, interoperability, regulatory evidence and the repository's design-change rules.

## Review questions

- **Goal fit** — Do the deliverables still achieve the objective and satisfy the referenced requirements? Are any requirements missing, ambiguous or outdated?
- **Design fit** — Do the current architecture, API, data model, module boundaries, capability gates, authentication/authorization and UI shell support the feature? What gaps or mismatches exist?
- **Reuse and simplification** — Which existing building blocks, contracts, patterns or tests should be reused, extended or retired? Is any planned work now redundant?
- **Dependencies and sequencing** — Are prerequisites actually `Done` and usable? Is the task order correct? Should tasks be split, merged, added, deferred or re-scoped?
- **Interface impact** — Will contracts, OpenAPI paths/schemas, generated clients or shared types change? Is the change additive and compatible within the current contract version, or does it need a version decision?
- **Safety, security and clinical controls** — What are the failure modes, least-privilege boundaries, audit requirements, validation rules and fail-closed behaviours? Is anything missing from the task files?
- **Testability and evidence** — Are acceptance criteria and test oracles concrete and measurable? Which evidence can be produced in this environment, and which remains a release gate?
- **Documentation and tracking** — Which architecture, engineering, requirement, task, feature and status documents must change as a result?

## Decisions and outputs

Every feature entry review produces a record at `entry-review.md` inside the feature folder, linked from `feature.md`. The record states the date, reviewer, inputs reviewed (commit or document revision), findings and the decision.

Use one or more decision classes:

| Decision | Required follow-up before implementation |
|---|---|
| **No change** | Record the confirmation in `entry-review.md`; proceed with the existing plan. |
| **Design change** | Record an ADR or update the design doc per [design change tolerance](design-change-tolerance.md); update affected task files and interfaces. |
| **Requirement change** | Update the [Functional Requirements Specification](../Functional%20Requirements%20Specification.md) (or record the approved revision), then update the backlog, feature and task references. Never change requirements silently in code. |
| **Task/scope change** | Update `feature.md` and task files; if tasks are added, removed or deferred, record the rationale and update the tracker and rollups. |
| **Deferral or blocker** | Record in `STATUS.csv` with owner, date and rationale; keep the feature `Ready`/`Blocked` rather than starting partial work. |

The resulting edits are committed **before** the first implementation task:

1. `entry-review.md` added and linked from `feature.md`.
2. `feature.md` updated (scope, deliverables, dependencies, tasks, acceptance) where the review changed them.
3. Affected task files updated; new tasks created from the task template where needed.
4. Design/architecture docs and ADRs updated for design changes; contract snapshot and generated client regenerated when interfaces change.
5. Requirements and traceability updated for requirement changes.
6. `STATUS.csv`, `STATUS.md` and README counts updated for status/scope changes; the feature becomes `In progress` when its first task starts.

Suggested commit message for the review record (combined with any resulting docs edits): `docs: feature entry review for F#.#`.

## Gate

- A feature's first task may enter `In progress` only when `feature.md` links a completed `entry-review.md`.
- The feature-end review checks that each entry-review decision was implemented or explicitly superseded and recorded.
- There is no size exception: even a docs-only or single-task feature gets a short entry review. The point is to look at the current design and completed work before committing to the next block of work.

## Record template

```markdown
# Feature Entry Review: F#.# <Title>

**Date:** YYYY-MM-DD  
**Reviewer:** @owner  
**Baseline reviewed:** <commit / architecture revision / OpenAPI snapshot>

## Inputs reviewed
- Design docs / ADRs:
- Completed work / evidence:
- Feature and task files:

## Findings
- Goal fit:
- Design fit:
- Dependencies and reuse:
- Interface impact:
- Safety, security and clinical controls:
- Testability and evidence:
- Documentation and tracking:

## Decisions
- [ ] No change
- [ ] Design change — ADR / docs:
- [ ] Requirement change — TPS-FR / spec update:
- [ ] Task/scope change — tasks/tracker updates:
- [ ] Deferral / blocker — rationale:

## Resulting edits
- Files changed before implementation:
- Follow-ups or release gates:
```
