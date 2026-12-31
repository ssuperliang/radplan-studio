# ADR-010: Validated release pipeline and controlled clinical release evidence

**Status:** Accepted; implemented by F1.4
**Date:** 2026-12-31
**Work item:** F1.4 / T1.4.1–T1.4.5
**Requirements:** AR-007; TPS-FR-165,182,186
**Supersedes:** none — elaborates architecture v0.3 §12 and proposed ADR-010

## Context

Architecture v0.3 §12 requires a monorepo pipeline: formatting and static checks, .NET/native/React builds, unit and contract tests, integration tests with PostgreSQL/object storage, clinical numerical/DICOM reference tests, security/SBOM, Windows/macOS installer signing and notarization, OCI image signing, deployment and recovery tests, and controlled release approval. It explicitly states that CI may generate release candidates while clinical site activation remains controlled.

At the end of F1.3 the repository has only a merge gate (`.github/workflows/ci.yml`): .NET build with warnings-as-errors and tests against a PostgreSQL service container, plus Node workspace install/build/typecheck/tests. Desktop packaging scripts and artifact-manifest tooling exist from F1.2, but there is no release-candidate workflow, SBOM, provenance, checksummed release manifest, versioned clinical test dataset governance, or promotion control. `deployment/containers` and the placeholder test directories under `tests/` are empty.

Constraints:

- No signing keys, certificates, registry credentials or patient data may live in the repository.
- Hosted Linux runners are the primary automated-verification environment; Windows/macOS packaging and signing can only execute on target-OS agents.
- A clinical release cannot be produced or activated by CI alone; accountable human approval and site qualification are required.
- TPS-FR-165 site acceptance and periodic checks belong to F5.5; TPS-FR-165's release-evidence side, TPS-FR-182 risk-control traceability and TPS-FR-186 change-impact regression validation belong here.

## Decision

1. **Two workflows, one gate policy.** Keep `ci.yml` as the merge/PR gate and add a separate release-candidate workflow triggered by version tag or manual dispatch on `main`. The release workflow reuses the same gate policy, then builds candidate outputs. A candidate is never a clinical release.

2. **Fail-closed gates.** Required gates are: .NET build (warnings-as-errors), full .NET tests with PostgreSQL, workspace install/build/typecheck/tests, OpenAPI snapshot and generated TypeScript client drift, dependency vulnerability scans for NuGet and npm, a CI skip guard (skipped tests fail the gate when the environment is expected) and change-impact suite selection. Unknown or unmatched changed paths select the full suite. Required suites that do not exist yet are explicit `not_available` placeholders that fail when selected, never silent passes. No arbitrary coverage threshold is added.

3. **Traceable evidence bundle.** Every release candidate carries build metadata, a CycloneDX SBOM, build provenance (source commit/tag, workflow run, toolchain versions, lockfile hashes, builder identity), SHA-256 checksums for every artifact, a versioned release manifest combining artifact entries, SBOM/provenance references, gate-summary digest, dataset references and signature state, plus a verifier that cross-checks all links. Missing or inconsistent links fail verification.

4. **Signing trust boundary.** Signing keys and certificates are supplied only via secret references injected at release time and never stored in the repository. When signing configuration is absent, release assembly fails closed for release readiness: it may only emit an explicitly `unsigned` candidate with `releaseReady=false`, which controlled promotion refuses to activate. Automated tests use ephemeral self-signed test certificates only. Windows Authenticode, macOS signing/notarization and production OCI signing run on target-OS/release agents and remain release gates.

5. **Container images.** `deployment/containers/server/Dockerfile` makes the server buildable as an OCI image locally and in CI with a smoke check; T1.4.3 attaches SBOM/checksum and a signing hook. Registry push and production image signing require release credentials and remain release gates.

6. **Clinical test dataset governance.** Dataset manifests record identity, version, provenance, PHI-free/synthetic declaration, file checksums, expected outcomes and tolerance status (`approved` requires an approved reference; `pending_approval` cannot back a release-gate claim). Repo fixtures are self-generated and PHI-free. Real golden DICOM/geometry/dose/QA data and clinically approved tolerances arrive with F2/F4 and clinical validation under the same versioned schema; no tolerance is invented.

7. **Controlled promotion state machine.** Clinical release follows `candidate → verified → approved → site_qualified → activated`, with `rejected` and `rolled_back` outcomes. A promotion tool enforces preconditions fail-closed: no stage may be skipped, approver identity must differ from builder identity, activation requires signed evidence and recorded site qualification, and failed/interrupted transitions leave the prior state intact. Workflow definitions in CI have no credentials or commands to approve, site-qualify or activate a release; activation is a recorded human action. Transition records carry integrity digests compatible with the later clinical audit (T1.5.3).

## Alternatives considered

| Alternative | Why not chosen |
|---|---|
| Single workflow doing both merge gating and release | Conflates PR checks with release evidence; release jobs would be awkward to trigger by tag and harder to constrain. |
| Store development signing keys in the repository | Violates secret-handling rules and the F1.3 threat model; would make unsigned/forged releases indistinguishable. |
| Let CI mark releases approved/activated | Removes separation of duties and violates "no CI pipeline bypasses clinical release authorization". |
| Require external CI service or Kubernetes now | Unnecessary for the current single-host architecture; GitHub Actions plus release agents is sufficient and reversible. |
| Wait for clinical engines before dataset governance | Would leave T1.4.4 blocked; a framework plus synthetic fixtures lets F2/F4 add real datasets under the same schema without rework. |

## Consequences

- Release candidates can be produced and verified on hosted Linux runners; target-OS signing/notarization, registry push, approved clinical datasets and site acceptance remain explicit release gates.
- Future features must register native/connector/clinical suites and datasets in the gate map/manifest schema; an unregistered required suite fails rather than silently passing.
- Jobs for absent toolchains/agents report failure or explicit `not_available`, never success.
- The repository stays free of secrets, signing material and patient data.
- No public API/OpenAPI change results from this decision.

## Internal test environment exemption (F1.6)

The controlled promotion state machine above applies to clinical releases only. It does not apply
to the internal test environment delivered by F1.6 (`deployment/testenv/`,
`.github/workflows/deploy-testenv.yml`) — a single cloud VM running docker compose with
synthetic/de-identified data (never PHI). The exemption is bounded by structural constraints that
keep this tooling incapable of serving as a clinical channel: no container-registry push or
release credentials, no invocation of `deployment/release/promote.mjs`, deployment only to the
single host named by the `TESTENV_*` secrets, a workflow header marking the file "internal test
environment only", and static tests (`tools/ci/tests/testenv-deploy.test.mjs`) pinning that shape
while `tools/ci/tests/promotion.test.mjs` keeps guarding the clinical channel. The decision is
recorded in the [F1.6 entry
review](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.6-internal-test-environment-deployment/entry-review.md)
and the threat model ([T-20](../security/threat-model.md)); this ADR decision is unchanged.

## Verification

Implemented and verified by T1.4.1–T1.4.5; evidence is recorded in the task files, `docs/architecture/release-pipeline.md`, `docs/engineering/test-dataset-governance.md`, `docs/engineering/controlled-deployment.md` and CI runs.
