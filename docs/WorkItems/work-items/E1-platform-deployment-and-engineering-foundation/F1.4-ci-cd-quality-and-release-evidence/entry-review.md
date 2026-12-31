# Feature Entry Review: F1.4 CI/CD, Quality and Release Evidence

**Date:** 2026-12-31  
**Reviewer:** @ssuperliang (decisions confirmed 2026-12-31)  
**Baseline reviewed:** commit `009ea0d`; architecture v0.3 (proposed); OpenAPI v1 snapshot; F1.1–F1.3 task evidence, test suites and CI workflow

## Inputs reviewed

- Design docs / ADRs: [architecture v0.3](../../../../Software%20Architecture%20Design%20v0.3.md) §11 (security), §12 (monorepo and CI/CD), §18–19; [ADR-010 proposed row](../../../../Software%20Architecture%20Design%20v0.3.md) and new [ADR-010](../../../../adr/ADR-010-validated-release-pipeline.md); [ADR-023](../../../../adr/ADR-023-desktop-host-prototype.md); [versioning and upgrades](../../../../architecture/versioning-and-upgrades.md); [artifacts](../../../../architecture/artifacts.md); [security](../../../../architecture/security.md); [secrets and encryption](../../../../architecture/secrets-and-encryption.md); [threat model](../../../../security/threat-model.md); [design change tolerance](../../../../engineering/design-change-tolerance.md); [feature entry review](../../../../engineering/feature-entry-review.md); [repository layout](../../../../engineering/repository-layout.md).
- Completed work / evidence: F1.1 (host, contracts, capability registry), F1.2 (shell, desktop host, installer packaging scripts and manifest tools, updater), F1.3 (persistence, artifact store, authentication, authorization, secrets/encryption); `.github/workflows/ci.yml`; test suites (Persistence 8, Artifacts 11, Security 37, Server 35, Contract 16, Contracts 21, Capabilities 20, Architecture 12; contracts client 19, web 38, desktop/updater 26); empty placeholder directories under `tests/clinical-regression`, `tests/performance`, `tests/security`, `tests/end-to-end`, `tests/recovery`, `deployment/containers`, `deployment/on-prem`, `native/`, `connectors/`, `tools/`; existing `deployment/desktop-installers` scripts and manifest verifier.
- Feature and task files: [F1.4 feature](feature.md), T1.4.1–T1.4.5 task files, backlog F1.4, TPS-FR-165/182/186.

## Findings

- **Goal fit:** TPS-FR-165 requires installation checks with results stored against the software version; its **site acceptance and periodic checks belong to F5.5**, while F1.4 supplies the versioned build, gate, artifact and release evidence those checks consume. TPS-FR-182 requires safety-critical functions linked to hazards, risk controls and verification evidence under change control; F1.4 provides the gate/evidence/manifest links and the governance records, without fabricating hazard content that belongs to the owning clinical features. TPS-FR-186 requires identifying changed algorithms, models, schemas and workflow behaviour and requiring regression validation; this is implemented as change-impact selection in T1.4.2, not merely "run everything". No requirement text change is needed; trace links are refined below.
- **Design fit:** Architecture §12 defines the pipeline sequence and states that CI may generate release candidates while clinical site activation remains controlled. The repository currently has only a two-job merge gate (`.github/workflows/ci.yml`: Linux .NET build/tests with PostgreSQL and Node workspace build/typecheck/tests). F1.4 extends that workflow and adds a separate release-candidate workflow; no Kubernetes is introduced. F1.2's packaging scripts and manifest writer/verifier are reused rather than replaced. `deployment/containers` is empty and there is no server Dockerfile, so F1.4.1 adds a buildable server image, with registry push and production OCI signing left as release gates.
- **Dependencies and reuse:** F1.1–F1.3 are `Done`; the existing suites, OpenAPI snapshot/generated client, `deployment/desktop-installers/*.mjs`, updater manifest verification, `ISecretResolver` conventions and threat-model style are reusable. Native engines, connectors, clinical import and clinical datasets do not exist yet (F2/F3/F4), so pipeline jobs and dataset slots for them must be explicit placeholders that fail closed when required, never silently pass. F1.4 does not depend on F1.5; the transition records defined here are structured so T1.5.3 can later ingest them.
- **Interface impact:** No public HTTP/OpenAPI change and no breaking v1 change. New repository-level machine-readable artifacts: build metadata, `gate-summary.json`, CycloneDX SBOM, provenance record, checksums, release manifest (versioned schema), dataset manifests/index, controlled promotion records. Existing desktop artifact manifest/updater formats are extended compatibly where needed.
- **Safety, security and clinical controls:** Fail closed on failed or skipped gates, missing signing configuration, checksum mismatch, tampered manifests, missing SBOM/provenance links, unapproved tolerances and skipped promotion stages. Signing keys/certificates exist only as secret references injected at release time; nothing secret or PHI enters source control, logs or SBOMs. Unsigned candidates are explicitly `releaseReady=false` and cannot be activated. CI has no credentials or workflow path to approve, site-qualify or activate a release; separation of duties (approver ≠ builder) is enforced. Test datasets use synthetic PHI-free fixtures now; real golden datasets and clinical tolerances arrive through the same governance scheme in F2/F4 and validation.
- **Testability and evidence:** Everything can be automated and verified on GitHub-hosted Linux runners with PostgreSQL: workflows, gate runner/mapping, build metadata, SBOM/provenance/checksum/manifest tooling, dataset validator, promotion state machine and tampered/failed negative fixtures; tests use ephemeral self-signed keys for signing/verification only. Windows/macOS packaging, Authenticode, notarization, fresh-VM installs, production registries/keys, HSM/KMS custody, approved golden datasets and clinical site acceptance/activation cannot be produced here and are recorded as release gates, not silently claimed.
- **Documentation and tracking:** Add [ADR-010](../../../../adr/ADR-010-validated-release-pipeline.md) (accepted for F1.4), `docs/architecture/release-pipeline.md` (pipeline, gate catalog, evidence schemas, signing trust boundary), `docs/engineering/test-dataset-governance.md` (T1.4.4), `docs/engineering/controlled-deployment.md` (T1.4.5), server/containers README updates, repository layout, feature/task evidence, threat model mapping and trackers in each task commit.

## Confirmed decisions

| Topic | Decision |
|---|---|
| Runner topology | GitHub Actions hosted runners; Linux is the primary automated-verification environment, Windows/macOS runners are required only for target-OS packaging; actual signing/notarization/fresh install remain release-agent gates. |
| Signing | Keys and certificates are injected only through secret references; missing signing configuration fails closed and may produce only an explicitly marked unsigned, non-releasable candidate. Ephemeral self-signed test certificates are used in automated tests only and never enter release artifacts. |
| Container images | T1.4.1 adds `deployment/containers/server/Dockerfile`, local/CI image build and smoke test; T1.4.3 adds image SBOM/checksum and a signing hook. Registry push and production OCI signing require release credentials and remain release gates. |
| Clinical datasets | T1.4.4 delivers the governance framework, manifest schema/validator and self-generated synthetic (PHI-free) fixtures now; real golden DICOM/geometry/dose/QA datasets and approved clinical tolerances are added by F2/F4 and clinical validation under the same scheme. No tolerance is invented. |
| TPS-FR-165 boundary | Site acceptance and periodic checks belong to F5.5; F1.4 delivers versioned build/release evidence and the site-qualification stage record they consume. |
| ADR | ADR-010 is promoted from Proposed to Accepted for F1.4 with the trust-boundary and evidence decisions recorded in `docs/adr/ADR-010-validated-release-pipeline.md`. |
| Gate policy | Required gates fail closed: build (warnings-as-errors), full tests with PostgreSQL, workspace build/typecheck/tests, OpenAPI snapshot/client drift, dependency vulnerability scan, skip guard in CI, impact-selected suites. No arbitrary coverage threshold. |
| Task order | T1.4.1 → T1.4.2 → T1.4.4 → T1.4.3 → T1.4.5 (gates need the dataset contract; the release manifest consumes gate evidence and dataset references). |

## Decisions

- [ ] No change
- [x] Design change — recorded in [ADR-010](../../../../adr/ADR-010-validated-release-pipeline.md) (accepted); architecture §13 row updated. T1.4.1/T1.4.3 add `docs/architecture/release-pipeline.md`; T1.4.4 adds `docs/engineering/test-dataset-governance.md`; T1.4.5 adds `docs/engineering/controlled-deployment.md`. No existing architecture decision is superseded.
- [x] Requirement change — none. Trace links refined: T1.4.1 → TPS-FR-165, 186; T1.4.2 → TPS-FR-165, 182, 186; T1.4.3 → TPS-FR-165, 182; T1.4.4 → TPS-FR-182, 186; T1.4.5 → TPS-FR-165, 182, 186.
- [x] Task/scope change — all five task files refined with concrete scope, controls, acceptance criteria and release gates; task order adjusted to T1.4.1, T1.4.2, T1.4.4, T1.4.3, T1.4.5. No tasks added, removed or deferred; F1.4 keeps five tasks.
- [ ] Deferral / blocker — none. Target-OS signing/notarization, release keys/registries, approved clinical datasets and site acceptance are recorded as release gates, not blockers.

## Resulting edits

- `entry-review.md` added and linked from `feature.md`; `feature.md` updated (objective, deliverables, dependencies, acceptance); T1.4.1–T1.4.5 task files refined.
- `docs/adr/ADR-010-validated-release-pipeline.md` added; architecture §13 ADR-010 row marked Accepted.
- New documents created by tasks: `docs/architecture/release-pipeline.md`, `docs/engineering/test-dataset-governance.md`, `docs/engineering/controlled-deployment.md`, server/container READMEs.
- Trackers: F1.4 stays `Ready` with five `Ready` tasks at entry; T1.4.1 moves F1.4 to `In progress` when it starts.

## Follow-ups and release gates

- Windows Authenticode signing, macOS signing/notarization/stapling and fresh-VM installation on target-OS runners.
- Production signing keys, HSM/KMS custody, container registry push and production OCI image signing.
- Approved golden clinical datasets (DICOM, geometry, dose, QA) and clinically approved numerical tolerances delivered by F2/F4 and clinical validation.
- Site acceptance and periodic checks, and clinical site activation by accountable site staff (F5.5 and operational process).
- Independent penetration test and supply-chain audit (F5.4/release validation).

## Implementation sequence

1. **T1.4.1** — extend CI merge gates, add a release-candidate workflow with build metadata and reproducibility rules, add the server Dockerfile/image build and explicit `not_available` placeholders for absent native/connector/clinical jobs.
2. **T1.4.2** — gate catalog and runner producing `gate-summary.json`; fail-closed skip guard, OpenAPI/client drift check, dependency vulnerability scans, change-impact suite selection with full-suite fallback and required check list.
3. **T1.4.4** — dataset governance, manifest schema/validator, synthetic PHI-free fixtures, immutable versioning and tolerance-status rules wired into gates and release manifest.
4. **T1.4.3** — SBOM, provenance, checksums, release manifest and signature/verification tooling with fail-closed signing configuration; container image evidence; unsigned candidates marked non-releasable.
5. **T1.4.5** — controlled promotion state machine `candidate → verified → approved → site_qualified → activated` with separation of duties, tamper checks, rollback records and a CI permission boundary that cannot approve or activate.
