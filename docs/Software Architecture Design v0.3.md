# Modern Treatment Planning System (TPS)
## Software Architecture Design Proposal

**Version:** 0.3  
**Status:** Draft for architecture and clinical engineering review  
**Basis:** Modern TPS Functional Requirements Specification 1.md (TPS-FR-001 to TPS-FR-189), and additional architectural requirements  
**Architecture style:** Modular monolith with isolated compute workers  
**Primary stack:** ASP.NET Core/.NET, PostgreSQL, React/TypeScript, C++/CUDA where justified

> **Design intent:** One product, one monorepo, one authoritative clinical domain model, minimal independently managed processes, multiple deployment and data-entry modes, and safe recovery after interruption.

This is a proposed engineering design, not an approved medical-device design input or claim of regulatory compliance. Numerical tolerances, performance thresholds, supported platforms, intended uses, and clinical commissioning boundaries require validation.

---

**v0.3 architecture refinement:** Sections 17–25 define the client/backend execution boundary, bulk-data transport, critical operation contracts, and runtime/interoperability/storage data models. These sections supersede any ambiguous high-level descriptions in earlier sections.

## 1. Scope and architectural drivers

The TPS supports patient and course management, imaging, registration, contouring, prescription, beam setup, optimization, dose calculation, evaluation, QA, approval, and verified OIS handoff. Photon/electron planning forms the core; adaptive, particle, and AI/automation features are controlled optional capabilities. Treatment delivery and full OIS charting remain out of scope.

### 1.1 Architecture requirements

| ID | Requirement | Architecture response |
|---|---|---|
| AR-001 | Windows/macOS desktop and browser | Shared React/TypeScript UI, desktop host, ASP.NET Core API |
| AR-002 | Containerized deployment | OCI images for server and compute worker; no mandatory Kubernetes |
| AR-003 | Monorepo and few processes | Modular monolith; separate compute workers only for fault/resource isolation |
| AR-004 | Prefer .NET | ASP.NET Core, domain modules, EF Core; native code retained for numerical engines |
| AR-005 | Prefer PostgreSQL | Transactional clinical metadata, revision and job state |
| AR-006 | Restore workspace after crash | Durable clinical edits, UI snapshots, job reconciliation and safe recovery |
| AR-007 | CI/CD | Cross-platform builds, test gates, traceable signed releases |
| AR-008 | Logging infrastructure | Serilog, OpenTelemetry, operational monitoring, separate protected clinical audit |
| **AR-009** | **One-click desktop installation** | **Signed per-OS installer, bundled runtime/host, automated prerequisites, guided first launch, rollback** |
| **AR-010** | **Start from DICOM folder, DIMSE, DICOMweb, or custom data API** | **Unified import/connectors with canonical staging, validation and provenance** |
| **AR-011** | **Multiple image series, RTSS per series, plans per RTSS** | **Reference graph plus navigable patient workspace; never assume strict single-parent DICOM relationships** |
| **AR-012** | **Navigate directly to any data display** | **Deep links, object explorer, search, saved views, synchronized multi-viewport context** |

### 1.2 Nonfunctional concerns to baseline

Clinical integrity; reproducibility; concurrent edits; data ownership; storage consistency; backup/restore; downtime behavior; security and PHI protection; platform/GPU compatibility; performance budgets; upgrade/migration compatibility; licensing and commissioning; interoperability conformance; extensibility; observability; test evidence and regulatory traceability.

---

## 2. Architecture overview

```mermaid
flowchart TB
  subgraph Clients[Presentation]
    W[Web: React + TypeScript]
    D[Windows/macOS desktop host + same web UI]
  end
  subgraph App[ASP.NET Core modular monolith]
    API[HTTP APIs + SignalR]
    CL[Clinical modules and workflow]
    IMP[Import/connectors: folder, DIMSE, DICOMweb, custom API]
    JOB[Durable job coordinator]
    WS[Workspace and navigation service]
    AUD[Audit, authorization, release gates]
  end
  subgraph Data[Persistence]
    PG[(PostgreSQL)]
    OBJ[(S3-compatible object storage)]
  end
  subgraph Compute[Compute execution]
    CW[Isolated CPU/GPU worker]
    ENG[Native C++ / CUDA engines]
  end
  EXT[External DICOM/OIS/QA/AI systems]
  W --> API
  D --> API
  API --> CL
  API --> WS
  IMP --> CL
  IMP <--> EXT
  CL --> AUD
  CL --> JOB
  CL --> PG
  WS --> PG
  CL --> OBJ
  JOB --> PG
  JOB --> CW
  CW --> ENG
  CW --> OBJ
```

**Process boundaries:** One application-server process by default; one or more worker processes for potentially unstable, GPU-intensive, or long-running computation; PostgreSQL and object storage as infrastructure. In desktop standalone mode, a local backend may be launched as a managed child process. A DICOM listener may run within the server process unless isolation or deployment policy requires otherwise.

### 2.1 Internal module boundaries

- Patient/Course/Task and identity reconciliation
- Imaging, DICOM objects, and registration
- Structures and geometry
- Prescription, planning, beam/machine models
- Dose, optimization, and calculation provenance
- Evaluation, QA, approval, and export
- Workspace, navigation, collaboration, and recovery
- Commissioning, capability gating, and configuration
- Interoperability, automation, and optional adaptive/particle modules

Modules expose explicit application interfaces; no module modifies another module's tables behind its invariants. Use synchronous in-process calls for ordinary operations, domain events for local coordination, and a transactional outbox for durable external effects. Do not add Kafka/RabbitMQ by default.

---

## 3. Cross-platform presentation and one-click desktop installation

### 3.1 Shared UI

Use **React + TypeScript** for browser and desktop, with a rendering abstraction supporting WebGL2 and evaluated WebGPU. Keep patient-coordinate transformations, geometry semantics, and clinical measurements in shared tested libraries, not duplicated UI logic. Use progressive image loading, GPU texture budgets, and explicit cache eviction.

**Desktop packaging decision:** Prototype **Tauri** as a lightweight shell, but verify its WebView2 dependency on Windows, WKWebView behavior on macOS, GPU compatibility, and secure local-backend lifecycle. If these constraints fail, compare a .NET host with WebView2/WKWebView or an alternative desktop shell. Avalonia is a viable .NET-native UI alternative but would likely create a second UI implementation.

### 3.2 One-click installation acceptance design

The clinical desktop installer shall:

1. Be a **single signed installer/package** per supported OS and architecture (for example, Windows MSIX/MSI or signed EXE bootstrapper; macOS notarized PKG/DMG app distribution).
2. Install or bundle required application components and compatible .NET runtime automatically, without requiring manual developer tools, command-line steps, database configuration, or copied beam-model folders.
3. Detect OS, CPU architecture, graphics capabilities, available disk space, certificate trust, and required permissions; present actionable failures.
4. Offer a simple first-run choice: **Connect to clinical server** or **Local/standalone workspace** (if licensed and supported). Centralized mode should not install a local PostgreSQL instance.
5. Configure a secure connection profile and allow administrator-provisioned settings. Avoid storing credentials in plaintext.
6. Install shortcuts, register permitted file/protocol associations, and support clean uninstall while **never silently deleting clinical data**.
7. Support signed updates with version compatibility checks, staged installation, rollback, and controlled clinical activation; block incompatible client/server combinations.
8. Record install/version/health diagnostics with consent and PHI minimization; support offline installation media where required.

**Trade-off:** A truly standalone *clinical* workstation with PostgreSQL and object storage bundled into one-click setup is substantially harder to operate and validate. Prefer one-click **client installation** against a managed server as the default. If standalone clinical mode is required, provide a managed local service bundle with automated backup, service startup, upgrade and repair, rather than asking users to install PostgreSQL themselves.

**Acceptance scenarios:** Fresh Windows/macOS install without SDKs; standard-user vs admin policy; offline installer; upgrade/rollback; failed prerequisite; interrupted install; reconnect after backend restart; uninstall preserves clinical data; code-signing/notarization verification.

---

## 4. Data entry and import architecture

### 4.1 Supported starting points

The user can create/open a workspace from any of these sources:

| Entry point | Protocol/operation | Expected UX |
|---|---|---|
| Local/network DICOM folder | Scan recursively; parse DICOM Part 10 files and supported media | Drag-and-drop, folder picker, preview and import |
| DICOM DIMSE server | C-ECHO, C-FIND, C-MOVE/C-GET where supported; C-STORE receiver | Configure AE/title/host/port, search patient/study/series, retrieve |
| DICOMweb server | QIDO-RS, WADO-RS, STOW-RS as supported | Configure endpoint/authentication, search/retrieve, track partial transfers |
| Customized Data API | Versioned authenticated connector contract | Search/open/import via site-specific provider |

A source can contain images (CT/MR/PET/CBCT), RT Structure Sets, RT Plans, RT Dose and supported registration objects. Imported DICOM objects must retain original SOP Instance UIDs and provenance; deduplicate by identity **and content**, flag UID collisions with differing bytes, and do not silently merge patients or reference frames.

### 4.2 Unified ingestion pipeline

```mermaid
flowchart LR
  S[Folder / DIMSE / DICOMweb / Custom API] --> C[Connector adapter]
  C --> ST[Quarantine/staging]
  ST --> V[Parse + security + DICOM validation]
  V --> R[Identity and reference reconciliation]
  R --> G[Clinical object/reference graph]
  G --> P[Atomic publication of metadata + verified blobs]
  V --> E[Actionable diagnostics]
  R --> E
```

Steps: discover → stage → checksum/virus and format checks as appropriate → parse → patient/issuer validation → resolve Study/Series/SOP/Frame-of-Reference references → identify missing dependencies → preview → user-authorized import → publish. Imported objects may be **complete**, **partial**, **unresolved**, **conflicting**, or **quarantined**. A plan with missing referenced RTSS/images remains viewable only to the extent safe and clearly flagged; clinical release is blocked.

**Connector contract (conceptual):** `DiscoverAsync`, `QueryAsync`, `FetchAsync`, `ImportAsync`, `GetCapabilitiesAsync`, `GetStatusAsync`, `CancelAsync`. Adapters return source metadata and byte streams, not privileged database access. Enforce authorization, timeouts, cancellation, retries, rate limits, certificate validation, and audit at this boundary.

### 4.3 Custom Data API

Provide an explicit versioned provider interface and canonical import DTOs. Require mapping of patient identifiers and issuer, object identifiers, reference frames, units, coordinate conventions, source provenance, and supported clinical semantics. Unsupported custom fields are preserved as extensions where safe, never silently interpreted as clinical dose or geometry. Offer conformance fixtures and a nonclinical test sandbox.

---

## 5. Multi-series, multi-RTSS, multi-plan clinical object model

### 5.1 Logical hierarchy and actual references

The workspace should make the common workflow easy to browse:

```text
Patient
  Course
    Study / Image Series A (CT)
      RTSS A1
        Plan P1
          Dose D1
        Plan P2
          Dose D2
      RTSS A2
        Plan P3
    Study / Image Series B (MR)
      RTSS B1
    Study / Image Series C (CBCT)
```

**This tree is a navigation projection, not the authoritative DICOM schema.** RTSS may reference multiple image instances/series; RT Plans may reference structure sets and other objects; dose can reference plans or other DICOM entities; a plan may use multiple registered image volumes. Model these as a **typed reference graph** rather than enforcing single-parent foreign keys. The UI can show a primary association plus cross-links, unresolved references and provenance.

### 5.2 Proposed entities

`Patient`, `Course`, `Study`, `Series`, `DicomInstance`, `ImageVolume`, `FrameOfReference`, `Registration`, `StructureSet`, `StructureSetRevision`, `Plan`, `PlanRevision`, `Beam`, `DoseResult`, `CalculationRun`, `MachineModelVersion`, `Approval`, `QAResult`, `ExportRecord`, `Workspace`, `WorkspaceView`.

Use immutable revisions for clinically significant objects, stable internal UUIDs distinct from DICOM UIDs, typed references, and an explicit dependency graph. PostgreSQL holds metadata and relations; object storage holds original DICOM and large derived arrays. All patient merge/split operations require positive identity reconciliation and audit.

### 5.3 Navigation and display requirements

The workspace shall support:

- **Patient explorer:** expandable studies/series, RTSS, plans, dose and registrations, with badges for source, revision, approval, completeness and warnings.
- **Object-centric navigation:** select any image series, RTSS, plan or dose and open the appropriate viewer directly, even if it was not produced in the current workflow.
- **Deep links:** stable route containing patient/course and internal object/revision IDs, subject to authorization and stale-reference handling.
- **Multiple active datasets:** side-by-side or overlaid image series; selectable primary image and explicit registration; multiple RTSS overlays; plan/dose comparison across versions.
- **Context switching:** preserve viewport, slice, crosshair, window/level, contour visibility, selected beams, active plan and comparison state independently for each saved view.
- **Fast discovery:** filter/search by modality, study date, ROI, plan name, approval state, source, machine, and UID; distinguish similarly named patients.
- **Dependency visibility:** show missing image/RTSS references, mismatched frames, stale dose and incompatible registration; never infer alignment from visual similarity.
- **Navigation history:** back/forward, recent objects, favorites and saved layouts; keyboard-accessible object explorer and non-color-only statuses.

A selection must not silently change the clinical **active plan**, dose normalization, reference frame or approved revision. Explicit context headers remain visible in all clinical views.

### 5.4 Navigation acceptance scenarios

1. Import two CT series, one MR series, three RTSS objects and four RT Plans; open any combination without re-import.
2. Switch from a dose display for Plan P1 to contours from RTSS A2 and back; restore both viewport states.
3. Show two RTSS overlays for the same CT series and identify each ROI's source and revision.
4. Open a plan whose RTSS or image reference is missing; show a clear unresolved-reference state, no fabricated overlay or clinical release.
5. Compare plans across different series only after explicit validated registration; otherwise prohibit misleading spatial comparison.
6. Open a saved deep link after restart; resolve the same immutable object revision or explain its unavailability.

---

## 6. Clinical data integrity, revisions and dependencies

Approved plan revisions are immutable. Editing creates a new draft revision, referencing exact image, registration, structure, prescription, machine-model and algorithm versions. A dependency manifest and content hashes determine whether a dose or evaluation remains current; changing MLC, density, registration or structures invalidates dependent results and reviews. Release gates require identity, image suitability, final dose, QA, approvals, commissioned machine and receiver capability checks.

Concurrency uses optimistic revision tokens and optional renewable edit leases; readers can coexist with editors. Durable operations use transactionally committed state and idempotency keys. External side effects (DICOM export, notifications) use an outbox/reconciliation workflow. Never equate transfer initiation with confirmed OIS interpretation.

---

## 7. Workspace crash recovery

Keep three distinct state classes:

1. **Authoritative clinical edits:** durable commands and immutable revisions, acknowledged only after commit.
2. **User workspace:** periodically persisted layout, active patient/course, selected series/RTSS/plan/dose, viewport positions, overlays, navigation history and unsent UI changes.
3. **Compute execution:** durable job state, immutable input manifest and optional engine-specific checkpoints.

On restart: authenticate → load workspace snapshot → reconcile committed commands → verify object revisions and permissions → restore navigable views → reconcile jobs → mark incomplete outputs **draft/failed/interrupted** → present recovery summary. Never promote a partial calculation or unsaved edit to approved status. Proposed UI snapshot cadence (10–30 seconds) is an engineering starting point, not an approved loss-of-work target. Define RPO/RTO and test power loss, process crash, database outage, client disconnect and worker failure.

---

## 8. Compute and rendering

The application server schedules jobs but does not run long native calculations on HTTP request threads. CPU/GPU workers load immutable input manifests, execute C++/CUDA engines through a stable C ABI or process protocol, report progress, support cancellation/checkpoints where feasible, and publish only validated complete outputs. Use PostgreSQL-backed durable queues, leases, heartbeats and idempotent finalization before considering a separate broker. Bound worker GPU/CPU/memory resources and preserve algorithm versions, random seeds, precision settings and model hashes.

For rendering, share the browser-compatible React viewer across desktop/web. Use WebGL2 as a compatibility baseline; evaluate WebGPU with platform-specific qualification. Validate image orientation, coordinate transforms, contour geometry, dose interpolation, GPU/CPU equivalence and memory behavior using reference datasets.

---

## 9. Deployment modes

| Mode | Components | Intended use |
|---|---|---|
| Connected desktop | One-click desktop client → centralized ASP.NET Core server | **Preferred clinical deployment** |
| Browser | Browser → same server | Clinical review/planning where hardware and browser validated |
| Standalone desktop | Desktop + managed local backend + local PostgreSQL/object store + compute | Optional; requires explicit operational and clinical qualification |
| On-prem container | Server + PostgreSQL + object store + compute workers in OCI containers | Hospital-controlled infrastructure |
| Scaled compute | Same modular server + multiple workers | Multi-user optimization/dose workloads |

Do not require Kubernetes. Start with Compose/managed on-prem services and adopt orchestration only if multi-node operations justify it. Backups must cover **both** PostgreSQL and object artifacts with a consistent restore point; test restore and schema compatibility before clinical activation. Define read-only downtime access without allowing unsafe release.

---

## 10. Logging, observability and audit

- **Diagnostic logs:** Serilog structured JSON with component, severity, correlation ID, job ID, version and sanitized error details. Avoid PHI and raw DICOM payloads.
- **Telemetry:** OpenTelemetry traces/metrics; optional Grafana/Prometheus/Loki/Tempo for centralized deployments. Monitor API latency, queue depth, worker/GPU health, storage, import failures, DICOM transfers and workspace recovery.
- **Clinical audit:** separate append-only, tamper-evident events for edits, approvals, configuration changes, exceptional overrides and exports. Record actor, authorization, target revision, outcome and justification; enforce access and retention controls.

Desktop installers and local backend services should emit support bundles with redaction, version and environment diagnostics, and explicit access control.

---

## 11. Security and regulatory engineering

Use OIDC/OAuth2 enterprise identity, backend-enforced RBAC/context authorization, TLS and certificate validation, encryption at rest, least-privilege native workers, signed packages, SBOMs, dependency scanning, secret rotation, and threat modeling. Custom connectors and scripting execute with bounded permissions and cannot bypass clinical gates. Commissioned machine models and algorithms are versioned and capability-gated by site, modality, license and regulatory authorization.

Maintain traceability from applicable TPS-FR requirements to architecture elements, hazards, risk controls, tests and release evidence. Clinical and cybersecurity obligations must be assessed against applicable medical-device standards and regional regulatory requirements; this draft does not establish compliance.

---

## 12. Monorepo and CI/CD

```text
tps/
  apps/
    web/                  # React UI
    desktop/              # Windows/macOS shell and installers
    server/               # ASP.NET Core host
    compute-worker/       # Isolated execution host
  src/
    BuildingBlocks/
    Modules/              # Patient, Imaging, Structures, Planning, Dose, QA, etc.
    Contracts/
    Infrastructure/
  native/
    geometry/ imaging/ registration/ optimization/ dose/
  connectors/
    dicom-folder/ dimse/ dicomweb/ custom-api/
  tests/
    unit/ integration/ contract/ clinical-regression/
    performance/ security/ recovery/ end-to-end/
  deployment/
    containers/ on-prem/ desktop-installers/
  docs/
    architecture/ adr/ requirements/ risk-controls/ verification/
  tools/
```

Pipeline: formatting and static checks → .NET/native/React builds → unit and contract tests → integration tests with PostgreSQL/object storage → clinical numerical/DICOM reference tests → security/SBOM → Windows/macOS installer signing and macOS notarization → OCI image signing → deployment and recovery tests → controlled release approval. Generate traceable build provenance and a validated OS/browser/GPU matrix. Changes to numerical engines, models, migrations and import mappings trigger targeted regression suites. CI may generate release candidates; clinical site activation remains controlled.

---

## 13. Proposed architecture decision records

| ADR | Decision | Status |
|---|---|---|
| ADR-001 | Modular monolith, minimal service boundaries | Proposed |
| ADR-002 | ASP.NET Core/.NET domain backend | Proposed |
| ADR-003 | React shared web/desktop UI | Proposed |
| ADR-004 | PostgreSQL + object storage | Proposed |
| ADR-005 | Isolated heavy compute worker | Proposed |
| ADR-006 | Native C++ engine boundary | Proposed |
| ADR-007 | Immutable clinical revisions and dependency graph | Accepted for F2.1 — see [ADR-007](adr/ADR-007-immutable-clinical-revisions-and-dependency-graph.md) |
| ADR-008 | Durable workspace and job recovery | Proposed |
| ADR-009 | Structured logs + separate clinical audit | Accepted for F1.5 — see [ADR-009](adr/ADR-009-structured-logs-and-clinical-audit.md) |
| ADR-010 | Monorepo and validated release pipeline | Accepted for F1.4 — see [ADR-010](adr/ADR-010-validated-release-pipeline.md) |
| **ADR-011** | **One-click signed desktop packaging and managed first run** | **Proposed** |
| **ADR-012** | **Unified source adapters for folder/DIMSE/DICOMweb/custom API** | **Accepted for F2.2 — see [ADR-012](adr/ADR-012-unified-source-adapters.md)** |
| **ADR-013** | **Typed clinical reference graph, not strict RTSS/plan hierarchy** | **Accepted for F2.1 — see [ADR-013](adr/ADR-013-typed-clinical-reference-graph.md)** |
| **ADR-014** | **Object-centric navigation, deep links and saved multi-dataset views** | **Proposed** |
| ADR-023 | Desktop host prototype — Tauri 2 with a .NET WebView fallback | Qualified for connected-client prototyping only — see [ADR-023](adr/ADR-023-desktop-host-prototype.md) |

Formal ADR files are landed at the corresponding feature entry review; table rows are the proposal record.

---

## 14. Implementation sequence

1. **Platform foundation:** monorepo, server, React shell, desktop packaging proof of concept, PostgreSQL/object storage, authentication, logging, CI.
2. **Ingestion and navigation vertical slice:** DICOM folder import first; then DIMSE/DICOMweb; patient identity reconciliation, multiple image series/RTSS/plans, direct navigation and basic MPR/overlays.
3. **Clinical persistence:** immutable revisions, typed references, dependency invalidation, concurrent editing, workspace recovery and audit.
4. **Planning slice:** beam/machine models, native compute boundary, dose/optimization jobs, DVH, review and QA.
5. **Clinical release:** approvals, DICOM RT export, OIS receiver reconciliation, backup/restore and failure testing.
6. **Advanced packages:** automation/AI, adaptive and particle planning, each separately validated.

### Early proof-of-concept exit criteria

- Signed one-click installers launch on the supported Windows/macOS baseline without developer prerequisites.
- The same dataset opens in browser and desktop with consistent spatial coordinates and overlays.
- Folder, DIMSE, DICOMweb and a mock custom connector produce equivalent canonical objects and provenance.
- Multi-series, multi-RTSS and multi-plan navigation survives restart and deep-link reopening.
- A worker crash cannot corrupt an approved plan; incomplete results are not releasable.
- Database/object-store recovery detects missing or corrupt artifacts.

---

## 15. Open decisions before baseline approval

1. Supported Windows/macOS versions, CPU/GPU hardware and browsers; desktop host selection after rendering/packaging spikes.
2. Whether fully standalone **clinical** operation is mandatory, and its local database/backup support model.
3. Clinical network topology: on-prem-only, remote browser access, and required offline behavior.
4. Required DIMSE SOP classes, transfer syntaxes, query/retrieve roles and DICOMweb conformance profiles.
5. Custom API authentication, ownership, schema and source-of-truth semantics.
6. Clinical object graph and DICOM reference resolution for nonstandard or incomplete imported datasets.
7. Performance budgets for first display, series switching, contour edits, import and recovery; RPO/RTO.
8. Reuse feasibility and portability of existing Monaco numerical engines.
9. Site commissioning matrix, clinical accuracy tolerances and regulatory scope.
10. Deployment ownership, installer signing/notarization, update channels, rollback and customer IT policy.

## 16. Requirements traceability highlights

| Architecture concern | Representative functional requirements |
|---|---|
| Import and patient identity | TPS-FR-001, 008, 012, 039, 138–147 |
| Multiple clinical objects and navigation | TPS-FR-002, 014–015, 030, 040, 095, 168–174 |
| Recovery and concurrency | TPS-FR-005–010, 074–075, 086, 188 |
| Dose reproducibility and invalidation | TPS-FR-065–078, 090, 102, 180–181 |
| QA, approval and export | TPS-FR-103–113, 179 |
| Security, audit, backup and upgrades | TPS-FR-157–167, 182–189 |

**Source baseline:** *Modern TPS Functional Requirements Specification 1.md*, proposed functional baseline derived from Monaco 6.3/6.3.1 IFU. The additional one-click installation, unified entry points and object-centric multi-dataset navigation are architectural extensions proposed for this version. All remain subject to design review and verification planning.


---

# Part II. Detailed execution boundaries, interfaces and data architecture (v0.3)

## 17. Presentation versus backend: ownership and execution boundary

**Normative rule:** The presentation process owns the **interactive working set** of images, structures and dose required for display. It must perform scroll, pan, zoom, window/level, crosshair navigation, opacity adjustment, contour visibility, and ordinary view synchronization **locally**, without invoking backend APIs or transferring bulk clinical arrays per interaction. The backend remains authoritative for persisted clinical content, permissions, versioned edits, validation, and release.

### 17.1 Component responsibilities

| Concern | Presentation (browser/desktop) | ASP.NET Core modular monolith | Compute worker |
|---|---|---|---|
| Image/RTSS/dose display | Owns decoded active volumes, contours/meshes, GPU textures and view state | Serves immutable manifests and data chunks | May precompute derived tiles/meshes |
| Scroll/zoom/pan/WL/opacity | Local rendering and local state updates; **zero network calls in steady state** | No interaction-loop involvement | None |
| Crosshair/MPR/overlays | Local reslice/interpolation and frame mapping using approved transforms | Supplies transform metadata and reference validation | Optional heavy preprocessing |
| Contour editing | Local draft geometry, hit testing, undo/redo and preview | Authoritative command validation, revision creation and concurrency | Optional heavy geometry operation |
| Plan/beam editing | Local interaction and preview of non-authoritative geometry | Enforces machine constraints and persists plan revision | Optional deliverability/dose algorithms |
| Dose/DVH | Local dose overlay, probe and optional display-only DVH approximation | Owns authoritative dose provenance and clinical metric records | Validated dose/DVH calculation |
| Approval/export | UI initiates and shows result | **Exclusive authority** for gates, approvals, export and audit | No approval authority |
| Session recovery | Rehydrates view state and local cache | Restores committed clinical state, versions, jobs and permissions | Recovers eligible checkpoints |

**Boundary invariant:** No client-only calculation, displayed approximation, cached artifact, or local edit is authoritative clinical evidence until validated and committed by the backend. The client may cache PHI only within an explicitly defined security and retention policy.

### 17.2 Detailed interaction diagram

```mermaid
flowchart TB
  subgraph Client[Presentation process - browser or desktop]
    UI[Patient explorer + task workspace]
    STATE[View state + local draft commands]
    CACHE[Version-keyed RAM/IndexedDB or secure desktop cache]
    RENDER[CPU/WASM reslice + WebGL2/WebGPU renderer]
    UI --> STATE
    STATE --> RENDER
    CACHE --> RENDER
  end
  subgraph Server[ASP.NET Core modular monolith]
    BFF[Versioned REST API + SignalR events]
    NAV[Object graph/query + authorization]
    EDIT[Clinical command handlers + validation]
    DATA[Manifest + chunk authorization]
    JOB[Job coordinator + clinical release gates]
    BFF --> NAV
    BFF --> EDIT
    BFF --> DATA
    BFF --> JOB
  end
  STORE[(PostgreSQL + immutable object store)]
  WORKER[Native compute worker]
  UI -- metadata / commands --> BFF
  BFF -- metadata / acknowledgments / invalidation --> UI
  CACHE -- chunk GET on cache miss --> DATA
  DATA --> STORE
  NAV --> STORE
  EDIT --> STORE
  JOB --> WORKER
  WORKER --> STORE
```

### 17.3 Data loading and caching lifecycle

1. Client requests a **patient/course object graph** containing identifiers, relations, versions, status and data availability, not pixels or full dose arrays.
2. Selecting a series/RTSS/plan/dose requests a **display manifest**: object revision, spatial geometry, pixel/dose semantics, transfer encoding, chunk index, checksums, transform references, level-of-detail availability, and signed/authorized retrieval endpoints.
3. Client downloads an initial working set: current slices/tiles or low-resolution volume, visible RTSS geometry, selected dose bricks; then prefetches adjacent slices/bricks asynchronously.
4. Client decodes into typed arrays/meshes, uploads textures, and renders locally. View interactions only update matrices, shaders, and local state.
5. Additional data transfer occurs **only on cache miss**, new series/plan selection, a changed dataset revision, or explicit high-resolution request. Pan/zoom alone must not cause bulk reload if the needed data is resident.
6. Server emits small version/invalidation notifications. Client verifies version and reloads only affected manifests/chunks. No live in-place mutation of immutable clinical artifacts.
7. Cache is bounded by CPU RAM, GPU memory and policy; evict least-recently-used chunks and protect against PHI leakage across users/patients.

**Browser storage policy:** RAM-first; optional IndexedDB/OPFS persistence only with validated PHI security, logout/expiry eviction and device policy. Do not assume browser disk encryption or reliable background storage. Desktop can use an OS-protected encrypted cache with managed quotas and wipe rules.

### 17.4 Local operations versus server operations

| User operation | Local processing | Backend call | Data movement |
|---|---|---|---|
| Scroll slice | Update slice index, local reslice | None if cached | 0; chunk fetch only if missing |
| Zoom/pan/rotate view | Camera transform | None | 0 |
| Window/level, color map, opacity | Shader/transfer function | None | 0 |
| Toggle RTSS or dose overlay | GPU composition | None if cached | 0; load missing overlay once |
| Move crosshair / linked MPR | Local coordinate transform | None | 0 |
| Select another series/RTSS/plan | Update active object graph | Manifest lookup; missing chunk GETs | Metadata + bounded bulk chunks |
| Draw contour / undo | Local draft and history | Commit batched edit at explicit save/autosave | Small geometry delta, not full image |
| Change beam control point | Local preview | Validated command on save | Small command payload |
| Run optimization/final dose | Display status | Submit job and subscribe to progress | Small job manifest; resulting dose fetched after completion |
| Approve/export | Display gate results | Mandatory server command | Metadata/ack; export handled server-side |

**Performance acceptance (provisional, to validate):** 60 fps target for typical cached 2D interaction on qualified hardware; no network requests for a 30-second continuous scroll/zoom/pan test with a fully resident working set; image/dose byte counters remain unchanged. Test cold cache, slow WAN, GPU pressure and cache eviction separately. Never make numerical accuracy dependent on frame rate.

---

## 18. Critical interface catalog and protocol choices

### 18.1 Protocol strategy

| Boundary | Protocol | Data representation | Reason |
|---|---|---|---|
| Client ↔ application | HTTPS REST (OpenAPI) | JSON metadata, typed commands, RFC 7807-style errors | Discoverable, versionable, cross-platform |
| Server → client updates | SignalR over WebSocket, fallback transports | Small event envelopes | Job progress, object invalidation, collaboration |
| Client ↔ immutable bulk objects | HTTPS range GET / chunk GET | Binary little-endian typed arrays or validated compressed chunks, content hashes | Efficient selective fetch, browser-friendly |
| Server ↔ PostgreSQL | Npgsql | Relational rows/transactions | Authoritative metadata and revisions |
| Server/worker ↔ object store | S3-compatible API or storage abstraction | Immutable DICOM, volumes, dose, meshes, checkpoints | Large-object lifecycle |
| Server ↔ worker | In-process contract + durable PostgreSQL queue initially; optional gRPC later | Job manifest and result references | Minimal processes with isolated compute |
| External DIMSE | DICOM association (DIMSE) | DICOM datasets | PACS/OIS interoperability |
| External DICOMweb | HTTPS QIDO-RS/WADO-RS/STOW-RS | DICOM JSON and DICOM instances | Web interoperability |
| Custom data connector | HTTPS OpenAPI / versioned adapter | Canonical exchange DTOs + binary object references | Vendor/site integrations |

**Do not expose raw PostgreSQL or native engine interfaces to presentation clients.** Use content negotiation and explicit protocol/schema versioning. The browser must not receive long-lived object-store credentials; prefer short-lived, object-scoped retrieval authorization or proxied streaming.

### 18.2 Interface definitions bound to use cases

| Interface ID | Use case / operation | Example contract | Input | Output | Invariants |
|---|---|---|---|---|---|
| IF-01 | Search/open patient | `GET /api/v1/patients?query=...`; `GET /patients/{id}/graph` | Search filters, identity | Patient summary, graph nodes/edges | No ambiguous patient merge; authorization |
| IF-02 | Import from folder | `POST /imports` + upload session/chunks | Source, file manifest, DICOM bytes | Import ID, diagnostics, status | Identity/references validated; idempotent |
| IF-03 | Query DIMSE/DICOMweb | `POST /sources/{id}/query`; `/retrieve` | Patient/study/series criteria | Source candidates, transfer job | Capability and certificate validation |
| IF-04 | Custom provider | `IDataSourceAdapter.Query/Fetch` | Canonical query, credentials context | Object descriptors/streams | Provenance and schema validation |
| IF-05 | Open display | `GET /objects/{id}/display-manifest?revision=...` | Object/revision/view intent | Geometry, references, chunks, checksums | Immutable revision; authorized |
| IF-06 | Fetch display data | `GET /artifacts/{id}/chunks/{key}` | Chunk ID, range/ETag | Binary chunk | Checksum, bounds, PHI access |
| IF-07 | Switch series/RTSS/plan | `GET /objects/{id}/relations`; manifest | Object IDs | Graph edges, new manifest | No implicit frame mapping |
| IF-08 | Save contour edit | `POST /structure-sets/{id}/commands` | Base revision, ROI delta, idempotency key | New revision, invalidations | Geometry checks, concurrency |
| IF-09 | Save plan edit | `POST /plans/{id}/commands` | Base revision, beam/objective changes | New plan revision | Machine constraints; invalidate dose |
| IF-10 | Start dose/optimization | `POST /jobs` | Immutable input manifest ID, engine/config | Job ID/status | Approved model, reproducible inputs |
| IF-11 | Observe jobs | `GET /jobs/{id}` + `JobUpdated` event | Job ID/last event seq | Progress, status, result ID | No partial result as final |
| IF-12 | Compare plans | `POST /evaluations/compare` | Plan revision IDs, registration ID | Comparison result/metrics | Compatible dose semantics |
| IF-13 | Approve plan | `POST /plans/{id}/approvals` | Exact revision, role, attestation | Signed approval record/gate failures | Server-only gate evaluation |
| IF-14 | Export to OIS | `POST /exports` | Approved plan revision, destination | Export ID, reconciliation status | Receiver confirmation, no false success |
| IF-15 | Save/restore workspace | `PUT /workspaces/{id}`; `GET /workspaces/{id}` | Versioned UI state | Snapshot + object refs | Does not modify clinical objects |
| IF-16 | Subscribe to changes | SignalR `ObjectRevisionChanged`, `JobUpdated` | Authorized subscription, sequence | IDs/versions, no bulk arrays | Reconnect + gap resync |

All write commands require authenticated actor, role/clinical context, correlation ID, expected revision (e.g. `If-Match`/ETag), idempotency key, validation result and audit linkage. Use HTTP 409/412 for conflicts; never silently last-write-wins for clinical content. For long-running operations return `202 Accepted` with a job URI. Document pagination, limits, cancellation and error codes in OpenAPI.

### 18.3 Representative payloads

**Display manifest (illustrative, not a finalized API schema):**

```json
{
  "schemaVersion": "1.0",
  "objectId": "img-uuid",
  "revisionId": "rev-uuid",
  "kind": "ImageVolume",
  "frameOfReferenceUid": "1.2.840.example",
  "geometry": {
    "dimensions": [512, 512, 160],
    "spacingMm": [0.8, 0.8, 2.0],
    "voxelToPatientLps4x4": [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1]
  },
  "pixel": {"type":"int16", "endianness":"little", "rescaleSlope":1.0, "rescaleIntercept":-1024},
  "levels": [{"level":0,"chunkShape":[128,128,16],"codec":"zstd"}],
  "chunksEndpoint": "/api/v1/artifacts/artifact-id/chunks/{chunkKey}",
  "contentHash": "sha256:...",
  "relatedObjectIds": ["rtss-uuid", "plan-uuid"]
}
```

The `voxelToPatientLps4x4` array above is a **placeholder**; actual matrix values must be derived from DICOM orientation/origin/spacing and verified. The example UID is nonclinical illustrative text. Define matrix layout, axis ordering, interpolation and rounding semantics precisely in the production schema.

**Contour edit command:**

```json
{
  "commandId":"uuid",
  "baseRevisionId":"rtss-rev-17",
  "roiId":"roi-3",
  "operation":"ReplaceContourOnPlane",
  "plane":{"frameOfReferenceUid":"...","originLpsMm":[0,0,0],"normalLps":[0,0,1]},
  "pointsLpsMm":[[1.2,2.3,3.4],[2.0,2.3,3.4],[2.0,3.1,3.4]],
  "clientTimestamp":"2026-01-01T00:00:00Z"
}
```

This sample is a **schema illustration**, not a valid closed clinical contour. Production validation must reject invalid topology, coordinates and stale revisions. The server returns the new revision and affected dependency IDs; the client then refreshes only those objects.

### 18.4 Sequence: opening and interacting with a dose overlay

```mermaid
sequenceDiagram
  participant U as User
  participant C as Client cache/renderer
  participant A as ASP.NET Core
  participant O as Object store
  U->>C: Select CT + RTSS + Dose
  C->>A: GET object graph / display manifests
  A-->>C: Versioned geometry, references, chunk index
  C->>A: GET missing chunks (bounded, parallel)
  A->>O: Read authorized immutable chunks
  O-->>A: Binary data
  A-->>C: Binary chunks + hashes
  C->>C: Decode, reslice, GPU upload
  loop Scroll / pan / zoom / window-level
    U->>C: Interaction
    C->>C: Update local view and render
  end
  Note over C,A: No backend request or bulk transfer in steady-state loop
```

### 18.5 Sequence: clinical edit and invalidation

```mermaid
sequenceDiagram
  participant C as Presentation
  participant A as ASP.NET Core
  participant DB as PostgreSQL
  participant S as SignalR
  C->>C: Edit ROI locally; preview/undo
  C->>A: POST command + expected revision
  A->>A: Authorize + validate topology + dependencies
  A->>DB: Atomic new revision + invalidation + audit/outbox
  DB-->>A: Commit
  A-->>C: New revision ID + invalidated results
  A->>S: Publish revision event
  S-->>C: ObjectRevisionChanged
  C->>C: Update local cache keys, reload changed contour only
```

---

## 19. Three separate data models and mappings

**Do not equate runtime GPU objects, interoperability DICOM datasets and normalized storage entities.** They have different purposes and lifecycles. A dedicated mapping layer converts between them, preserves source objects, and records every transformation.

```mermaid
flowchart LR
  EXT[DICOM / custom external model] -->|Parse + reconcile| CAN[Canonical clinical domain model]
  CAN -->|Persist revisions + blobs| STO[Storage model: PostgreSQL + object store]
  STO -->|Manifest + chunks| RUN[Client runtime display model]
  RUN -->|Validated commands/deltas| CAN
  CAN -->|Explicit export mapping| EXT
```

### 19.1 Runtime presentation model

**Goal:** low-latency interactive viewing with minimal network traffic. This is a transient, revision-keyed model, not the source of clinical truth.

| Runtime object | Important fields | Ownership / lifetime |
|---|---|---|
| `PatientWorkspaceState` | patient/course IDs, open tabs, active context, layout, history | Client; persisted as safe snapshot |
| `SceneGraph` | viewports, render layers, visible objects, transforms | Client; per workspace |
| `ImageVolumeHandle` | revision ID, dimensions, spacing, orientation, LPS transform, chunk map | Client; active series |
| `ImageBrickCache` | chunk key, typed-array buffer, resolution level, checksum, LRU | Client RAM/optional protected disk |
| `StructureOverlay` | RTSS revision, ROI IDs, contour polylines/meshes, style, visibility | Client; active overlays |
| `DoseVolumeHandle` | dose revision, units, grid geometry, scaling, normalization, chunk map | Client; active dose |
| `RegistrationHandle` | source/target frames, transform type, matrix/field reference, approval | Client read-only display mapping |
| `PlanDisplayModel` | beam geometry, control points, machine model ID, approval state | Client preview |
| `ViewportState` | plane, slice/crosshair LPS, camera, WL, zoom/pan, overlays | Client; frequent updates |
| `DraftEditBuffer` | base revision, pending commands, undo/redo, save status | Client; must reconcile with backend |
| `RenderResources` | GPU textures, buffers, shaders, meshes | Client; disposable and rebuildable |

**Runtime constraints:** consistent DICOM patient LPS coordinates and explicit transform chains; precise units; no silent mixing of frames; memory budgets; GPU context-loss reconstruction; version-keyed cache; client display interpolation labeled separately from clinical dose computation.

### 19.2 Interoperability data model

**Goal:** preserve external semantics and enable loss-aware import/export.

| External concept | Canonical representation | Preservation / validation |
|---|---|---|
| Patient/issuer and demographics | `ExternalPatientIdentity` → `PatientIdentityLink` | Match issuer + ID; prevent ambiguous merge |
| Study/Series/SOP Instance UIDs | `DicomObjectDescriptor` | Preserve original UIDs and raw bytes |
| CT/MR/PET/CBCT image instances | `ImageSeriesDescriptor` + `ImageVolume` | Orientation, spacing, photometric/pixel semantics |
| Frame of Reference UID | `SpatialFrame` | Explicit patient-space mapping |
| RT Structure Set | `StructureSetImport` + `RoiReference` | ROI number/name/type, contour-image references |
| RT Plan | `PlanImport` + `BeamImport` | Referenced RTSS, beam/control points, machine semantics |
| RT Dose | `DoseImport` | Dose units/type/summation, scaling, grid geometry, plan refs |
| Spatial Registration | `RegistrationImport` | Source/target frames, matrix/deformation semantics |
| OIS/QA exchange | `ExternalWorkflowRecord` | Revision correlation and receiver reconciliation |
| Custom API | `ExternalObjectEnvelope` | Provider ID, schema, provenance, units and references |

**External envelope fields:** `sourceSystemId`, `connectorVersion`, `sourceObjectId`, `patientId+issuer`, `studyUid`, `seriesUid`, `sopInstanceUid`, `sopClassUid`, `frameOfReferenceUid`, `mediaType`, `checksum`, `retrievalUri`, `receivedAt`, `mappingVersion`, `validationFindings`.

DICOM RT objects are not simply nested under a single image series. Resolve their **Referenced SOP Instance UIDs**, Frame of Reference and other DICOM references as graph edges. Imported raw objects remain immutable. Export regenerates conformant objects using an explicit mapping table, DICOM conformance profile, identifier strategy and preflight checks. Round-trip testing must compare clinically meaningful semantics, not just file bytes.

### 19.3 Persistent storage model

**Goal:** transactional metadata, immutable clinical revisions, content-addressed large artifacts and auditability.

**PostgreSQL conceptual schema (simplified):**

| Table | Primary key / important columns | Key relationships |
|---|---|---|
| `patients` | `patient_id UUID`, demographics, status | Root clinical identity |
| `patient_identifiers` | `id`, `patient_id`, issuer, identifier, source | Unique issuer+identifier per scope; reviewed merges |
| `courses` | `course_id`, `patient_id`, intent, status | Many courses per patient |
| `studies` | `study_id`, `patient_id`, study_uid, date | Many studies per patient |
| `series` | `series_id`, `study_id`, series_uid, modality | Many series per study |
| `dicom_instances` | `instance_id`, sop_uid, sop_class_uid, series_id, artifact_id | Raw instance registry; collision handling |
| `spatial_frames` | `frame_id`, frame_uid, convention | Referenced by images/structures/dose |
| `clinical_objects` | `object_id`, patient_id, kind, logical_name, lifecycle | Generic logical object identity |
| `object_revisions` | `revision_id`, object_id, revision_no, status, manifest_hash, created_by | Immutable versions |
| `object_references` | `source_revision_id`, `target_revision_id`, `relation_type`, validation_state | Many-to-many typed reference graph |
| `image_volumes` | `revision_id`, geometry_json, artifact_manifest_id, frame_id | Image representation |
| `structure_sets` | `revision_id`, source_rtss_uid, roi_index_artifact_id | Structure representation |
| `plans` | `revision_id`, prescription_revision_id, machine_model_revision_id | Plan snapshot |
| `beams` | `beam_id`, plan_revision_id, geometry/trajectory artifact ref | Beam/control-point content |
| `dose_results` | `revision_id`, plan_revision_id, dose_type, units, grid_manifest_id | Calculated/imported dose |
| `registrations` | `revision_id`, source_frame_id, target_frame_id, transform_artifact_id | Explicit spatial mapping |
| `calculation_runs` | `run_id`, input_manifest_hash, engine_version, job_id, result_revision_id | Reproducibility |
| `jobs` | `job_id`, state, lease_owner, lease_until, attempt, checkpoint_artifact_id | Durable execution |
| `approvals` | `approval_id`, target_revision_id, role, signer, decision, timestamp | Revision-bound approvals |
| `exports` | `export_id`, plan_revision_id, destination, status, receipt_hash | Reconciled handoff |
| `workspaces` | `workspace_id`, user_id, patient_id, snapshot_version, state_json | Presentation restoration |
| `artifacts` | `artifact_id`, content_hash, byte_length, media_type, storage_key, state | Blob metadata |
| `artifact_chunks` | `artifact_id`, chunk_key, offset/length, checksum, codec | Indexed selective retrieval |
| `audit_events` | `event_id`, actor, action, target_revision_id, outcome, integrity_hash | Protected append-only trail |
| `outbox_events` | `event_id`, kind, payload, published_at | Reliable side effects |

Use constraints and indexes for UID lookup, patient/course access, object reference traversal, revision ordering, job leases and audit retention. Consider `JSONB` for flexible geometry/config metadata, but keep safety-critical relationships and status in typed columns with database constraints. Use EF Core/Npgsql migrations with compatibility windows and rollback plans.

**Object-store layout (logical):**

```text
artifacts/
  sha256/<hash>/original.dcm
  sha256/<hash>/volume-manifest.json
  sha256/<hash>/level-0/chunk-0001.bin
  sha256/<hash>/dose-grid/brick-0001.bin
  sha256/<hash>/contours/roi-001.bin
  sha256/<hash>/registration/deformation.bin
  sha256/<hash>/compute/checkpoint.bin
```

This is illustrative. Storage keys should not contain patient names or identifiers. Large artifacts are immutable, checksum-verified and referenced by manifest; garbage collection only after retention and reference checks. Publishing a new revision must not expose a missing or partial artifact.

### 19.4 Mapping and ownership rules

| From → To | Transformation | Validation |
|---|---|---|
| DICOM image → canonical image | Decode pixel representation; derive voxel-to-LPS; preserve raw SOP instances | Orientation, spacing, slice continuity, frame consistency |
| DICOM RTSS → canonical structures | Resolve contour/image refs; map ROI identifiers and geometry | Closed contour/topology, reference integrity |
| DICOM RT Plan → canonical plan | Map beam/control-point semantics and machine refs | Supported technique, commissioned model |
| DICOM RT Dose → canonical dose | Apply DoseGridScaling, units, grid geometry and references | Grid coverage, dose type/summation, plan linkage |
| Canonical → storage | Serialize immutable revision and artifacts | Hash, atomic publication, schema version |
| Storage → runtime | Generate manifest/chunks, load display geometry | Authorized revision, checksum, correct units |
| Runtime edit → canonical | Apply validated delta command against expected revision | Permissions, concurrency, dependency invalidation |
| Canonical → DICOM export | Conformance-specific mapping and UID/reference generation | Preflight, receiving-system reconciliation |

**Source of truth:** PostgreSQL + immutable artifacts are authoritative for the TPS. The client cache is disposable. The external DICOM server/OIS remains authoritative for its own records according to the agreed integration ownership matrix; importing does not imply TPS ownership of delivered treatment history.

---

## 20. Data contracts and schema governance

Create versioned schemas in the monorepo for:

- `ClinicalObjectGraphDto`, `DisplayManifestDto`, `ChunkDescriptorDto`, `ViewportSnapshotDto`
- `ImageGeometryDto`, `DoseGeometryDto`, `StructureOverlayDto`, `RegistrationDto`
- `ClinicalCommandEnvelope`, `RevisionCommitResult`, `InvalidationEvent`
- `JobManifest`, `JobProgressEvent`, `CalculationResultManifest`
- `ImportSourceDescriptor`, `ExternalObjectEnvelope`, `ImportValidationReport`
- `PlanApprovalRequest`, `ExportReconciliationResult`

**Geometry contract must specify:** patient LPS vs display RAS conventions, mm units, 4×4 matrix row/column order, voxel-center conventions, handedness, origin, interpolation and rounding. **Dose contract must specify:** Gy/cGy and dose-to-medium/water, absolute/relative mode, DoseGridScaling for DICOM, normalization, dose summation type, uncertainty and engine provenance. **Contour contract must specify:** planar versus mesh representations, ROI ID/number mapping, winding and topology. **Version contract must specify:** immutable revision IDs, ETags, hashes, migration version and backward compatibility.

Generate TypeScript clients from OpenAPI and keep .NET DTOs as contract sources (or adopt schema-first generation). Add contract tests to ensure browsers and desktop hosts interpret geometry and dose identically. Never pass raw in-memory .NET domain entities across the network.

---

## 21. Interface-to-use-case verification matrix

| Use case | Primary interfaces | Data model exercised | Verification scenario |
|---|---|---|---|
| Open patient and explore datasets | IF-01, IF-05, IF-07 | Stored graph → runtime workspace | Multiple series/RTSS/plans and unresolved references |
| Import DICOM folder | IF-02, IF-05 | External DICOM → canonical → storage | Duplicates, UID collision, missing RTSS, mixed patient IDs |
| Query/retrieve remote PACS | IF-03, IF-05 | DIMSE/DICOMweb → canonical | Partial retrieval, retry, TLS, transfer syntax |
| Open via custom API | IF-04, IF-05 | Custom envelope → canonical | Version mismatch, units and frame mapping |
| Scroll/zoom/pan/overlay | IF-05, IF-06 only for initial/cache-miss load | Storage chunks → runtime scene | Network disconnected after prefetch; zero interaction-loop bulk transfer |
| Contour editing | IF-08, IF-16 | Runtime draft → new stored RTSS revision | Concurrent edit conflict; stale dose invalidated |
| Beam editing | IF-09, IF-16 | Runtime preview → plan revision | Machine limit violation; dependent QA invalidated |
| Calculate dose | IF-10, IF-11, IF-06 | Stored job manifest → worker result → runtime dose | Worker crash, retry, no partial clinical release |
| Compare plans | IF-12, IF-05/06 | Multiple plan/dose revisions | Different frames without registration blocked |
| Approve/export | IF-13, IF-14 | Stored revision, audit and external exchange | Missing QA, receiver MU mismatch |
| Restore workspace | IF-15, IF-01, IF-05/06 | Workspace snapshot + versioned cache | Crash, stale cache, revoked access, incomplete jobs |

---

## 22. Nonfunctional acceptance criteria for the boundary

These are **proposed test targets**, not approved clinical specifications:

1. **No per-frame RPC:** instrument network requests while scrolling, panning, zooming and changing WL for 30 seconds with all required data cached. Expect zero HTTP/WebSocket payloads carrying pixel/contour/dose bulk data.
2. **Cache miss behavior:** when scrolling beyond resident data, request only required chunks; rendering may show a loading state rather than silently substitute incorrect pixels.
3. **Memory limits:** define explicit per-platform RAM/GPU/cache budgets and verify eviction/reload under multiple concurrent series and dose overlays.
4. **Revision consistency:** server invalidation changes cache keys; stale cached dose must be visibly marked stale and never used for approval.
5. **Crash recovery:** restart with three open series, two RTSS overlays and two plans; restore exact object references, view layout and local camera state, subject to access rights.
6. **Security:** ensure chunk URLs are short-lived, patient-scoped and revocable; clear or rekey caches on logout, user switch and patient-access revocation.
7. **Numerical consistency:** compare voxel-to-patient coordinates, contour placement and dose probes across Windows, macOS and browser reference datasets within approved tolerances.
8. **Disconnected behavior:** already cached images may remain displayable only within approved offline policy; no edits, approvals or exports should appear committed while disconnected.

---

## 23. Updated architecture decisions

| ADR | Decision | Status |
|---|---|---|
| ADR-015 | Presentation owns active image/RTSS/dose working set and local render loop | Proposed |
| ADR-016 | No backend round trip for steady-state scroll/zoom/pan/WL | Proposed |
| ADR-017 | Immutable display manifests + chunked binary data + version-keyed cache | Proposed |
| ADR-018 | REST/OpenAPI commands, SignalR events, HTTP bulk chunk retrieval | Proposed |
| ADR-019 | Separate runtime, canonical interoperability and persistent storage models | Proposed |
| ADR-020 | DICOM reference graph with explicit spatial frames and revisions | Proposed |
| ADR-021 | Client edits are drafts until backend validation/commit | Proposed |
| ADR-022 | Clinical calculations and approval gates remain server/worker authoritative | Proposed |

Formal ADR files are landed at the corresponding feature entry review; table rows are the proposal record.

---

## 24. Recommended engineering work packages

1. **Data/geometry contract spike:** load CT, RTSS, RT Plan and RT Dose; verify geometry, transforms and dose scaling with golden datasets.
2. **Client cache/render spike:** compare chunked 3D volumes vs 2D slice tiles; benchmark browser/desktop CPU/GPU memory and network traces.
3. **API contract spike:** implement IF-01/05/06/07 with OpenAPI, manifest versioning, ETags, checksums and client generation.
4. **Edit workflow spike:** implement IF-08/09 with optimistic concurrency, local undo, atomic revisions and invalidation events.
5. **Persistence spike:** implement object graph schema, artifact publication, checksum verification, backup/restore and migration.
6. **Recovery spike:** simulate client crash, worker crash and service restart with active multi-series/RTSS/plan workspace.
7. **Interoperability spike:** same dataset from folder, DIMSE, DICOMweb and custom adapter; compare canonical graph and provenance.

---

## 25. v0.3 change summary

- **Clarified the client/backend boundary:** display data and interactive rendering reside in presentation; clinical state and release gates remain backend authoritative.
- **Eliminated per-interaction bulk transfer:** local rendering, chunked on-demand loading, versioned manifests and cache invalidation.
- **Defined critical interfaces:** protocols, payload shapes, invariants, and mapping to user operations.
- **Separated three data models:** runtime presentation objects, interoperability envelopes/canonical mappings, and PostgreSQL/object-store persistence.
- **Added verification criteria:** cross-platform numerical semantics, network-free interaction loop, safe editing and recovery.

**Review note:** Before implementation, settle the authoritative geometry/dose serialization schemas, browser PHI cache policy, and clinical performance acceptance thresholds. Those decisions affect virtually every module and should be baselined early.
