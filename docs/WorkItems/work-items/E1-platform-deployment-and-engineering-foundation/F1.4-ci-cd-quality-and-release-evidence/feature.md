# Feature F1.4: CI/CD, quality and release evidence

**Status:** Done  
**Progress:** T1.4.1–T1.4.5 Done — all tasks implemented and accepted 2026-12-31 (CI/release-candidate pipelines, required gates and impact selection, dataset governance, digest-bound signed release evidence, controlled promotion workflow); review fixes merged in `58637f8`, `52f697d`, `f2fa14e`, `d966834`  
**Epic:** E1  
**Requirements:** TPS-FR-165,182,186  
**Architecture baseline:** v0.3, proposed  
**Entry review:** [entry-review.md](entry-review.md) (2026-12-31, accepted by @ssuperliang)

## Objective and scope

Deliver a reproducible, fail-closed build and release-evidence pipeline that lets CI produce traceable release candidates while clinical site activation stays a controlled human decision.

Per the [entry review](entry-review.md):

- Extend the existing merge/PR CI (`ci.yml`) with required gates: warnings-as-errors build, full tests against PostgreSQL, workspace build/typecheck/tests, OpenAPI snapshot/client drift, dependency vulnerability scans, a CI test-skip guard and change-impact suite selection (TPS-FR-186) with full-suite fallback.
- Add a release-candidate workflow and build metadata covering .NET, React, desktop packaging scripts, the server container image and explicit fail-closed placeholders for native/connector/clinical suites that do not exist yet.
- Produce SBOM, provenance, SHA-256 checksums, a versioned release manifest and signature/verification tooling. Signing keys exist only as injected secret references; missing keys fail closed and yield only a clearly non-releasable unsigned candidate.
- Establish clinical test dataset governance with manifest validation, provenance/checksum rules, explicit tolerance status and synthetic PHI-free fixtures; real golden datasets and approved tolerances arrive with F2/F4 under the same scheme.
- Define and enforce the controlled promotion state machine `candidate → verified → approved → site_qualified → activated`, with separation of duties and no CI path to approve or activate.

TPS-FR-165 site acceptance and periodic checks belong to F5.5; F1.4 supplies the versioned release evidence they consume. Target-OS signing/notarization, production keys/registries, approved clinical datasets and penetration testing remain explicit release gates, not claimed here.

## Deliverables and interfaces

- CI and release-candidate workflows (`.github/workflows/`), gate runner, impact map, build metadata, server container Dockerfile and local/CI build/smoke.
- Release evidence bundle: CycloneDX SBOM, provenance record, SHA-256 checksums, versioned release manifest, signature objects and verification tooling; container image SBOM/checksum and signing hook.
- Dataset governance schema, validator, registry index and synthetic fixtures under `tests/clinical-regression/`.
- Controlled promotion state machine, record format, promotion/verification tool and rollback transitions.
- ADR-010; `docs/architecture/release-pipeline.md`; `docs/engineering/test-dataset-governance.md`; `docs/engineering/controlled-deployment.md`; README, repository layout and tracker updates.
- No public HTTP/OpenAPI change; existing desktop artifact manifest/updater formats are extended compatibly.

## Dependencies and risks

- Depends on F1.1–F1.3 (`Done`): host/contracts/capabilities, client shell/installer packaging/updater, persistence/security/threat model. Reuses packaging scripts, manifest verifier, OpenAPI snapshot checks and existing suites.
- Absent native engines, connectors and clinical import/engines (F2–F4) are represented by explicit `not_available` placeholders that fail when required, never silent passes.
- Risks: supply-chain tampering; secret leakage; gates silently skipped; reproducibility drift; release artifacts mislabeled release-ready; PHI entering fixtures; CI bypassing release authorization. Controls map to tests in the task files and `docs/architecture/release-pipeline.md`.
- Release gates (not claimed as done): Windows/macOS signing, notarization and fresh-VM install on target-OS runners; production signing keys/HSM/KMS custody; container registry push and OCI signing; approved golden clinical datasets and tolerances; site acceptance/periodic checks (F5.5); independent penetration/supply-chain audit.

## Feature entry review

Completed 2026-12-31 before T1.4.1: see [entry-review.md](entry-review.md). ADR-010 is accepted for F1.4; no requirement change; all five tasks refined and ordered T1.4.1 → T1.4.2 → T1.4.4 → T1.4.3 → T1.4.5.

## Tasks (5)

- [T1.4.1: Build multi-platform pipelines](T1.4.1-build-multi-platform-pipelines.md)
- [T1.4.2: Implement automated test gates](T1.4.2-implement-automated-test-gates.md)
- [T1.4.3: Generate signed release artifacts](T1.4.3-generate-signed-release-artifacts.md)
- [T1.4.4: Create clinical test dataset governance](T1.4.4-create-clinical-test-dataset-governance.md)
- [T1.4.5: Define controlled deployment workflow](T1.4.5-define-controlled-deployment-workflow.md)

## Feature acceptance and evidence

- All child tasks Done with evidence links and reviewed exceptions. — T1.4.1–T1.4.5 are Done (approved by @ssuperliang, 2026-12-31); review fixes merged in `58637f8` (deterministic startup-validation test), `52f697d` (counts, assemble self-check and container digest binding), `f2fa14e` (task evidence counts and run records) and `d966834` (base image digest resolution).
- Feature-level integration and negative-path tests pass: tampered artifacts/manifests rejected; missing signing configuration fails closed and stays non-releasable; skipped tests fail CI gates; unknown changed paths select the full suite; dataset manifests missing provenance or claiming unapproved tolerances are rejected; promotion rejects skipped stages, self-approval, unsigned activation and tampered records; workflow definitions contain no path for CI to approve or activate. — Measured 2026-12-31: `node --test tools/ci/tests/*.test.mjs` 56/56 (build metadata 8, gates 15, datasets 7, release 12, promotion 10, pipeline configuration 4); workspace 139 (CI tools 56, contracts client 19, web 38, desktop 26); .NET 160 with PostgreSQL and 0 skipped. Real runs: `ci.yml` [52905744456](https://github.com/ssuperliang/radplan-studio/actions/runs/52905744456) green on `d966834`; `release-candidate.yml` [52906023903](https://github.com/ssuperliang/radplan-studio/actions/runs/52906023903) succeeded end to end — container image digest recorded and bound into manifest/provenance/SBOM (`pkg:oci/radplan-server@sha256%3A7bad9707…`), the `verify-release.mjs release --json` self-check step passed, and the bundle stayed unsigned with `releaseReady: false`. Negative paths are enumerated in the task files, `docs/architecture/release-pipeline.md`, `deployment/release/README.md` and `docs/engineering/controlled-deployment.md`.
- Requirements, risk controls and architecture/interface traceability reviewed: TPS-FR-165/182/186 mapped to tasks and tests; ADR-010 and release-pipeline documentation updated; target-OS signing/notarization, production keys/registries, approved clinical datasets and site acceptance remain explicit release gates. — TPS-FR-165/182/186 traced in T1.4.1–T1.4.5; ADR-010, `docs/architecture/release-pipeline.md`, `docs/engineering/test-dataset-governance.md` and `docs/engineering/controlled-deployment.md` updated; the CI permission boundary is asserted by `tools/ci/tests/promotion.test.mjs`; remaining release gates are recorded below and in [entry-review.md](entry-review.md).

**Known limits carried as release gates:** Windows Authenticode/macOS notarization and fresh-VM install on target-OS agents; production signing keys/HSM/KMS custody and public-key rotation; `RADPLAN_RELEASE_PUBLIC_KEY` provisioning for the signed self-check; container registry push and production OCI image signing; approved golden clinical datasets and numerical tolerances (F2/F4); site acceptance/periodic checks and qualification content (F5.5); independent penetration/supply-chain audit (F5.4); branch-protection required-check activation; durable archival of release evidence beyond GitHub artifact retention; and SHA-pinning of GitHub Actions. None are claimed as done.

## Reviewer and approval

- Owner: @ssuperliang
- Engineering/clinical reviewers: @ssuperliang (engineering, 2026-12-31); clinical/physics review deferred to clinical deployment milestones (F4.1/F5.4)
- Approval record: Accepted as Done on 2026-12-31 with the understanding that architecture, APIs and pipeline details are not final and will evolve; review fixes merged in `58637f8`, `52f697d`, `f2fa14e`, `d966834`. Target-OS signing/notarization, production keys/HSM/KMS and registry push, approved clinical datasets/tolerances, site acceptance (F5.5), independent audit and branch-protection activation remain tracked release gates. See [design change tolerance](../../../../engineering/design-change-tolerance.md).
