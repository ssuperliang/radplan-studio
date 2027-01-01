# Feature F2.2: DICOM folder and remote import

**Status:** Done  
**Epic:** E2  
**Requirements:** TPS-FR-012,039,138-146  
**Architecture baseline:** v0.3, proposed  
**Entry review:** [entry-review.md](entry-review.md) — accepted 2026-12-31 (connector contract in Interoperability.Contracts; fo-dicom 5.2.6)

## Objective and scope

Deliver the capability **DICOM folder and remote import** through the implementation tasks below, maintaining clinical safety and interoperability constraints.

## Deliverables and interfaces

- Deliverables and interface changes are detailed in the linked task files.
- Review applicable client/backend contracts IF-01–IF-16 and typed clinical data models from architecture v0.3.
- Provide versioned interfaces, tests, diagnostic events and documentation where applicable.

## Dependencies and risks

- Depends on relevant foundation, canonical clinical data model and approved clinical requirements.
- Risks: clinical data integrity, interoperability semantics, numerical reproducibility, security, and regression impacts as applicable.
- Resolve exact cross-feature blockers during refinement; record them in the status register.

## Tasks (5)

- [T2.2.1: Implement folder scan and DICOM parser](T2.2.1-implement-folder-scan-and-dicom-parser.md)
- [T2.2.2: Implement DIMSE connector](T2.2.2-implement-dimse-connector.md)
- [T2.2.3: Implement DICOMweb connector](T2.2.3-implement-dicomweb-connector.md)
- [T2.2.4: Implement staged import pipeline](T2.2.4-implement-staged-import-pipeline.md)
- [T2.2.5: Build import status UX](T2.2.5-build-import-status-ux.md)

## Feature acceptance and evidence

- All child tasks Done with evidence links and reviewed exceptions.
- Feature-level integration and negative-path tests pass.
- Requirements, risk controls and architecture/interface traceability reviewed.

## Feature review record (2026-12-31)

Owner accepted the feature Done with the three pending items adjudicated to the safest option:

1. **Import permission** — confirmed as implemented: only `plan.import` (planner + physicist), no admin grant. This matches the repository invariant that admin never holds clinical permissions; no change required.
2. **Large-batch (>2000 instances) segmented asynchronous orchestration** — Deferred with accepted rationale: the current synchronous staged pipeline is validated within the implemented threshold and extending it now would add job/queue infrastructure beyond the feature scope. Reactivation trigger: real import volume in the test environment exceeds the threshold or import timeouts are observed, or durable orchestration lands in F4.2 (whichever first).
3. **RT series not registered as canonical ImageSeries objects** (imaging anchors only) — accepted reviewed exception, Deferred: the clinical-safety red lines (incomplete references are flagged and non-releasable) still hold with anchors only, so no immediate integrity gap. Reactivation trigger: F2.4 object explorer needs series-level navigation, or RT workflows require series-level canonical references (must be closed before F2.4 Done). **Closed 2027-01-01 by owner adjudication in F2.4:** series-level navigation for RT series delivered via explorer read-model mapping to imaging series anchors; canonical `ImageSeries` object registration not required unless future RT workflows require series-level canonical references.

## Reviewer and approval

- Owner: @ssuperliang — accepted Done 2026-12-31 (see feature review record above)
- Engineering/clinical reviewers: QA + architecture pre-merge review performed on F2.1 shared foundations reused here
- Approval record: owner adjudication 2026-12-31 — "三个待确认项按最稳妥的来，标 Done"
