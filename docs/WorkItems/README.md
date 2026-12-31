# Modern TPS Work Items

**Hierarchy:** 5 Epics → 26 Features → 133 Tasks.  
**Status:** Items start `Ready`; live status and evidence live in `STATUS.csv` (current: F1.1–F1.5 Done, F1.6 Deferred with accepted rationale and reactivation trigger, epic E1 Done — 2026-12-31 E1 exit review).

## Layout

- `work-items/E#-.../epic.md`: one Epic per folder.
- `work-items/E#-.../F#.#-.../feature.md`: one Feature per folder.
- `work-items/E#-.../F#.#-.../T#.#.#-....md`: one Task per file, following the supplied task template.
- `STATUS.csv`: canonical tracker for **all 164 items** (5 + 26 + 133).
- `STATUS.md`: human-readable rollup and links to epics/features.
- `templates/`: task template supplied by user and proposed feature/epic templates.
- `references/`: architecture v0.3 and implementation backlog v1.0.

## Working agreement

- Status: Ready / In progress / Review / Done; Blocked / Deferred allowed for tracking.
- Each task includes scope/non-goals, dependencies, constraints, acceptance, tests/oracle, evidence and approval.
- Requirement references are feature-level starting points; refine exact TPS-FR revision and risk links before implementation.
- **Before starting any feature**, complete a feature entry review (`entry-review.md` in the feature folder) that checks the current design and completed work against the feature's goals and records any design, requirement or task changes. The feature stays `Ready` until the review is committed; the first task may start only after it. See [feature entry review](../engineering/feature-entry-review.md) and the [template](templates/entry-review.template.md).
- Keep the CSV and file status synchronized; do not infer progress from folder existence.
