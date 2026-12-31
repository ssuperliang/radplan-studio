# Feature Entry Review: F2.2 DICOM folder and remote import

**Date:** 2026-12-31
**Reviewer:** @chengbudang (backend service engineer)
**Baseline reviewed:** main @ 2764a14 (F2.1 merged), architecture v0.3 §4–§6/§12, ADR-007/013 (accepted), ADR-012 (proposed).

## Inputs reviewed
- Design docs / ADRs: `docs/Software Architecture Design v0.3.md` §4 (data entry and import architecture), §5 (clinical object model), §6 (integrity/revisions/dependencies), §13 (ADR table); `docs/architecture/module-boundaries.md`; `docs/architecture/repository-layout.md` (canonical `docs/engineering/repository-layout.md`); ADR-012 (unified source adapters, proposed); ADR-007/ADR-013 (accepted for F2.1).
- Completed work / evidence: F2.1 canonical graph — `src/BuildingBlocks/RadPlan.Persistence/Clinical/` (Identity/ObjectGraph/Revisions/Dependencies/EditLeases/Compatibility), `AddPersistence` registration, `ClinicalNotFoundException`/`ClinicalConflictException` typed exceptions, `ClinicalObjectKind`/`ClinicalReferenceType` closed matrix, SchemaCatalog 1.9.0.
- Feature and task files: `feature.md`, `T2.2.1`–`T2.2.5`.

## Findings
- **Goal fit:** T2.2.1–T2.2.3 deliver the three connector adapters (folder/DIMSE/DICOMweb) behind one unified contract (ADR-012); T2.2.4 stages/publishes into the F2.1 canonical graph; T2.2.5 surfaces status. Scope matches TPS-FR-012/039/138-146. No requirement is missing; TPS-FR-140 (OIS) is correctly out of scope (F2.3+).
- **Design fit:** Architecture §4.2 prescribes a connector boundary returning "source metadata and byte streams, not privileged database access". Module boundary rule 2 forbids a module implementation from referencing `connectors/`; rule 4 requires composition-root wiring. The connector **ports** therefore belong in the Interoperability module's public contract assembly, and the **adapters** live under `connectors/`.
- **Dependencies and reuse:** Reuse `ClinicalDiagnostic`-style structured diagnostics (but connectors must not reference persistence, so a connector-local `SourceDiagnostic` is introduced in the contract). Reuse SHA-256 content-addressing conventions from F2.1/artifacts. No new database migration this segment (connectors are stateless).
- **Interface impact:** New connector contract types are **additive** inside `RadPlan.Modules.Interoperability.Contracts`; no OpenAPI path/schema changes, no generated TS client change in this segment (T2.2.4 adds the import API surface). Contract version unchanged (v1); types are internal-to-server, not yet exposed over HTTP.
- **Safety, security and clinical controls:** PHI (PatientName/MRN/DOB/sex) is extracted **only** into typed in-memory headers for T2.2.4 identity matching and is **never logged** — logs carry opaque SourceId (GUID) or SHA-256 hashes only; a structured-log guard test scans connector sources for PHI-bearing log calls. UID collisions (same SOP Instance UID, differing bytes) are **flagged, never silently overwritten**. Patients/reference frames are never merged silently (parser flags ambiguity; identity matching is T2.2.4). Typed exceptions (no `Message.Contains` dispatch). Timeout/cancellation/retry/rate-limit/certificate-validation/audit stubs enforced at the connector boundary.
- **Testability and evidence:** fo-dicom programmatically synthesizes CT/MR/RTSS/plan/dose fixtures (deterministic UIDs, provenance preserved) as the independent oracle. DIMSE uses in-process `DicomServer`/`DicomClient`; network-unavailable paths skip (CI parity). DICOMweb uses an in-process mock server + `HttpClient`. PHI-log guard is a compile-time-source scan test.
- **Documentation and tracking:** `entry-review.md` linked from `feature.md`; `feature.md` + T2.2.1–T2.2.5 `Status:` → `In progress`. `STATUS.csv`/`STATUS.md` are owner-maintained and intentionally untouched.

## Decisions
- [x] Design change — connector contract placement + DICOM library (recorded below; no new ADR file, ADR-012 stays Proposed until feature-end).

### D1 — Unified connector contract home: `RadPlan.Modules.Interoperability.Contracts`
The seven-method port (`DiscoverAsync`/`QueryAsync`/`FetchAsync`/`ImportAsync`/`GetCapabilitiesAsync`/`GetStatusAsync`/`CancelAsync`) and its plain DTOs live in `RadPlan.Modules.Interoperability.Contracts` under a `Connectors/` subfolder. The Interoperability module already owns "import/export (DICOM folder, DIMSE, DICOMweb, custom API)".

- **Chosen:** ports in Interoperability.Contracts + three adapter projects under `connectors/{dicom-folder,dimse,dicomweb}`. The adapters reference only `RadPlan.Contracts` + `RadPlan.Modules.Interoperability.Contracts` + fo-dicom (leaf projects, not modules, so the boundary guard is unaffected). The composition root (`apps/server`) wires adapters behind the port in T2.2.4 — consistent with rule 4.
- **Rejected — separate `connectors/RadPlan.Connectors.Contracts`:** module boundary rule 2 forbids the Interoperability implementation (the T2.2.4 consumer) from referencing anything under `connectors/`; making it legal would require amending the enforced boundary matrix + tests, i.e. re-opening an architecture decision for a single shared port. Disproportionate.
- **Rejected — put the port in `RadPlan.Contracts` shared primitives:** rule 5 reserves `RadPlan.Contracts` for version-stable primitives (identifiers, error envelopes, pagination). Connector DTOs are DICOM/import-domain types, not shared primitives; polluting the stable contract with them couples every module to import semantics.

### D2 — DICOM library: fo-dicom (Fellow Oak DICOM) 5.2.6
- **Chosen:** `fo-dicom` 5.2.6 (core package) for Part 10 parsing, DIMSE (`DicomServer`/`DicomClient`, C-ECHO/C-FIND/C-MOVE/C-GET/C-STORE) and DICOM JSON (`DicomJson`). DICOM dictionary 2026b. MS-PL license (OSI-approved; captured by the CycloneDX SBOM).
- **Correction (recorded at feature-end):** fo-dicom 5.2.6 core does **not** ship a DICOMweb client (no `DicomWebClient`/QIDO/WADO/STOW namespaces, no separate `fo-dicom.DicomWeb` package). The DICOMweb connector (T2.2.3) therefore implements QIDO-RS/WADO-RS/STOW-RS over `HttpClient` using `DicomJson` for metadata; Part 10 binary handling still reuses the shared parser. This is the standard community approach for DICOMweb with fo-dicom.
- **net10.0 compatibility:** the core package targets `netstandard2.0`, which .NET 10 consumes; fo-dicom's development line compiles against net10 (global.json moved to net10, netstandard2.0 compilation removed). Verified locally on SDK 10.0.405 by building the connector projects with `TreatWarningsAsErrors` (Commit 2).
- **Rejected — hand-rolled Part 10 parser:** reimplementing transfer-syntax/VR/sequence/compressed-pixel parsing is clinically unsafe and would not deliver DIMSE/DICOMweb networking; rejected on safety grounds.
- **Rejected — Evil-DICOM / DICOMSharp:** unmaintained, no DIMSE server+client+DICOMweb in one library, weaker conformance and no net10 CI.
- **Rejected — commercial toolkits (LEADTOOLS/ClearCanvas/etc.):** licensing cost and coupling outweigh the need; no requirement justifies them.
- **Rejected — `fo-dicom.Imaging.*` / `fo-dicom.Codecs`:** rendering and codec packages are out of scope for the connector layer (metadata + byte streams only); deferred until a viewer/compressed-pixel consumer exists.

### D3 — Non-goals confirmed
No clinical-site DICOM server deployment automation; no OIS integration (F2.3+); no numerical/rendering engines; no patient identity matching or reference resolution (T2.2.4); no import UX (T2.2.5). Connectors are stateless and do not touch the database → **no migration, no SchemaCatalog bump** this segment.

## Resulting edits
- Files changed before implementation: `entry-review.md` (this file), `feature.md` (link + `Status: In progress`), T2.2.1–T2.2.5 task files (`Status: In progress`).
- Follow-ups or release gates: D1/D2 to be formalised into ADR-012 at feature-end; real-device DIMSE/DICOMweb conformance validation against vendor systems remains a release gate (this segment proves protocol behaviour in-process only).
