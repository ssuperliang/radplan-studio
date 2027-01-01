# Feature F2.4: Object explorer and multi-dataset navigation

**Status:** Done  
**Epic:** E2  
**Requirements:** TPS-FR-002,014-015,095,168-174  
**Architecture baseline:** v0.3, proposed

## Objective and scope

Deliver the capability **Object explorer and multi-dataset navigation** through the implementation tasks below, maintaining clinical safety and interoperability constraints.

## Deliverables and interfaces

- Deliverables and interface changes are detailed in the linked task files.
- Review applicable client/backend contracts IF-01–IF-16 and typed clinical data models from architecture v0.3.
- Provide versioned interfaces, tests, diagnostic events and documentation where applicable.

## Dependencies and risks

- Depends on relevant foundation, canonical clinical data model and approved clinical requirements.
- Risks: clinical data integrity, interoperability semantics, numerical reproducibility, security, and regression impacts as applicable.
- Resolve exact cross-feature blockers during refinement; record them in the status register.

## Tasks (5)

- [T2.4.1: Build patient/course explorer](T2.4.1-build-patient-course-explorer.md) — Done (`d6ca885`)
- [T2.4.2: Implement object-centric routing](T2.4.2-implement-object-centric-routing.md) — Done (`22c591f`)
- [T2.4.3: Implement multi-view workspace](T2.4.3-implement-multi-view-workspace.md) — Done (`9e6f3b7`)
- [T2.4.4: Implement search and filters](T2.4.4-implement-search-and-filters.md) — Done (`2b576da`, `66f0eef`)
- [T2.4.5: Implement navigation state and saved views](T2.4.5-implement-navigation-state-and-saved-views.md) — Done (`8fbf71d`)

## Implementation summary (2027-01-01)

All five tasks implemented on `main`, one commit per task; submitted in **Review** and approved
**Done** by owner @ssuperliang on 2027-01-01. No clinical object, revision, approval, dose result or active
plan is created or mutated by this feature.

| Interface | Contract | Permission / guard |
|-----------|----------|--------------------|
| `GET /api/v1/explorer/patients` | patient list with identifiers and demographics (IF-01) | `patient.read` |
| `GET /api/v1/explorer/patients/{patientId}` | courses, studies, series, objects, relations, warnings, unfiled objects (IF-01/IF-07) | `patient.read` |
| `GET /api/v1/explorer/search` | modality, date range, ROI/structure set, plan, approval, source, identifier, query | `patient.read`, input validation |
| `GET /api/v1/explorer/patients/{patientId}/objects/{objectId}[/revisions/{revisionId}]` | exact revision identity, hashes, provenance and touching relations (IF-05 intent) | `patient.read` + `plan.read`, patient/object/revision scoping |
| `GET /api/v1/workspaces?patientId=`; `GET/PUT /api/v1/workspaces/{id}` | versioned UI navigation snapshot (IF-15) | `patient.read` + `plan.read`, owner isolation, strong `If-Match`, optional `Idempotency-Key` |

Schema version advanced to **1.13.0** (`workspace.workspace_snapshots`). OpenAPI v1 snapshot and
the generated TypeScript client were regenerated after every contract addition; contract tests
assert path coverage and bearer protection.

Frontend routes: `/patients` (search + patient/course explorer), `/patients/:patientId/objects/:objectId`
and `.../revisions/:revisionId` (object-centric deep links with display intent),
`/patients/:patientId/workspace` (multi-view workspace + navigation state controls). All clinical
views fail closed without a bearer token and gate on server-issued permissions. Pixel/contour/dose
rendering is explicitly deferred to the F3.1 display-manifest pipeline; the workspace pins object,
revision, frame of reference, coordinate units (mm) and validated registration state without
fabricating clinical content.

## Feature acceptance and evidence

- All five child tasks implemented on `main` with their acceptance criteria checked in their task
  documents; statuses are **Done** (owner approved 2027-01-01).
- Full regression at `66f0eef`: .NET 15 projects / 563 tests green (Persistence 195, Server 137,
  Contract 16, Security 37, etc.), `@radplan/web` 88 tests + typecheck green,
  `@radplan/contracts-client` 22 tests green; CI run [53100508093](https://github.com/ssuperliang/radplan-studio/actions/runs/53100508093) success on `50f96d2`.
- Risk controls: no clinical mutation in explorer/search/workspace writes; authorization and
  patient/object/revision scoping enforced server-side; cross-frame alignment requires an explicit
  validated registration; no clinical accuracy threshold invented; structured problem codes and
  traceIds on every error path.
- Traceability: TPS-FR-002,014-015,095,168-174; architecture v0.3 §5.1–5.4, §7, §17/18
  (IF-01, IF-05, IF-07, IF-15); ADR-008/AR-006 (workspace snapshots, further crash-recovery
  orchestration belongs to F2.5).

## Owner review adjudication (2027-01-01 — approved Done)

Owner @ssuperliang approved F2.4 and all five child tasks as **Done** ("3 个事项都按你判断的来，直接核准 Done"),
accepting the recommended resolution on each item:

1. **F2.2 deferred exception #3 (RT series canonical `ImageSeries`) — closed for F2.4 via read-model
   navigation.** Explorer series-level reachability for RT series is satisfied by mapping staged RT
   instances to their imaging series anchors without re-import; every object remains reachable and
   incomplete-reference red lines are unchanged. Canonical `ClinicalObjectKind.ImageSeries`
   registration of RT series is not required for F2.4; it is revisited only if future RT workflows
   require series-level canonical references. F2.2 feature.md records this adjudication.
2. **Search `roi` filter scope — accepted as structure-set name filter for F2.4.** Individual ROI
   names are not modelled in the current schema; ROI-name search is deferred until ROI-level names /
   geometry enter the canonical model (contouring feature scope), with no change to F2.4 acceptance.
3. **Display rendering boundary — confirmed.** F2.4 deep links and multi-view layouts pin exact
   authorized revisions, coordinate frames (mm) and validated registration state; pixel, contour and
   dose-grid rendering belongs to F3.1 display manifests and is not an F2.4 acceptance gap.

## Reviewer and approval

- Owner: @ssuperliang
- Engineering/clinical reviewers: owner feature review 2027-01-01 (CI run 53100508093 success)
- Approval record: 2027-01-01 — owner @ssuperliang approved F2.4 Done ("3 个事项都按你判断的来，直接核准 Done"); all 3 adjudication items resolved per recommendation
