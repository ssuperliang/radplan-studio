# Modern Treatment Planning System: Functional Requirements Baseline

**Status:** Proposed product requirements for clinical and engineering review, not an approved design input or declaration of regulatory compliance.  
**Baseline:** Monaco 6.3 / 6.3.1 Instructions for Use, draft E074418/03 (attached `1226-Monaco 631 IFU draft.pdf`, 586 pages).  
**Perspective:** Radiation oncologist, medical physicist, dosimetrist/planner and clinical administrator.  
**Intent:** Preserve clinically valuable Monaco capabilities, remove avoidable legacy interaction patterns and specify a safer, more usable, interoperable TPS.

## 1. Scope and design decisions

The system is an **external-beam radiotherapy TPS**, not a treatment delivery controller or oncology information system. It supports clinical preparation, image interpretation, structure definition, prescription, beam setup, optimization, dose calculation, plan review, QA preparation, approval and verified handoff. Photon and electron planning are core; MR/CBCT adaptive, proton and carbon capabilities are optional modules, subject to commissioning, licensing and regional authorization. Clinical workflow integration with an OIS is required, but OIS ownership of the treatment record remains explicit.

### Requirements conventions

- Every `TPS-FR-###` statement uses **shall** and describes expected system behavior. The second sentence is an indicative verification/acceptance check, not a complete test procedure.
- **P0** = essential for safe clinical use in the applicable core scope; **P1** = expected for a competitive modern TPS; **P2** = advanced or conditional module. Priorities are proposed, not approved.
- **B** = capability grounded in the Monaco 6.3 IFU; **M** = modernized workflow or strengthened safety behavior; **N** = new proposed capability. These are design judgments, not verified feature-by-feature gap claims.
- Module labels are **Core**, **Adaptive**, **Particle**, **Automation**, **Platform**. A requirement is only applicable when its modality and licensed/commissioned capability are in scope.
- Clinical numerical tolerances, performance targets and acceptance thresholds must be derived from clinical protocols, machine commissioning, risk analysis and verification planning; none are invented here.

### Clinical workflow

1. Receive and validate patient/order and images.
2. Review image suitability and registration; create and approve structures.
3. Define prescription, clinical goals and delivery technique.
4. Optimize, calculate and compare candidate plans.
5. Perform physics QA, physician review and independent checks.
6. Approve immutable plan revision; verify export and receiver interpretation.
7. For adaptive treatment, repeat controlled image/anatomy/dose/review steps per fraction and retain course history.

### Major modernization decisions

| Legacy pattern or limitation | Proposed treatment | Rationale |
|---|---|---|
| Separate planning, simulation and review application experiences | **Replace** with role- and task-oriented patient workspace | Reduce navigation and context-switching errors. |
| PC-to-PC patient transfers and workstation-scoped archive control | **Retire** as primary workflow; use managed repository and identity-based jobs | Better provenance, permissions and recovery. |
| Manual file copying of beam model folders | **Replace** with controlled, versioned model deployment | Prevent unreviewed configuration changes. |
| Restrictive names inherited from storage formats | **Decouple** human-readable names from DICOM/legacy identifiers | Preserve interoperability without penalizing users. |
| Manual mapping can omit template objectives | **Replace** with explicit structure reconciliation and missing-objective preflight | Prevent silent loss of clinical intent. |
| Multiple optimization instances impair graphics responsiveness | **Replace** with queued isolated compute and responsive review | Protect clinical workflow from resource contention. |
| Static ribbons and opaque optimizer controls | **Redesign** with clinical goals, explainable tradeoffs and progressive disclosure | Improve decision-making by physicists and physicians. |
| Point-based Monte Carlo normalization and coarse/noisy dose risks | **Constrain** with context-sensitive validation | Reduce known interpretation hazards. |
| Printed/BMP-based review dependency | **De-emphasize** in favor of versioned digital clinical reports | Improve reproducibility and auditability. |
| Manual export interpreted as successful handoff | **Strengthen** with receiver reconciliation | Reduce wrong-patient/plan/beam transfer risk. |
| AI segmentation/auto-planning as isolated features | **Integrate** with explicit model provenance and mandatory human review | Preserve accountability. |

## 2. Functional requirements catalogue

The following requirements are intentionally technology-neutral. UI framework, database, service decomposition and deployment architecture are implementation decisions, not clinical functional requirements.

### Clinical workflow, patient and course management

**TPS-FR-001 | Verify patient identity**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall require positive matching of patient ID, issuer and demographics before importing, merging, opening for planning, or exporting clinical data.  
*Acceptance focus:* Block ambiguous merges and show source identifiers.

**TPS-FR-002 | Manage longitudinal course**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall represent patient, course, prescription, image study, structure set, plan, fraction and delivered treatment as distinct linked records.  
*Acceptance focus:* Display provenance and active course in one workspace.

**TPS-FR-003 | Create planning task**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall create a task from a clinical order or authorized manual entry with modality, site, intent, target date and responsible role.  
*Acceptance focus:* Incomplete orders remain draft.

**TPS-FR-004 | Manage task state**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall track imaging, contouring, prescription, planning, physics QA, physician approval and export with accountable ownership.  
*Acceptance focus:* State changes are timestamped and attributable.

**TPS-FR-005 | Protect clinical baseline**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall preserve immutable approved plan revisions and allow new draft revisions or branches.  
*Acceptance focus:* Edits never silently overwrite approved content.

**TPS-FR-006 | Handle concurrency**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall allow concurrent review while preventing conflicting edits to the same clinical object.  
*Acceptance focus:* Show lock owner, conflict and recovery options.

**TPS-FR-007 | Search patient work**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall filter by patient ID, course, status, urgency, modality, assigned clinician and date.  
*Acceptance focus:* Search results distinguish similarly named patients.

**TPS-FR-008 | Record provenance**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall associate every imported, generated, copied or transformed object with source, time, version and responsible actor.  
*Acceptance focus:* Lineage is visible in review.

**TPS-FR-009 | Archive and restore**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall archive completed courses with verified integrity and restore them without changing clinical meaning.  
*Acceptance focus:* Restore includes consistency and completeness check.

**TPS-FR-010 | Recover interrupted work**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall autosave drafts and recover after crashes without promoting incomplete results to clinical status.  
*Acceptance focus:* Recovered objects are explicitly marked draft.

**TPS-FR-011 | Handle historical plans**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall open legacy Monaco plans in read-only or migrated form with compatibility and calculation differences clearly reported.  
*Acceptance focus:* Unsupported features are not silently discarded.


### Imaging, geometry and image quality

**TPS-FR-012 | Import medical images**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall import supported CT, MR, PET and CBCT DICOM series with metadata, frame of reference and acquisition geometry preserved.  
*Acceptance focus:* Reject inconsistent orientation or spacing with diagnostics.

**TPS-FR-013 | Inspect image suitability**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall check image extent, missing slices, spacing, orientation, artifacts and anatomy coverage relevant to planned beams.  
*Acceptance focus:* Flag insufficient field of view before final calculation.

**TPS-FR-014 | View synchronized images**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall provide linked axial, sagittal, coronal, oblique and 3D views with crosshair, pan, zoom, window/level and measurement.  
*Acceptance focus:* All views report patient coordinates and units.

**TPS-FR-015 | Display multimodality overlays**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall blend image volumes with adjustable opacity, color maps and side-by-side comparison.  
*Acceptance focus:* Show which image is primary and which is secondary.

**TPS-FR-016 | Manage CT calibration**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall select commissioned CT-to-density or stopping-power calibration by scanner/protocol and record its version.  
*Acceptance focus:* Warn when image acquisition metadata is incompatible.

**TPS-FR-017 | Manage MR dose inputs**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall support MR-based workflows only with validated synthetic CT, bulk density or other commissioned electron-density method.  
*Acceptance focus:* Identify uncertainty and prohibit unvalidated calculation paths.

**TPS-FR-018 | Review 4D imaging**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall group respiratory phases, visualize motion and support phase-specific or average/intensity projection datasets.  
*Acceptance focus:* Record phase mapping and derived image provenance.

**TPS-FR-019 | Generate DRR**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall generate digitally reconstructed radiographs for supported beam geometries and export with correct geometry metadata.  
*Acceptance focus:* Compare setup reference against intended machine coordinates.

**TPS-FR-020 | Correct image orientation**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall allow authorized correction of incorrect metadata with explicit justification and traceability.  
*Acceptance focus:* Preserve original images unchanged.

**TPS-FR-021 | Inspect artifacts**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall provide tools for metal artifacts, truncation and distortions with explicit overrides or alternative dataset selection.  
*Acceptance focus:* Overrides are visible in dose review.

**TPS-FR-022 | Manage reference frame**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall display patient orientation, coordinate system, image origin and transforms consistently across all views.  
*Acceptance focus:* Never infer registration from similar appearance alone.


### Registration and fusion

**TPS-FR-023 | Rigid registration**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall provide manual, landmark and automatic rigid registration with selectable region of interest and similarity metric.  
*Acceptance focus:* Display translation/rotation and algorithm settings.

**TPS-FR-024 | Review registration**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall present fused views, checkerboard, landmarks and local alignment assessments.  
*Acceptance focus:* Require user acceptance before clinical use.

**TPS-FR-025 | Persist transform**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall store registration transform, image references, method, options, version, author and approval.  
*Acceptance focus:* Reopening reproduces same spatial mapping.

**TPS-FR-026 | Deformable registration**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall offer validated deformable registration for selected workflows with deformation field inspection and quality indicators.  
*Acceptance focus:* Unsupported anatomy or algorithm use is blocked or warned.

**TPS-FR-027 | Propagate structures**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall copy or deform structures across registered image sets while retaining source and transform provenance.  
*Acceptance focus:* Mark propagated structures unreviewed.

**TPS-FR-028 | Evaluate deformation**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall visualize vector field, Jacobian/folding and anatomical plausibility where applicable.  
*Acceptance focus:* Flag non-invertible or implausible regions.

**TPS-FR-029 | Lock clinical registration**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall prevent silent change of a registration used by approved contours or dose.  
*Acceptance focus:* Changing it invalidates dependent draft results.

**TPS-FR-030 | Manage multiple registrations**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall support alternative transforms for different anatomical regions and explicitly identify active transform.  
*Acceptance focus:* Do not combine transforms implicitly.

**TPS-FR-031 | Registration uncertainty**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall allow recording uncertainty and clinical limitations for registration-dependent contours or dose accumulation.  
*Acceptance focus:* Display uncertainty at decision points.


### Structures, contouring and anatomy

**TPS-FR-032 | Create and edit contours**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall support drawing, brush, polygon, interpolation, smoothing, erase and 3D editing with undo/redo.  
*Acceptance focus:* Changes appear consistently in all orthogonal views.

**TPS-FR-033 | Organize structures**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall maintain ROI names, type, color, code, laterality, description, approval and source.  
*Acceptance focus:* Warn about duplicates and ambiguous mappings.

**TPS-FR-034 | Use naming standards**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall map local structure names to configurable clinical nomenclature and DICOM coded concepts.  
*Acceptance focus:* Preserve original names and aliases.

**TPS-FR-035 | Generate derived structures**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall create margins, rings, unions, intersections, subtractions and cropped structures with parameterized operations.  
*Acceptance focus:* Retain derivation recipe and source IDs.

**TPS-FR-036 | Manage target volumes**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall support GTV, CTV, ITV, PTV and evaluation volumes without assuming a universal margin policy.  
*Acceptance focus:* Margins and clinical rationale are editable and auditable.

**TPS-FR-037 | Support automatic segmentation**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall invoke validated AI/atlas segmentation for licensed anatomy and image modalities.  
*Acceptance focus:* Show model version, intended population and out-of-domain warning.

**TPS-FR-038 | Review AI contours**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall require qualified review and approval of auto-generated contours before clinical use.  
*Acceptance focus:* No automatic contour is silently treated as approved.

**TPS-FR-039 | Import external RTSS**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall import and reconcile third-party RT Structure Sets using frame-of-reference and structure mapping checks.  
*Acceptance focus:* Detect mismatched image reference or geometry.

**TPS-FR-040 | Synchronize structures**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall exchange contours with external systems using explicit version and conflict resolution.  
*Acceptance focus:* Never overwrite newer reviewed structures silently.

**TPS-FR-041 | Assign materials and densities**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall define physical overrides for couch, implants, contrast, bolus and special materials with bounded values.  
*Acceptance focus:* Display overrides in planning and dose review.

**TPS-FR-042 | Manage bolus and support devices**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall model bolus, couch, immobilization and accessories with physical properties and placement.  
*Acceptance focus:* Dose calculation includes only verified objects.

**TPS-FR-043 | Validate contour geometry**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall detect open contours, self-intersections, out-of-volume regions and inconsistent slice topology.  
*Acceptance focus:* Report affected ROIs and slices.

**TPS-FR-044 | Lock approved structures**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall allow authorized approval and revision of clinically accepted target and OAR structures.  
*Acceptance focus:* Downstream plan dependencies show invalidation after edits.

**TPS-FR-045 | Compare contour revisions**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall overlay, measure and report geometric changes between contour versions.  
*Acceptance focus:* Provide volumes and spatial difference views.


### Prescription and clinical objectives

**TPS-FR-046 | Create prescription**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall capture site, intent, target, total dose, fraction count, dose per fraction, technique and prescriber.  
*Acceptance focus:* Require explicit units and target association.

**TPS-FR-047 | Support multiple dose levels**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall represent simultaneous integrated boost and multiple prescriptions in a single course.  
*Acceptance focus:* Check dose-level consistency and plan normalization.

**TPS-FR-048 | Manage sequential courses**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall represent sequential phases and prior irradiation with cumulative clinical context.  
*Acceptance focus:* Do not assume summation is valid without registration.

**TPS-FR-049 | Define clinical goals**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall express target coverage, hot spots, OAR limits and priorities in clinical DVH or dose metrics.  
*Acceptance focus:* Separate clinical goals from optimizer cost functions.

**TPS-FR-050 | Use protocol templates**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall apply site-specific, version-controlled protocols for prescription, ROI mapping and clinical goals.  
*Acceptance focus:* Show deviations and missing structures before applying.

**TPS-FR-051 | Review prescription changes**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall compare prescription revisions and identify dependent plans requiring recalculation or reapproval.  
*Acceptance focus:* Changes cannot silently alter approved plans.

**TPS-FR-052 | Represent biological metrics**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall where validated, present BED/EQD2 or modality-specific biological dose with explicit model and parameters.  
*Acceptance focus:* Never mix physical and biological units without labels.

**TPS-FR-053 | Capture physician approval**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall record physician sign-off of prescription and clinical goals independently of physics QA.  
*Acceptance focus:* Sign-off identifies version and signer.


### Beam geometry and treatment technique

**TPS-FR-054 | Create treatment fields**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall support commissioned photon 3DCRT, static IMRT, dynamic MLC, VMAT and electron techniques as configured.  
*Acceptance focus:* Unavailable techniques cannot be selected.

**TPS-FR-055 | Configure beam geometry**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall edit gantry, collimator, couch, isocenter, energy, field size, SSD/SAD and direction within machine limits.  
*Acceptance focus:* Out-of-range values are rejected.

**TPS-FR-056 | Visualize beams**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall display beam's-eye view, divergence, MLC, jaws, apertures and patient intersection in 2D/3D.  
*Acceptance focus:* Geometry stays synchronized with numeric parameters.

**TPS-FR-057 | Manage isocenters**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall support single or multiple isocenters with explicit coordinate reference and shifts.  
*Acceptance focus:* Warn about unintended isocenter mismatch.

**TPS-FR-058 | Control MLC and jaws**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall edit leaf positions, jaw tracking and aperture shapes within commissioned machine constraints.  
*Acceptance focus:* Show leaf collision and minimum-gap violations.

**TPS-FR-059 | Design arcs**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall set arc start/stop, rotation, control-point sampling, dose rate and machine constraints.  
*Acceptance focus:* Preview control-point trajectory and deliverability.

**TPS-FR-060 | Model treatment accessories**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall associate wedges, blocks, compensators, electron applicators, bolus and couch as supported.  
*Acceptance focus:* Require commissioned accessory models.

**TPS-FR-061 | Create setup fields**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall define non-treatment setup beams and DRRs without mixing them with therapeutic dose.  
*Acceptance focus:* Export correct setup classification.

**TPS-FR-062 | Use beam templates**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall reuse reviewed beam arrangements and technique presets with mapping to the active machine.  
*Acceptance focus:* Prompt for mismatched geometry or energy.

**TPS-FR-063 | Check clearance**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall evaluate machine, couch and patient collision risk using validated geometry where available.  
*Acceptance focus:* Flag unassessed regions; do not claim guaranteed clearance.

**TPS-FR-064 | Support special techniques**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall permit TBI, noncoplanar, stereotactic or extended SSD workflows only where commissioned and validated.  
*Acceptance focus:* Display technique-specific restrictions.


### Dose calculation and physical modeling

**TPS-FR-065 | Select commissioned engine**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall select dose engine appropriate to modality and machine model; prohibit optimization-only algorithms for final clinical dose.  
*Acceptance focus:* Final-dose eligibility is machine-specific.

**TPS-FR-066 | Calculate photon dose**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall provide clinically validated heterogeneity-aware photon dose such as Monte Carlo or collapsed cone.  
*Acceptance focus:* Record engine, version and settings.

**TPS-FR-067 | Calculate electron dose**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall support commissioned electron calculation including applicator, cutout and heterogeneity effects.  
*Acceptance focus:* Verify supported field and geometry limits.

**TPS-FR-068 | Manage calculation grid**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall configure dose grid origin, extent and resolution with patient anatomy and field coverage preview.  
*Acceptance focus:* Warn on coarse resolution and clipped dose extent.

**TPS-FR-069 | Configure Monte Carlo precision**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall set statistical uncertainty or histories with clinical presets and display achieved uncertainty.  
*Acceptance focus:* Flag noisy or incomplete dose.

**TPS-FR-070 | Map image to materials**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall use commissioned HU-density/material curves and overrides consistently during calculation.  
*Acceptance focus:* Store mapping and override versions.

**TPS-FR-071 | Support dose reporting mode**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall where supported, distinguish dose-to-water and dose-to-medium explicitly.  
*Acceptance focus:* Comparison and export retain dose definition.

**TPS-FR-072 | Calculate beam and composite dose**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall produce per-beam and composite 3D dose with units, reference frame and normalization recorded.  
*Acceptance focus:* Composite reflects selected active beams only.

**TPS-FR-073 | Validate dose input**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall check beam model approval, geometry, CT calibration, missing anatomy and accessory consistency before final calculation.  
*Acceptance focus:* Critical invalid inputs block finalization.

**TPS-FR-074 | Report calculation status**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall show queued, running, completed, failed and cancelled jobs with actionable error details.  
*Acceptance focus:* Partial results cannot be approved.

**TPS-FR-075 | Recalculate deterministically**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall preserve calculation inputs, software and model versions for reproducibility within defined numerical tolerances.  
*Acceptance focus:* Changes trigger dependency invalidation.

**TPS-FR-076 | Manage dose normalization**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall normalize to volume/structure or other validated reference and disclose normalization method.  
*Acceptance focus:* Warn on noisy point normalization with Monte Carlo.

**TPS-FR-077 | Verify dose coverage**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall detect when primary beam paths or relevant scatter region extend beyond imaging volume.  
*Acceptance focus:* Prevent unnoticed out-of-field dose omission.

**TPS-FR-078 | Review algorithm limitations**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall surface modality-specific limitations including small segments, high-Z material and motion effects.  
*Acceptance focus:* Warnings are contextual rather than generic.


### Inverse planning and optimization

**TPS-FR-079 | Define optimization objectives**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall create target and OAR objectives with dose-volume, serial/parallel, biological or physical functions as supported.  
*Acceptance focus:* Show exact units, structure and priority.

**TPS-FR-080 | Separate goals from cost functions**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall translate clinical goals into optimizer parameters without hiding approximations or tradeoffs.  
*Acceptance focus:* Users can inspect generated constraints.

**TPS-FR-081 | Optimize IMRT and VMAT**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall optimize fluence and deliverable apertures/control points for commissioned techniques.  
*Acceptance focus:* Result satisfies machine limits or reports infeasibility.

**TPS-FR-082 | Support constrained optimization**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall enforce hard constraints and optimize tradeoffs using clear feasibility reporting.  
*Acceptance focus:* Distinguish hard violations from soft-goal misses.

**TPS-FR-083 | Explore Pareto alternatives**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall offer navigable clinically meaningful tradeoff plans without requiring users to manipulate opaque coefficients.  
*Acceptance focus:* Each alternative is reproducible.

**TPS-FR-084 | Explain sensitivities**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall show which constraints limit target coverage and predicted effect of relaxation.  
*Acceptance focus:* Label estimates as optimization guidance, not clinical outcome.

**TPS-FR-085 | Use staged calculation**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall permit fast exploratory optimization followed by validated final dose calculation.  
*Acceptance focus:* Never approve exploratory dose as final.

**TPS-FR-086 | Manage optimization jobs**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall queue, prioritize, cancel, resume where supported and compare runs with full parameter history.  
*Acceptance focus:* Cancellation leaves prior approved plan unchanged.

**TPS-FR-087 | Generate deliverable segments**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall convert optimized intensity to MLC/jaw/control-point trajectories compatible with commissioned machine.  
*Acceptance focus:* Report delivery complexity and limit violations.

**TPS-FR-088 | Compare candidate plans**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall display target/OAR metrics, dose difference, robustness and delivery complexity side-by-side.  
*Acceptance focus:* Comparison uses consistent dose definitions.

**TPS-FR-089 | Support automated planning**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall launch protocol-driven auto-planning with validated service/model version and visible job status.  
*Acceptance focus:* Return plans as drafts for independent review.

**TPS-FR-090 | Record optimization provenance**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall store objective versions, optimizer settings, random seed where applicable and machine model.  
*Acceptance focus:* Reviewers can reproduce or explain a result.

**TPS-FR-091 | Handle failure safely**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall provide feasible fallback and diagnostic information when optimization fails or is interrupted.  
*Acceptance focus:* Never substitute an unverified plan silently.


### Plan evaluation and clinical review

**TPS-FR-092 | Display 3D dose**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall render isodose lines, color wash, dose probes and 3D surfaces over anatomical images.  
*Acceptance focus:* Show absolute/relative dose and current normalization.

**TPS-FR-093 | Calculate DVH**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall generate cumulative/differential DVHs with configurable binning and dose/volume units.  
*Acceptance focus:* Identify dose grid and contour versions.

**TPS-FR-094 | Evaluate clinical criteria**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall compute Dxx, Vxx, mean, min, max, near-max and conformity/gradient metrics as configured.  
*Acceptance focus:* Present pass/fail and tolerance with metric definition.

**TPS-FR-095 | Compare plans**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall compare candidate or historical plans using synchronized images, DVHs, metrics and beam properties.  
*Acceptance focus:* Avoid mixing incompatible coordinate frames.

**TPS-FR-096 | Calculate dose differences**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall generate voxel-wise dose difference for compatible grids or validated resampling.  
*Acceptance focus:* Document interpolation and registration.

**TPS-FR-097 | Sum doses**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall support physically meaningful dose summation with frame mapping and user review.  
*Acceptance focus:* Flag uncertainty and prohibit unsupported biological summation.

**TPS-FR-098 | Inspect hotspots**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall locate dose extrema and display surrounding anatomy and contributing beams.  
*Acceptance focus:* Probe values correspond to computed voxels.

**TPS-FR-099 | Review deliverability**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall present MU, beam-on parameters, MLC complexity and machine limit checks.  
*Acceptance focus:* Show unresolved issues before approval.

**TPS-FR-100 | Generate clinical report**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall produce reproducible report with prescription, plan, DVH, beam, model, algorithm, approvals and warnings.  
*Acceptance focus:* Report identifies plan revision and timestamp.

**TPS-FR-101 | Record review decisions**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall allow reviewer comments, requested changes and explicit acceptance/rejection.  
*Acceptance focus:* Reviewer action does not modify calculated dose.

**TPS-FR-102 | Prevent stale review**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall invalidate previous clinical evaluation when dose, structures, prescription or model changes materially.  
*Acceptance focus:* Show what changed and which reviews must repeat.


### QA, approval and treatment handoff

**TPS-FR-103 | Create patient-specific QA plan**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall generate measurement-geometry QA plan for supported modalities with preserved beam parameters.  
*Acceptance focus:* Document phantom and calculation model.

**TPS-FR-104 | Support independent MU check**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall record independent monitor-unit or secondary dose verification outcome and reviewer.  
*Acceptance focus:* Required check gates clinical release.

**TPS-FR-105 | Import QA results**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall associate measurement or external QA result with exact plan revision and criteria.  
*Acceptance focus:* Do not attach results to mismatched revisions.

**TPS-FR-106 | Evaluate QA tolerance**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall apply site-configured QA acceptance criteria and show failures and justifications.  
*Acceptance focus:* Clinical overrides require authorization.

**TPS-FR-107 | Separate approvals**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall require role-specific physician and medical physicist approvals where configured.  
*Acceptance focus:* Approvals are bound to immutable revision.

**TPS-FR-108 | Preflight export**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall check identifiers, prescription, beam model, dose, approvals, QA and receiver capability before release.  
*Acceptance focus:* Critical mismatch blocks export.

**TPS-FR-109 | Export DICOM RT**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall export appropriate RT Plan/RT Ion Plan, RT Dose, RT Structure Set and referenced images with valid linkage.  
*Acceptance focus:* Validate required DICOM attributes and references.

**TPS-FR-110 | Confirm receiver interpretation**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall support post-transfer reconciliation of patient, plan, beam, MU and dose identifiers with OIS/record-and-verify system.  
*Acceptance focus:* Report mismatches and prevent silent success.

**TPS-FR-111 | Track release state**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall record export destination, time, checksum/receipt, acknowledgment and supersession status.  
*Acceptance focus:* A failed transfer is not marked delivered.

**TPS-FR-112 | Handle amendments**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall create revised plans with explicit supersession and reapproval when a released plan changes.  
*Acceptance focus:* Previous approved plan remains retrievable.

**TPS-FR-113 | Preserve audit trail**  
*Priority:* P0 · *Module:* Core · *Origin:* B/M  
The system shall audit creation, edits, calculations, approvals, exports and exceptional overrides.  
*Acceptance focus:* Logs are tamper-evident and access-controlled.


### Adaptive radiotherapy

**TPS-FR-114 | Create adaptive session**  
*Priority:* P0 · *Module:* Adaptive · *Origin:* M/N  
The system shall link each adaptive session to patient, course, reference plan, fraction and session image.  
*Acceptance focus:* Prevent cross-patient or cross-fraction mixing.

**TPS-FR-115 | Support MR and CBCT adaptation**  
*Priority:* P0 · *Module:* Adaptive · *Origin:* M/N  
The system shall provide modality-specific adaptation paths using validated imaging and density handling.  
*Acceptance focus:* Unsupported combinations are blocked.

**TPS-FR-116 | Adapt to position**  
*Priority:* P0 · *Module:* Adaptive · *Origin:* M/N  
The system shall recalculate or adjust plan for positional change with recorded rigid registration and setup correction.  
*Acceptance focus:* Verify reference frame and isocenter.

**TPS-FR-117 | Adapt to shape**  
*Priority:* P0 · *Module:* Adaptive · *Origin:* M/N  
The system shall update anatomy and reoptimize for changed structures with physician/physicist review gates.  
*Acceptance focus:* Propagated contours remain unapproved until reviewed.

**TPS-FR-118 | Compare reference and adapted plans**  
*Priority:* P0 · *Module:* Adaptive · *Origin:* M/N  
The system shall display anatomy, target/OAR metrics, dose and deliverability side-by-side.  
*Acceptance focus:* Make adaptation benefit and tradeoffs explicit.

**TPS-FR-119 | Manage online time budget**  
*Priority:* P0 · *Module:* Adaptive · *Origin:* M/N  
The system shall show stage timing and job progress for image, contour, optimize, calculate, QA and approval.  
*Acceptance focus:* Allow safe fallback to approved reference plan.

**TPS-FR-120 | Validate daily anatomy**  
*Priority:* P0 · *Module:* Adaptive · *Origin:* M/N  
The system shall check FOV, image quality, segmentation, density mapping and beam path before adapting.  
*Acceptance focus:* Stop on clinically significant inconsistencies.

**TPS-FR-121 | Review session QA**  
*Priority:* P0 · *Module:* Adaptive · *Origin:* M/N  
The system shall perform modality-specific independent checks and record clinical authorization before delivery.  
*Acceptance focus:* No unapproved adaptation is exported.

**TPS-FR-122 | Record delivered fractions**  
*Priority:* P0 · *Module:* Adaptive · *Origin:* M/N  
The system shall associate delivered plan and fraction metadata from OIS with adaptive history.  
*Acceptance focus:* Distinguish planned from delivered dose.

**TPS-FR-123 | Estimate accumulated dose**  
*Priority:* P0 · *Module:* Adaptive · *Origin:* M/N  
The system shall accumulate dose only with validated registration, fraction mapping and uncertainty reporting.  
*Acceptance focus:* Mark accumulation exploratory when validation is insufficient.

**TPS-FR-124 | Support offline replanning**  
*Priority:* P0 · *Module:* Adaptive · *Origin:* M/N  
The system shall create revised course plans using new images, accumulated dose context and explicit transition date.  
*Acceptance focus:* Maintain original and replacement plan histories.

**TPS-FR-125 | Handle baseline shift**  
*Priority:* P0 · *Module:* Adaptive · *Origin:* M/N  
The system shall represent approved reference baseline change without losing earlier fractions and their plan association.  
*Acceptance focus:* Course timeline remains coherent.


### Proton and carbon ion planning (optional modules)

**TPS-FR-126 | Gate particle capability**  
*Priority:* P2 · *Module:* Particle · *Origin:* M/N  
The system shall enable proton or carbon workflows only for commissioned equipment, license and regulatory region.  
*Acceptance focus:* Show unavailable features without implying clinical authorization.

**TPS-FR-127 | Configure PBS geometry**  
*Priority:* P2 · *Module:* Particle · *Origin:* M/N  
The system shall support spot scanning beams, energy layers, range shifters, snouts and patient-specific accessories as commissioned.  
*Acceptance focus:* Validate beamline limits.

**TPS-FR-128 | Calculate proton dose**  
*Priority:* P2 · *Module:* Particle · *Origin:* M/N  
The system shall support validated proton pencil beam or Monte Carlo calculation with material and stopping-power mapping.  
*Acceptance focus:* Report dose convention and engine version.

**TPS-FR-129 | Optimize IMPT and SFUD**  
*Priority:* P2 · *Module:* Particle · *Origin:* M/N  
The system shall provide multi-field intensity modulation and single-field uniform dose objectives as supported.  
*Acceptance focus:* Display per-field and composite dose.

**TPS-FR-130 | Robustly optimize protons**  
*Priority:* P2 · *Module:* Particle · *Origin:* M/N  
The system shall include setup and range uncertainty scenarios with explicit parameters and scenario coverage.  
*Acceptance focus:* Show worst-case target and OAR metrics.

**TPS-FR-131 | Evaluate LET and RBE**  
*Priority:* P2 · *Module:* Particle · *Origin:* M/N  
The system shall display LET and biological/RBE-weighted quantities only with clearly identified validated models.  
*Acceptance focus:* Do not present a single biological model as universal.

**TPS-FR-132 | Support proton arcs**  
*Priority:* P2 · *Module:* Particle · *Origin:* M/N  
The system shall where commissioned, configure arc trajectories and spot/layer sequencing with delivery feasibility checks.  
*Acceptance focus:* Arc support is capability-gated.

**TPS-FR-133 | Calculate carbon dose**  
*Priority:* P2 · *Module:* Particle · *Origin:* M/N  
The system shall support commissioned carbon physical and biological dose calculations and model parameters.  
*Acceptance focus:* Distinguish physical Gy and biological Gy(RBE).

**TPS-FR-134 | Optimize carbon PBS**  
*Priority:* P2 · *Module:* Particle · *Origin:* M/N  
The system shall provide commissioned carbon scanning objectives and constraints with appropriate biological modeling.  
*Acceptance focus:* Model-specific limitations remain visible.

**TPS-FR-135 | Generate particle QA**  
*Priority:* P2 · *Module:* Particle · *Origin:* M/N  
The system shall create modality-appropriate physical-dose QA plans and export RT Ion objects as supported.  
*Acceptance focus:* QA model and plan linkage are recorded.

**TPS-FR-136 | Review robustness**  
*Priority:* P2 · *Module:* Particle · *Origin:* M/N  
The system shall display nominal, scenario and worst-case dose/DVH for particle plans.  
*Acceptance focus:* Do not equate nominal DVH with robust acceptability.

**TPS-FR-137 | Validate particle exports**  
*Priority:* P2 · *Module:* Particle · *Origin:* M/N  
The system shall check ion beam/control point, spot and energy-layer semantics against receiver conformance.  
*Acceptance focus:* Require receiving-system verification.


### Interoperability and clinical ecosystem

**TPS-FR-138 | Support DICOM networking**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall support configurable DICOM DIMSE services for images and RT objects according to declared conformance.  
*Acceptance focus:* Publish exact SOP class and transfer syntax support.

**TPS-FR-139 | Support DICOMweb**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall offer standards-based DICOMweb workflows where supported, with secure authentication and retrieval/export semantics.  
*Acceptance focus:* Handle partial transfer and retries safely.

**TPS-FR-140 | Integrate OIS**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall exchange prescription, plan status and treatment information with MOSAIQ or other OIS via validated interfaces.  
*Acceptance focus:* Resolve conflicting sources of truth explicitly.

**TPS-FR-141 | Integrate contouring tools**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall exchange image and RTSS with external contouring and AI systems without losing identifiers or geometry.  
*Acceptance focus:* Support reconciliation and version conflict.

**TPS-FR-142 | Integrate QA systems**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall export QA plans and receive QA status/results with stable plan-revision correlation.  
*Acceptance focus:* No inferred success from missing response.

**TPS-FR-143 | Support spatial registration**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall import/export DICOM Spatial Registration Objects when supported and validate frame-of-reference mapping.  
*Acceptance focus:* Transform lineage is visible.

**TPS-FR-144 | Manage conformance**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall maintain machine-readable interface capability profiles and published conformance documentation.  
*Acceptance focus:* Reject unsupported features before transfer.

**TPS-FR-145 | Secure data exchange**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall use authenticated, encrypted channels and certificate validation as applicable to interface.  
*Acceptance focus:* No silent insecure downgrade.

**TPS-FR-146 | Monitor transfers**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall provide queue, status, retry, reconciliation and actionable error logs for data exchange.  
*Acceptance focus:* Users can identify failed objects.

**TPS-FR-147 | Support extensibility**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall expose versioned APIs for clinical data, planning operations and results with permissions and validation.  
*Acceptance focus:* API writes obey same safety gates as UI.


### Automation, scripting and AI governance

**TPS-FR-148 | Run approved scripts**  
*Priority:* P2 · *Module:* Automation · *Origin:* M/N  
The system shall execute signed or approved scripts with bounded permissions and version tracking.  
*Acceptance focus:* Unapproved scripts cannot alter clinical plans by default.

**TPS-FR-149 | Expose planning API**  
*Priority:* P2 · *Module:* Automation · *Origin:* M/N  
The system shall provide APIs for import, contour, plan creation, objective editing, optimization, QA and reporting.  
*Acceptance focus:* Each operation validates inputs and permissions.

**TPS-FR-150 | Manage protocol versions**  
*Priority:* P2 · *Module:* Automation · *Origin:* M/N  
The system shall version templates, automation protocols, model dependencies and effective dates.  
*Acceptance focus:* A plan records the exact protocol version.

**TPS-FR-151 | Show automation provenance**  
*Priority:* P2 · *Module:* Automation · *Origin:* M/N  
The system shall identify automatic actions, input data, algorithm/model version and human changes.  
*Acceptance focus:* Clinical reviewers can distinguish AI from manual edits.

**TPS-FR-152 | Require human oversight**  
*Priority:* P2 · *Module:* Automation · *Origin:* M/N  
The system shall require qualified review for AI contours, auto-plans and adaptive decisions before clinical release.  
*Acceptance focus:* No autonomous clinical approval.

**TPS-FR-153 | Detect out-of-distribution**  
*Priority:* P2 · *Module:* Automation · *Origin:* M/N  
The system shall display limitations for model anatomy, modality, scanner and patient population when known.  
*Acceptance focus:* Unsupported population use is prevented or escalated.

**TPS-FR-154 | Test automation safely**  
*Priority:* P2 · *Module:* Automation · *Origin:* M/N  
The system shall provide nonclinical sandbox, test patients and dry-run mode for scripts and integrations.  
*Acceptance focus:* Test output cannot be released clinically.

**TPS-FR-155 | Audit batch jobs**  
*Priority:* P2 · *Module:* Automation · *Origin:* M/N  
The system shall track owner, scope, status, exceptions and outputs for batch planning and reporting.  
*Acceptance focus:* One failed patient does not contaminate another.

**TPS-FR-156 | Manage model retirement**  
*Priority:* P2 · *Module:* Automation · *Origin:* M/N  
The system shall prevent new clinical use of withdrawn models while retaining reproducibility for historical plans.  
*Acceptance focus:* Affected draft results are flagged.


### Administration, commissioning and configuration

**TPS-FR-157 | Commission treatment units**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall create, validate and approve machine and beam models with calibration, energy and accessory data.  
*Acceptance focus:* Clinical planning uses only approved versions.

**TPS-FR-158 | Version beam models**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall keep immutable model releases and separate testing from clinical configuration.  
*Acceptance focus:* Changing calibration creates new version.

**TPS-FR-159 | Validate absolute dose**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall provide guided calibration with measured and calculated reference conditions and independent review.  
*Acceptance focus:* Require consistent units and conditions.

**TPS-FR-160 | Manage CT calibration**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall version CT calibration curves by scanner, protocol and validity period.  
*Acceptance focus:* Warn when selecting expired or incompatible curve.

**TPS-FR-161 | Manage treatment unit mapping**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall map logical machine names and aliases to physical delivery units with controlled change.  
*Acceptance focus:* Export uses approved mapping.

**TPS-FR-162 | Configure clinical protocols**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall administer prescription, planning, QA and review templates with role-based approval.  
*Acceptance focus:* Version and change history are visible.

**TPS-FR-163 | Manage access**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall support enterprise identity, least privilege and role separation for planner, physicist, physician and admin.  
*Acceptance focus:* Unauthorized clinical actions are blocked.

**TPS-FR-164 | Manage feature availability**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall configure licensed and commissioned modality capabilities without exposing unsupported workflows as usable.  
*Acceptance focus:* UI and APIs enforce same constraints.

**TPS-FR-165 | Validate installation**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall run site acceptance and periodic checks of calculation engines, machine models and interfaces.  
*Acceptance focus:* Results are stored with software version.

**TPS-FR-166 | Monitor operational health**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall show service, storage, queue and computation health with actionable alarms.  
*Acceptance focus:* Clinical work is not silently lost.

**TPS-FR-167 | Backup and restore configuration**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall back up approved models, mappings, protocols and audit history with integrity verification.  
*Acceptance focus:* Restore is tested before clinical activation.


### Usability, accessibility and collaboration

**TPS-FR-168 | Provide task-oriented workspace**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall organize work around patient and clinical task rather than separate legacy applications.  
*Acceptance focus:* Users can move between contour, plan and review without reimporting data.

**TPS-FR-169 | Expose safety-critical context**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall keep patient, course, prescription, plan revision, approval state and machine visible during work.  
*Acceptance focus:* Context remains visible during modal operations.

**TPS-FR-170 | Support consistent interaction**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall provide consistent zoom, pan, selection, undo/redo, keyboard shortcuts and unit formatting.  
*Acceptance focus:* No ambiguous mode-dependent mouse action.

**TPS-FR-171 | Use progressive disclosure**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall show common clinical controls first and advanced parameters on demand.  
*Acceptance focus:* Advanced settings remain discoverable and auditable.

**TPS-FR-172 | Offer actionable warnings**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall explain consequence, affected object and corrective action for warnings and errors.  
*Acceptance focus:* Critical warnings cannot be dismissed without resolution or authorized override.

**TPS-FR-173 | Prevent accidental edits**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall separate view-only and edit states with clear visual distinction.  
*Acceptance focus:* Approved plans default to read-only.

**TPS-FR-174 | Support collaboration**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall allow asynchronous review, comments, task handoff and notifications tied to plan revision.  
*Acceptance focus:* Comments persist after revision.

**TPS-FR-175 | Support accessibility**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall provide keyboard navigation, readable contrast, scalable text and non-color-only status cues.  
*Acceptance focus:* Critical states are not conveyed by color alone.

**TPS-FR-176 | Provide contextual help**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall link controls and clinical warnings to current IFU, limitations and local protocol.  
*Acceptance focus:* Help matches installed software version.

**TPS-FR-177 | Provide responsive visualization**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall maintain interactive review while calculations run on managed compute resources.  
*Acceptance focus:* Slow jobs do not block unrelated patient review.

**TPS-FR-178 | Support localization**  
*Priority:* P1 · *Module:* Platform · *Origin:* M/N  
The system shall use localized UI and reports while preserving clinical units and DICOM semantics.  
*Acceptance focus:* No locale-dependent numerical interpretation.


### Clinical safety and lifecycle controls

**TPS-FR-179 | Enforce clinical release gates**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall block release if patient identity, image quality, structures, prescription, final dose, QA or approvals are incomplete.  
*Acceptance focus:* Show exact unmet criteria.

**TPS-FR-180 | Track dependencies**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall recompute or invalidate results when image, registration, contour, model, beam or prescription changes.  
*Acceptance focus:* No stale dose presented as current.

**TPS-FR-181 | Preserve numerical meaning**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall label dose units, grid, algorithm, RBE model and uncertainty in display, report and export.  
*Acceptance focus:* Incompatible quantities cannot be summed silently.

**TPS-FR-182 | Manage risk controls**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall link safety-critical functions to hazards, risk controls and verification evidence.  
*Acceptance focus:* Traceability is maintained under change control.

**TPS-FR-183 | Maintain cybersecurity audit**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall log privileged access, failed authentication, import/export, configuration and clinical data changes.  
*Acceptance focus:* Protect integrity and retention of logs.

**TPS-FR-184 | Protect patient information**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall apply access control, encryption, minimum necessary disclosure and retention policy.  
*Acceptance focus:* Exports are traceable and authorized.

**TPS-FR-185 | Verify data integrity**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall use integrity checks for persisted and transferred clinical objects.  
*Acceptance focus:* Corruption is detected before clinical use.

**TPS-FR-186 | Handle software upgrades**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall identify changed algorithms, models, data schema and workflow behavior and require regression validation.  
*Acceptance focus:* Historical plans retain their original context.

**TPS-FR-187 | Support incident investigation**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall export traceable clinical event history, calculation metadata and system diagnostics securely.  
*Acceptance focus:* No uncontrolled PHI disclosure.

**TPS-FR-188 | Provide clinical downtime mode**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall define safe read-only access and recovery/fallback when core services are unavailable.  
*Acceptance focus:* No unsafe plan creation or release in degraded mode.

**TPS-FR-189 | Control exceptional overrides**  
*Priority:* P0 · *Module:* Platform · *Origin:* M/N  
The system shall allow only justified, permissioned overrides for designated noncritical warnings.  
*Acceptance focus:* Never bypass fundamental patient or dose integrity checks.

## 3. Cross-cutting acceptance scenarios

These are end-to-end verification themes, in addition to unit and integration tests for each numbered requirement.

1. **Wrong-patient import:** two patients with similar names but different identifiers cannot be merged or exported incorrectly.
2. **Incomplete image FOV:** a field exiting the CT extent produces a conspicuous preflight failure before final clinical release.
3. **Changed registration:** changing a clinically used transform invalidates dependent structures, dose and approvals.
4. **AI segmentation:** an auto-generated contour remains unapproved until a qualified user inspects and accepts it; unsupported patient populations are controlled.
5. **Missing template ROI:** mapping failures identify all omitted goals and prevent a misleading 'complete' protocol application.
6. **Stale dose:** editing an MLC control point or density override invalidates final dose and associated QA approval.
7. **Monte Carlo settings:** clinically unsuitable uncertainty or dose grid settings are flagged before approval.
8. **Wrong machine mapping:** plan export is blocked when the logical beam model is not approved for the selected physical treatment unit.
9. **Independent verification:** an otherwise acceptable plan cannot be released without required secondary MU/dose verification.
10. **Export mismatch:** OIS receiver reports different MU or beam identity; handoff fails and preserves diagnostics.
11. **Adaptive fallback:** failed daily reoptimization does not corrupt the approved reference plan; fallback requires authorized clinical decision.
12. **Dose accumulation:** invalid deformation or missing fraction mapping is clearly flagged and prevents misleading cumulative dose.
13. **Particle robustness:** nominally acceptable proton plan with failing range/setup scenarios is presented as non-robust.
14. **Concurrent editing:** two planners cannot silently overwrite the same approved structure or plan revision.
15. **Upgrade reproducibility:** opening a legacy plan shows model and algorithm compatibility and does not silently recalculate with changed semantics.

## 4. Out of scope or intentionally not preserved

- Reproducing Monaco's exact menu/ribbon layout, Windows file paths, local database schema or PC-to-PC transfer mechanism.
- Treating historic numeric software limits (such as maximum 99 beams or 99 segments per beam) as new clinical requirements without a documented clinical or machine constraint.
- Requiring every old algorithm for clinical final dose. Optimization-only algorithms may remain internal but must not masquerade as validated final-dose engines.
- Automatic clinical approval by AI or scripts, unvalidated deformable dose accumulation, and universal biological dose equivalence.
- Forcing all modalities into the first delivery milestone. Proton/carbon and online adaptive workflows remain separately validated capability packages.
- Building treatment delivery, machine interlock control, patient scheduling or full OIS charting inside the TPS.

## 5. Requirements to resolve before design baseline approval

1. **Clinical scope:** target markets, intended use/indications, patient populations, techniques and regional regulatory authorization for each module.
2. **Commissioning matrix:** supported machine families, energies, accessories, dose algorithms, image modalities and DICOM transfer profiles.
3. **Clinical acceptance:** dose accuracy and reproducibility tolerances, small-field limits, heterogeneity cases, MC uncertainty and plan QA criteria.
4. **Adaptive validation:** permitted MR/CBCT density workflows, deformation accuracy, accumulation uncertainty, online time budgets and fallback policy.
5. **Data model:** ownership of patient, course, prescription, structures, approvals, fraction and delivery records across TPS/OIS.
6. **UX evidence:** formative studies with physicists, physicians and dosimetrists; use-error analysis for safety-critical actions.
7. **Nonfunctional requirements:** responsiveness, uptime, compute concurrency, cybersecurity, audit retention, recovery point/time objectives and accessibility metrics.
8. **Regulatory traceability:** map each applicable requirement to hazards, risk controls, IEC 62083:2025 obligations, verification evidence and product design inputs. This document alone does not establish compliance.

## 6. Source baseline and traceability guidance

**Primary reference:** user-provided *1226-Monaco 631 IFU draft.pdf*, Monaco 6.3.1 draft, Document ID E074418/03. Main chapters: 1 Introduction and limitations; 2 Patient Information; 3 Image Fusion; 4 Planning; 5 Adaptive planning; 6 Proton Planning; 7 Carbon Pencil Beam Scanning; 8 Plan Review; 9 Scripting; Appendices A-F (Auto Planning, settings, controls, treatment units and Distributed Planning).

**Supplementary context:** Monaco 6.3 DICOM Conformance Statement (E074447); internal IEC 62083:2025 TPS requirement mapping and Monaco customer requirement materials. These inform design considerations but are not substitutes for approved design inputs.

**Important source distinction:** the IFU describes **existing documented behavior**, while this catalogue specifies a **proposed target product**. The `B/M` and `M/N` markers are high-level origin classifications, not evidence that a particular enhancement is absent from current Monaco. A formal gap matrix should map each `TPS-FR` to exact IFU sections, approved product requirements, current implementation evidence and verification tests.

**Safety note:** This is a product-definition draft. Clinical use requires design controls, risk management, commissioned models, independent verification, usability validation and regulatory clearance as applicable. No treatment parameters in this document are patient-specific clinical instructions.
