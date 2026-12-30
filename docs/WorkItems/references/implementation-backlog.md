# Modern TPS Implementation Backlog

**Version:** 1.0 | **Status:** Proposed engineering backlog
**Source:** Modern TPS Functional Requirements Specification (TPS-FR-001–189); Modern TPS Software Architecture Design v0.3.

> Five epics, five features per epic, five or six implementation tasks per feature. Scope is the full proposed product, including separately gated advanced capabilities; this is not a commitment to ship all modules in one release.

## Backlog conventions

- **IDs:** `E#` epic, `F#.#` feature, `T#.#.#` task.
- **Done:** Every task has a concrete deliverable and an acceptance check. In addition, all code changes require review, tests, threat/risk impact review where relevant, documentation and CI pass.
- **Dependencies:** Feature order indicates a suggested dependency path, not a strict waterfall. Integrate vertical slices continuously.
- **Requirements:** Feature-level references are representative; create a formal many-to-many traceability matrix before design baseline approval.
- **Clinical safety:** Experimental/optional modules cannot bypass commissioning, approval, independent QA or release gates.

## Epic summary

| Epic | Focus | Features | Tasks | Primary outcome |
|---|---|---:|---:|---|
| E1 | Platform, Deployment and Engineering Foundation | 5 | 25 | Deployable, secure, observable product foundation |
| E2 | Clinical Data, Interoperability and Workspace | 5 | 26 | Canonical clinical repository and recoverable navigation |
| E3 | Client Rendering, Imaging and Contouring | 5 | 27 | Low-latency client-side visualization and contouring |
| E4 | Planning, Computation and Clinical Decision Workflow | 5 | 27 | Validated planning, computation and clinical release |
| E5 | Advanced Workflows, Verification and Product Hardening | 5 | 25 | Advanced modules and release qualification |

## Cross-epic critical path

1. **E1/F1.1–F1.3 → E2/F2.1:** shared contracts, auth, PostgreSQL, artifacts and immutable revisions.
2. **E2/F2.1–F2.2 → E3/F3.1–F3.2:** canonical image/RTSS/plan/dose graph and display manifests enable local rendering.
3. **E3/F3.3–F3.4 + E4/F4.1–F4.3:** verified spatial geometry, machine models and native compute enable trustworthy planning.
4. **E4/F4.5 + E2/F2.3:** QA, approvals, export and receiver reconciliation form first clinically meaningful end-to-end release slice.
5. **E5:** adaptive/particle optional packages and cross-cutting safety, security, interoperability, migration and operational validation.

## Detailed backlog

## E1. Platform, Deployment and Engineering Foundation

**Epic outcome:** A reproducible, installable and operable cross-platform TPS foundation.

### F1.1. Monorepo and modular backend
**Traceability:** AR-003/004; TPS-FR-147,186.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T1.1.1 | **Create monorepo solution layout** | Set up apps/web, desktop, server, worker; src/modules/contracts; native, connectors, tests, deployment and docs; enforce ownership. | Repository builds from clean checkout on supported build agents. |
| T1.1.2 | **Bootstrap ASP.NET Core host** | Create single server host, health endpoints, configuration layers and dependency injection. | One deployable server starts and reports readiness. |
| T1.1.3 | **Define module boundaries** | Create module contracts for patient, imaging, structures, planning, dose, approval, interoperability and workspace. | Architecture tests reject forbidden cross-module references. |
| T1.1.4 | **Establish contract generation** | Generate TypeScript API client from versioned OpenAPI; standardize errors, IDs, units and pagination. | Contract tests pass for client and backend. |
| T1.1.5 | **Implement feature/capability registry** | Gate modalities, engines, site commissioning, licenses and regulatory regions. | Uncommissioned functionality blocked at API and UI. |

### F1.2. Cross-platform client and one-click install
**Traceability:** AR-001/009; TPS-FR-168-178,165.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T1.2.1 | **Bootstrap shared React shell** | Build route framework, patient context header, navigation, keyboard/accessibility and localization skeleton. | Same UI runs in browser and desktop shell. |
| T1.2.2 | **Prototype desktop host** | Compare Tauri and .NET WebView host against Windows/macOS graphics, local service and security needs. | Record ADR with qualified platform matrix. |
| T1.2.3 | **Package signed installers** | Implement Windows signed installer and macOS signed/notarized package with bundled prerequisites. | Fresh install requires no SDK or manual database setup in connected mode. |
| T1.2.4 | **Implement first-run connection wizard** | Support managed server profile, TLS validation, proxy/cert diagnostics and optional standalone selection. | User can connect and open workspace after one-click install. |
| T1.2.5 | **Implement upgrade, rollback and repair** | Version-check client/server, stage updates, preserve user data, test failed install recovery. | Upgrade and rollback preserve clinical data and settings. |

### F1.3. Persistence, identity and security
**Traceability:** TPS-FR-163-164,183-185.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T1.3.1 | **Provision PostgreSQL and migrations** | Implement EF Core/Npgsql, module schemas, schema migration and version checks. | Migration and rollback rehearsed against sample database. |
| T1.3.2 | **Implement immutable artifact store** | Add S3-compatible storage abstraction, checksums, staged publication, content-addressed keys. | Corrupt/partial blobs never become available as clinical artifacts. |
| T1.3.3 | **Integrate enterprise authentication** | Use OIDC, token/session lifecycle and user provisioning. | Unauthorized requests denied; session expiry handled. |
| T1.3.4 | **Enforce contextual authorization** | Implement RBAC and patient/course/site permissions in command/query handlers. | UI and API enforce same permissions. |
| T1.3.5 | **Establish secrets and encryption** | Manage certs, encryption at rest, short-lived artifact access and cache PHI policy. | Threat-model controls tested and documented. |

### F1.4. CI/CD, quality and release evidence
**Traceability:** TPS-FR-165,182,186.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T1.4.1 | **Build multi-platform pipelines** | Compile .NET, React, native components and Windows/macOS packages. | Reproducible build from pinned dependencies. |
| T1.4.2 | **Implement automated test gates** | Run unit, contract, integration, UI, security and numerical regression suites. | Required gates block merge/release on failure. |
| T1.4.3 | **Generate signed release artifacts** | Produce SBOM, provenance, checksums, signed containers/installers and release manifest. | Each artifact traceable to source and toolchain. |
| T1.4.4 | **Create clinical test dataset governance** | Version golden DICOM, geometry, dose and QA fixtures with approved tolerances. | Test data provenance and expected outcomes recorded. |
| T1.4.5 | **Define controlled deployment workflow** | Separate build candidate, verification, approval, site qualification and activation. | No CI pipeline bypasses clinical release authorization. |

### F1.5. Observability, audit and operations
**Traceability:** TPS-FR-113,166-167,183,187-188.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T1.5.1 | **Instrument structured logs** | Use Serilog event schema, correlation IDs, PHI redaction and error taxonomy. | No raw PHI in routine diagnostic logs. |
| T1.5.2 | **Instrument metrics and tracing** | Add OpenTelemetry for API, imports, chunk loading, workers and job latency. | End-to-end operation traceable by correlation ID. |
| T1.5.3 | **Build tamper-evident clinical audit** | Persist append-only clinical events, actor, revision, outcome and integrity chaining. | Audit verification detects unauthorized alteration. |
| T1.5.4 | **Add operational dashboards** | Monitor database, storage, queue, GPU, transfer failures and workspace recovery. | Actionable alarms on representative failures. |
| T1.5.5 | **Implement backup/restore drills** | Back up PostgreSQL, artifacts and config at consistent restore point; exercise read-only downtime. | Restore detects missing objects and requires safe reactivation. |


## E2. Clinical Data, Interoperability and Workspace

**Epic outcome:** A safe, navigable, versioned repository ingesting DICOM and custom sources with workspace recovery.

### F2.1. Canonical clinical graph and revision model
**Traceability:** TPS-FR-001-011,180-181.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T2.1.1 | **Design patient/course identity schema** | Implement patient identifiers with issuer, course, study, series and duplicate reconciliation. | Ambiguous patient identity cannot merge silently. |
| T2.1.2 | **Implement typed object/reference graph** | Represent DICOM image, RTSS, plan, dose, registration as many-to-many typed references. | Multiple series/RTSS/plans and cross-references represented. |
| T2.1.3 | **Implement immutable revision entities** | Add object/revision tables, statuses, hashes and provenance manifests. | Approved revision cannot be overwritten. |
| T2.1.4 | **Implement dependency invalidation** | Track image, registration, contour, prescription, machine, beam and dose dependencies. | Upstream change invalidates stale downstream results. |
| T2.1.5 | **Implement concurrency and edit leases** | Use ETags, optimistic conflict responses, optional renewable leases and audit. | Two editors cannot silently overwrite same revision. |
| T2.1.6 | **Implement historical plan compatibility** | Define read-only/migration adapters and explicit unsupported-feature reporting. | Legacy plan does not silently change clinical meaning. |

### F2.2. DICOM folder and remote import
**Traceability:** TPS-FR-012,039,138-146.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T2.2.1 | **Implement folder scan and DICOM parser** | Recursive scan, DICOM validation, instance registry, checksum and UID collision checks. | Mixed images/RTSS/plan/dose imported with diagnostics. |
| T2.2.2 | **Implement DIMSE connector** | Support configured C-ECHO, C-FIND, C-MOVE/C-GET and C-STORE receiver as applicable. | Query/retrieve retries and failure states verified. |
| T2.2.3 | **Implement DICOMweb connector** | Implement QIDO-RS, WADO-RS, STOW-RS profiles and secure auth. | Partial transfers and capability mismatches handled. |
| T2.2.4 | **Implement staged import pipeline** | Quarantine, parse, identity match, reference resolution, preview and atomic publish. | Incomplete references remain flagged and non-releasable. |
| T2.2.5 | **Build import status UX** | Show source, progress, unresolved dependencies, conflicts and retry/cancel. | User can diagnose missing objects and resume import. |

### F2.3. Custom API and external integration contracts
**Traceability:** TPS-FR-140-147,149.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T2.3.1 | **Define versioned connector SDK** | Specify query, discover, fetch, capabilities, cancel and source provenance contracts. | Mock provider passes conformance tests. |
| T2.3.2 | **Implement custom API adapter** | Build authenticated HTTPS adapter with schema mapping and units/frame validation. | Custom source produces same canonical graph as DICOM. |
| T2.3.3 | **Implement interface capability profiles** | Record SOP classes, transfer syntaxes, versions and receiver support. | Unsupported operations blocked before transfer. |
| T2.3.4 | **Implement outbound transfer journal** | Track destination, checksums, receipts, retries, idempotency and reconciliation. | Failed transfer never marked delivered. |
| T2.3.5 | **Build connector security tests** | Test invalid cert, wrong patient, malformed data, timeouts and rate limiting. | Failure remains contained and auditable. |

### F2.4. Object explorer and multi-dataset navigation
**Traceability:** TPS-FR-002,014-015,095,168-174.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T2.4.1 | **Build patient/course explorer** | Show studies, multiple series, RTSS, plans, dose and relation badges. | Any object reachable without re-import. |
| T2.4.2 | **Implement object-centric routing** | Deep links by object/revision and direct open actions for each supported display. | Deep link restores exact authorized revision. |
| T2.4.3 | **Implement multi-view workspace** | Tabs, linked MPR, side-by-side series, multiple RTSS overlays and dose comparison. | Different frames require explicit registration. |
| T2.4.4 | **Implement search and filters** | Search modality, date, ROI, plan, approval, source and identifiers. | Similar patients remain distinguishable. |
| T2.4.5 | **Implement navigation state and saved views** | Preserve selected objects, viewport positions, overlays, back/forward and layouts. | Switching plans restores previous view state. |

### F2.5. Workspace persistence and crash recovery
**Traceability:** TPS-FR-006,009-010,188.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T2.5.1 | **Define workspace snapshot schema** | Version UI state separately from clinical objects and persist per user/context. | Snapshot never grants clinical approval. |
| T2.5.2 | **Implement durable command journal** | Persist acknowledged edit commands with idempotency and expected revision. | Acknowledged edit survives client crash. |
| T2.5.3 | **Implement startup recovery** | Reconcile snapshots, committed revisions, cached manifests and running jobs. | Restore after simulated crash with multi-series overlays. |
| T2.5.4 | **Handle disconnected and stale state** | Mark unsynced drafts, access revocation and invalidated objects; block offline approval. | No stale cache silently used as current clinical result. |
| T2.5.5 | **Automate recovery fault tests** | Simulate process crash, power loss, network drop, storage outage and worker death. | Measured RPO/RTO and safe state documented. |


## E3. Client Rendering, Imaging and Contouring

**Epic outcome:** Responsive local display and editing of image, RTSS, dose and plan geometry without per-interaction bulk transfer.

### F3.1. Display manifests, chunk streaming and cache
**Traceability:** AR-010-012; TPS-FR-014-015,177.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T3.1.1 | **Define image/dose/RTSS display schemas** | Specify voxel-to-LPS matrix, units, chunk codecs, hashes and reference IDs. | Schemas validated against golden DICOM fixtures. |
| T3.1.2 | **Implement manifest and chunk APIs** | Expose authorized versioned metadata, HTTP range/chunk retrieval, ETags and checksums. | Client retrieves only requested immutable chunks. |
| T3.1.3 | **Implement client working-set cache** | Decode typed arrays, manage RAM/GPU/optional secure disk LRU, prefetch adjacent data. | Bounded memory and no cross-user PHI leakage. |
| T3.1.4 | **Implement local interaction loop** | Perform scroll, zoom, pan, window/level and opacity locally. | No bulk network traffic during fully cached interaction. |
| T3.1.5 | **Implement cache invalidation** | Consume revision events and reload only affected manifests/chunks. | Stale dose/RTSS clearly identified. |
| T3.1.6 | **Benchmark cold/warm interactions** | Measure first paint, frame rate, GPU usage, cache misses and slow-network behavior. | Performance targets recorded on qualified hardware. |

### F3.2. 2D/3D medical image viewer
**Traceability:** TPS-FR-012-022,092.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T3.2.1 | **Implement MPR reslicing** | Axial, sagittal, coronal and oblique views with patient LPS coordinates. | Reference landmarks consistent across planes. |
| T3.2.2 | **Implement multimodality fusion** | Overlay CT/MR/PET/CBCT with opacity, color map and side-by-side. | Primary/secondary series clearly identified. |
| T3.2.3 | **Implement 3D rendering** | Volume/mesh rendering, measurements and 3D anatomical context. | GPU context loss recoverable without data corruption. |
| T3.2.4 | **Implement 4D and derived views** | Group respiratory phases and show derived datasets with provenance. | Phase mapping and source visible. |
| T3.2.5 | **Implement image quality preflight** | Detect missing slices, orientation/spacing inconsistency, truncation and FOV issues. | Unsafe image limitations surfaced before planning. |

### F3.3. Registration and spatial geometry
**Traceability:** TPS-FR-023-031,143.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T3.3.1 | **Define spatial transform library** | Specify LPS, voxel centers, matrix layout, transform composition and uncertainty. | Cross-platform coordinate golden tests pass. |
| T3.3.2 | **Implement rigid registration workflow** | Manual/landmark/automatic registration and accepted transform versions. | Method, settings and reviewer captured. |
| T3.3.3 | **Implement fusion quality review** | Checkerboard, landmarks, difference views and active transform selection. | Unapproved transform cannot silently drive clinical use. |
| T3.3.4 | **Integrate deformable registration engine** | Run validated field computation and store field/algorithm provenance. | Unsupported anatomy/algorithm use blocked or warned. |
| T3.3.5 | **Implement transform dependency management** | Invalidate propagated structures/dose when approved transform changes. | No stale spatial mapping presented as current. |

### F3.4. RTSS contour editing and structure lifecycle
**Traceability:** TPS-FR-032-045.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T3.4.1 | **Implement ROI model and nomenclature** | Store ROI identity, aliases, codes, type, color and approval. | Duplicate/missing mappings detected. |
| T3.4.2 | **Implement local contour tools** | Brush, polygon, erase, interpolation, smoothing and undo/redo. | Interactive preview works without round-trip. |
| T3.4.3 | **Implement geometry validation** | Validate closure, intersections, slice topology and out-of-volume regions. | Invalid contour rejected with ROI/slice diagnostics. |
| T3.4.4 | **Implement derived structure operations** | Margins, rings, boolean operations, crops and derivation recipes. | Derived structure reproducible from source IDs. |
| T3.4.5 | **Implement RTSS import/export reconciliation** | Map ROI numbers, frame refs, original names and external revisions. | No silent overwrite of reviewed structures. |
| T3.4.6 | **Implement contour revision review** | Compare overlays, volumes and changes; lock approved structures. | Edits invalidate dependent draft plans/dose. |

### F3.5. Dose/beam visualization and comparison
**Traceability:** TPS-FR-056,092-099,181.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T3.5.1 | **Implement dose overlay renderer** | Load dose bricks, apply scaling, units, isodose lines and color wash. | Dose-to-water/medium and normalization labeled. |
| T3.5.2 | **Implement local dose probe and hotspots** | Map displayed voxels to dose grid and show exact source revision. | Probe agrees with reference grid within approved tolerance. |
| T3.5.3 | **Implement beam geometry views** | BEV, jaws, MLC, isocenter, arcs and patient intersection. | Geometry synchronized with numeric parameters. |
| T3.5.4 | **Implement DVH presentation** | Render authoritative curves/metrics and label dose/structure revisions. | No stale DVH shown as approved. |
| T3.5.5 | **Implement synchronized plan comparison** | Side-by-side dose, structures, beam properties and difference views. | Incompatible frames/units cannot be silently compared. |


## E4. Planning, Computation and Clinical Decision Workflow

**Epic outcome:** Clinically governed calculation, optimization, evaluation, QA and export workflow.

### F4.1. Prescription, protocols and machine commissioning
**Traceability:** TPS-FR-046-064,157-162.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T4.1.1 | **Implement prescription model** | Support fractions, targets, dose levels, physician signoff and revision comparison. | Units and target association validated. |
| T4.1.2 | **Implement clinical goals and protocol templates** | Map ROI names, constraints, priorities and missing objective preflight. | Missing mapped ROI cannot silently drop goal. |
| T4.1.3 | **Implement versioned machine models** | Commissioned energies, geometry, accessories, HU curves and approval lifecycle. | Unapproved model cannot be used for final dose. |
| T4.1.4 | **Implement beam editor** | Create 3DCRT/IMRT/VMAT/electron fields with machine limit checks. | Invalid MLC/jaw/isocenter values rejected. |
| T4.1.5 | **Implement configuration release and mapping** | Version machine aliases, treatment unit mapping and effective dates. | Export uses approved physical machine mapping. |

### F4.2. Compute worker and durable orchestration
**Traceability:** TPS-FR-065-075,086,090-091.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T4.2.1 | **Define native engine ABI** | Version C ABI/process contract, memory ownership, errors, cancellation and capabilities. | Native crash cannot corrupt server clinical state. |
| T4.2.2 | **Implement durable job queue** | Use PostgreSQL leases, priorities, retries, cancellation and idempotent finalization. | Worker death leaves recoverable job state. |
| T4.2.3 | **Implement CPU/GPU resource manager** | Reserve compute resources, enforce quotas and protect interactive renderer. | Concurrent jobs do not starve review UI. |
| T4.2.4 | **Implement calculation input manifests** | Hash images, structures, beams, model, algorithm, settings and seeds. | Every result reproducible within defined tolerances. |
| T4.2.5 | **Implement checkpoint/result publication** | Store checkpoints when supported; verify completed artifacts before clinical availability. | Partial results never approved. |

### F4.3. Dose calculation and physical modeling
**Traceability:** TPS-FR-065-078.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T4.3.1 | **Integrate photon dose engine** | Adapt validated native photon algorithm and commissioned model selection. | Reference heterogeneity tests pass. |
| T4.3.2 | **Integrate electron dose engine** | Support applicator/cutout and commissioned constraints. | Unsupported geometry blocked. |
| T4.3.3 | **Implement density/material mapping** | Use CT calibration, overrides, bolus/couch and model versions. | Input manifest captures every material mapping. |
| T4.3.4 | **Implement dose grid and MC precision** | Configure grid extent/resolution, histories/uncertainty and coverage preflight. | Coarse, clipped or noisy dose flagged. |
| T4.3.5 | **Implement dose result semantics** | Persist beam/composite dose, dose type, units, normalization and uncertainty. | Incompatible quantities cannot be summed. |
| T4.3.6 | **Implement deterministic regression** | Compare engine versions and platform/GPU outputs with clinical golden datasets. | Numerical deviations reported and gated. |

### F4.4. Optimization and automated planning
**Traceability:** TPS-FR-079-091,148-156.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T4.4.1 | **Implement optimizer objective model** | Separate clinical goals from cost functions, hard/soft constraints and units. | Generated objectives inspectable. |
| T4.4.2 | **Integrate IMRT/VMAT optimizer** | Execute native engine and produce deliverable apertures/control points. | Machine limits and infeasibility reported. |
| T4.4.3 | **Implement optimization run history** | Track objectives, versions, seeds, progress, cancel/resume and alternatives. | Every candidate is reproducible draft. |
| T4.4.4 | **Implement Pareto and sensitivity review** | Expose tradeoff candidates and estimated constraint impacts. | Estimates clearly not clinical outcomes. |
| T4.4.5 | **Implement controlled automation hooks** | Signed scripts/AI adapters, model provenance, sandbox and human review. | No automated approval or unsupported model use. |

### F4.5. Plan evaluation and clinical safety gates
**Traceability:** TPS-FR-092-113,179-181.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T4.5.1 | **Implement authoritative DVH and metrics** | Calculate Dxx/Vxx, coverage, hotspots, conformity and criteria with provenance. | Metric definitions and versions recorded. |
| T4.5.2 | **Implement QA workflow** | Create QA plan, import measurement, independent MU check and configured tolerance. | QA tied to exact plan revision. |
| T4.5.3 | **Implement physician/physicist approvals** | Role-separated signoff and immutable approval evidence. | Stale revision invalidates prior approval. |
| T4.5.4 | **Implement release preflight** | Check identity, FOV, contours, dose, machine, QA, permissions and overrides. | Critical unmet gate blocks release. |
| T4.5.5 | **Implement DICOM RT export and OIS reconciliation** | Export linked RT Plan/RTSS/Dose; compare receiver patient, beam and MU identifiers. | Mismatch not marked successful handoff. |
| T4.5.6 | **Implement clinical reporting** | Generate versioned report with warnings, models, algorithm, approvals and timestamps. | Reopening report reproduces original context. |


## E5. Advanced Workflows, Verification and Product Hardening

**Epic outcome:** Optional advanced workflows and verified, supportable clinical release.

### F5.1. Adaptive planning workflows
**Traceability:** TPS-FR-114-125.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T5.1.1 | **Implement adaptive session/course model** | Link reference plan, daily image, fraction and treatment history. | No cross-patient/fraction association. |
| T5.1.2 | **Implement daily image and anatomy validation** | Check CBCT/MR quality, density mapping, registration and contour review. | Unsupported density paths blocked. |
| T5.1.3 | **Implement position/shape adaptation** | Recalculate/reoptimize using versioned changes and qualified review. | Adapted result remains draft until approved. |
| T5.1.4 | **Implement time-budget and fallback** | Track stage durations, job failures and authorized reference-plan fallback. | Failed adaptation preserves approved baseline. |
| T5.1.5 | **Implement accumulated dose review** | Map delivered fractions, validated deformation and uncertainty. | Unsupported accumulation clearly exploratory. |

### F5.2. Optional particle planning
**Traceability:** TPS-FR-126-137.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T5.2.1 | **Implement particle capability gating** | Gate machine, site, license, region and model versions. | Uncommissioned particle planning inaccessible. |
| T5.2.2 | **Implement proton PBS geometry and dose** | Support energy layers, spots, accessories and validated engine. | Geometry and dose reference tests pass. |
| T5.2.3 | **Implement robust proton optimization** | Setup/range scenarios, worst-case metrics and plan comparison. | Nonrobust plan flagged. |
| T5.2.4 | **Implement carbon and biological models** | Support validated physical/biological dose models with explicit units. | No implicit universal RBE model. |
| T5.2.5 | **Implement particle QA and export** | Generate ion QA and verify RT Ion receiver semantics. | Receiver conformance checked before release. |

### F5.3. System interoperability and migration hardening
**Traceability:** TPS-FR-011,138-147,186.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T5.3.1 | **Build DICOM conformance suite** | Test SOP/transfer syntax matrix, UID references and round-trip clinical meaning. | Published conformance profile backed by tests. |
| T5.3.2 | **Build OIS/QA integration simulators** | Simulate MOSAIQ-style exchange, failed receipts and changed beam identities. | No silent success or wrong-plan association. |
| T5.3.3 | **Implement legacy migration assessment** | Inspect Monaco historical plans, unsupported semantics and read-only fallback. | Differences explicit; original preserved. |
| T5.3.4 | **Implement compatibility/version migration tests** | Upgrade database, manifests, UI caches and calculation provenance. | Historical approved plans remain interpretable. |
| T5.3.5 | **Harden connector fault isolation** | Test malformed data, timeouts, cancellation and retry storms. | Connector faults do not corrupt patient repository. |

### F5.4. Clinical safety, cybersecurity and usability validation
**Traceability:** TPS-FR-163-189.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T5.4.1 | **Create risk-control traceability** | Map TPS-FR IDs to hazards, architecture controls and verification evidence. | Every safety-critical control has test evidence. |
| T5.4.2 | **Perform threat modeling and penetration tests** | Assess API, object URLs, local caches, native workers and external connectors. | Critical findings remediated before release. |
| T5.4.3 | **Execute clinical end-to-end scenarios** | Wrong patient, missing FOV, stale dose, changed registration, export mismatch. | System blocks unsafe transitions. |
| T5.4.4 | **Run formative/summative usability studies** | Test patient context, warnings, editing mode, navigation and recovery with clinical roles. | Use errors assessed and mitigated. |
| T5.4.5 | **Qualify supported platforms** | Test Windows/macOS/browser/GPU drivers, installer and rendering accuracy. | Published support matrix and acceptance evidence. |

### F5.5. Operational readiness and release validation
**Traceability:** TPS-FR-165-167,186-188.

| Task ID | Implementation task | Deliverable / implementation detail | Acceptance criteria |
|---|---|---|---|
| T5.5.1 | **Conduct load/performance qualification** | Test multi-user import, MPR, contour edits, dose jobs, storage and GPU contention. | Targets baselined and verified. |
| T5.5.2 | **Conduct disaster recovery exercise** | Restore database/object store/configuration with integrity and RPO/RTO checks. | Recovery proven before clinical activation. |
| T5.5.3 | **Validate installation and upgrade at site** | Run one-click install, version compatibility, rollback and site acceptance checks. | No manual SDK or unreviewed model copying. |
| T5.5.4 | **Create support and incident playbooks** | Define diagnostic bundle, audit export, escalation and PHI-safe support. | Incident reproduction and evidence export demonstrated. |
| T5.5.5 | **Assemble controlled release package** | Collect SBOM, signatures, verification reports, IFU/version links and approval record. | Release approved through design controls. |

## Suggested increments and review gates

| Increment | End-to-end demonstrator | Exit gate |
|---|---|---|
| I0 Foundation | One-click desktop and browser connect to server, authenticated, logs visible | E1 baseline, signed package, CI and storage health |
| I1 View imported data | DICOM folder → patient graph → CT/RTSS/plan/dose → local MPR and navigation | E2/E3 core, cross-platform coordinate tests and zero network for cached pan/zoom |
| I2 Edit and recover | Contour/beam edits → immutable revision → invalidation → crash recovery | Concurrency, audit, restart and stale-result tests |
| I3 Calculate and evaluate | Machine commissioning → optimization/dose → DVH/QA | Native engine and numerical reference validation |
| I4 Release and exchange | Physician/physics approvals → DICOM RT export → OIS reconciliation | Wrong-patient, missing QA and receiver mismatch gates |
| I5 Optional capabilities and qualification | Adaptive/particle/automation packages, site acceptance and operational drills | Separate validation and release authorization |

## Backlog governance and gaps to resolve

- Assign **owner/team, estimate, risk class, milestone and exact TPS-FR links** in Jira/Azure DevOps; these are intentionally not invented here.
- Define platform matrix, RPO/RTO, memory budgets, response-time targets and dose tolerances through approved NFRs and clinical verification plans.
- Decide standalone clinical mode versus connected desktop; choose desktop host after Windows/macOS rendering and packaging spikes.
- Formalize DICOM SOP/transfer syntax support, custom API schema and OIS source-of-truth matrix.
- Maintain a traceability matrix with columns: `TPS-FR`, `Epic`, `Feature`, `Task`, `Hazard/Risk control`, `Verification test`, `Release evidence`.
- Feature/task counts respect the requested caps. The backlog is implementation-oriented but must be refined into sprint-sized tickets based on team capacity and dependencies.
