# CI/CD, Quality Gates and Release Evidence

**Status:** Accepted with F1.4 as Done (2026-12-31); implemented by T1.4.1 (pipeline baseline), T1.4.2 (required gates, change-impact selection, skip guard and vulnerability scans), T1.4.4 (dataset governance, synthetic fixtures and registry validation), T1.4.3 (release evidence bundle, SBOMs, provenance, checksums, detached signing and container digest binding) and T1.4.5 (controlled promotion state machine and ledger). Verified in CI: `ci.yml` run [52905744456](https://github.com/ssuperliang/radplan-studio/actions/runs/52905744456) and `release-candidate.yml` run [52906023903](https://github.com/ssuperliang/radplan-studio/actions/runs/52906023903) (unsigned, digest-bound, bundle self-check passed).  
**Requirements:** AR-007; TPS-FR-165, 182, 186  
**Decision:** [ADR-010](../adr/ADR-010-validated-release-pipeline.md) (accepted for F1.4)  
**Related:** [feature entry review](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.4-ci-cd-quality-and-release-evidence/entry-review.md) · [versioning and upgrades](versioning-and-upgrades.md) · [installation packaging](../../deployment/desktop-installers/README.md) · [container deployments](../../deployment/containers/README.md)

## Purpose and boundaries

RadPlan Studio separates **CI verification** from **release candidates** and from **clinical release approval** (architecture v0.3 §12, ADR-010):

- CI and release-candidate workflows may build, test and assemble evidence; they never approve, site-qualify or activate a clinical release.
- CI generates release candidates that may be unsigned and explicitly non-releasable; signing keys and certificates are never stored in the repository.
- Target-OS installer signing/notarization and fresh-machine installation run only on self-hosted Windows/macOS release agents and remain release gates.
- TPS-FR-165 site acceptance and periodic checks belong to F5.5; this pipeline produces the versioned build/release evidence those checks consume.

## Workflows

| Workflow | Trigger | Purpose |
|---|---|---|
| [`.github/workflows/ci.yml`](../../.github/workflows/ci.yml) | Push to `main`, pull requests | Merge gate: required test gates through `tools/ci/gates.mjs` (change-impact selection on pull requests, full suite on `main`), server container image build + smoke, reproducible build comparison. |
| [`.github/workflows/release-candidate.yml`](../../.github/workflows/release-candidate.yml) | Version tag `v*` or manual `workflow_dispatch` on `main` | Builds a release candidate, runs the same full required gate set on Linux, optionally invokes signed desktop packaging on self-hosted release agents, and publishes `build-metadata.json` plus `gate-summary.json` evidence. |

Both workflows use `permissions: contents: read`, cancel superseded CI runs and do not request write tokens or OIDC release credentials. Release-candidate artifacts and evidence are retained for 7 days; durable release archives remain an operational release gate, and promotion records are kept in the operator-selected state directory by T1.4.5 (`deployment/release/promote.mjs`).

### CI jobs (`.github/workflows/ci.yml`)

| Job | Runner | Checks |
|---|---|---|
| `quality-gates` | `ubuntu-latest` + PostgreSQL 16 service | Runs `node tools/ci/gates.mjs run` (pull requests: `--changed-files`, `main`: `--all`), which evaluates the required gate catalog including .NET build/tests with `RADPLAN_TEST_POSTGRES`, OpenAPI/generated-client drift, workspace install/build/typecheck/tests, NuGet/npm vulnerability scans and the skip guard. Uploads `gate-summary` even on failure. |
| `container` | `ubuntu-latest` | `docker build` of `deployment/containers/server/Dockerfile`; liveness smoke against `/health/live` through `deployment/containers/smoke-test.sh`. |
| `reproducibility` | `ubuntu-latest` | Builds the workspace twice and compares deterministic digests of `apps/web/dist`; publishes the server twice and compares deterministic digests of both publish trees. |

### Release-candidate jobs (`.github/workflows/release-candidate.yml`)

| Job | Runner | Behaviour |
|---|---|---|
| `candidate` | `ubuntu-latest` + PostgreSQL 16 service | Resolves the candidate version (input → tag without `v` → `0.0.0-sha.<short>`), runs the full required gate set via `node tools/ci/gates.mjs run --all` (identical to CI `main`), records tool versions, publishes `artifacts/server-publish`, copies `apps/web/dist` to `artifacts/web-dist`, generates the NuGet/npm SBOMs and uploads `candidate-artifacts` including `gate-summary.json`, `dataset-references.json`, `sbom/` and `nuget-packages.json`. |
| `container` | `ubuntu-latest` | Builds `radplan-server:<version>` and runs the liveness smoke, then records `container-evidence.json` (`--image-digest`/`--base-image-digest` resolved with `docker image inspect`, passed smoke test, commit and workflow run id) through `deployment/release/container-evidence.mjs` and uploads it as `container-evidence`. |
| `desktop-windows` | `[self-hosted, windows, release-agent]` | Runs only when manual dispatch sets `package_desktop=true`; invokes `deployment/desktop-installers/package-windows.ps1` with signing/secret inputs from repository secrets. The script fails closed when signing configuration is missing. Uploads `desktop-windows`. |
| `desktop-macos` | `[self-hosted, macos, release-agent]` | Same gating; invokes `package-macos.sh <version> arm64` and uploads `desktop-macos`. |
| `assemble` | `ubuntu-latest` | Runs when `candidate` succeeded (even if optional jobs failed/skipped). Downloads candidate artifacts and container evidence, writes `build-metadata.json` with per-job statuses, generates `sbom-container.cdx.json` from `container-evidence.json`, then runs `deployment/release/assemble-release.mjs --container-evidence …` to build and atomically publish the bundle (`release/`: manifest, provenance, checksums, SBOMs, container evidence, gate summary, dataset references, artifacts, optional detached signatures). A final `verify-release.mjs release --json` self-check must pass before the `release-evidence` artifact is uploaded. Failed jobs/gates, missing or mismatched container evidence, or mismatched artifacts fail assembly. |

Job results are mapped explicitly into build metadata: `success → executed`, `skipped → not_available` with a reason, `failure/cancelled → failed` with a reason. A skipped or unavailable job can never appear as a successful build.

## Required test gates

Implemented by `tools/ci/gates.mjs` (Node, no external dependencies); both CI and the release-candidate `candidate` job invoke the same runner. Gate ids are stable machine-readable names. `clinical-regression`, `performance-tests` and `ui-e2e` are registered as `not_available` with reasons; selecting such a suite fails the run instead of passing silently.

| Gate id | Suite | Behaviour |
|---|---|---|
| `workspace-install` | `workspace` | `pnpm install --frozen-lockfile`. |
| `dotnet-build` | `dotnet` | `dotnet build RadPlanStudio.slnx -c Release -warnaserror --nologo`. |
| `dotnet-tests` | `dotnet` | `dotnet test RadPlanStudio.slnx -c Release --no-build -v minimal`; parses `Passed!/Failed!` summaries. Fails on non-zero exit, unparseable summary, or any failed test; skipped tests feed the skip guard. |
| `openapi-drift` | `contracts` | Runs the OpenAPI snapshot contract test (`OpenApi_document_matches_committed_v1_snapshot`), regenerates the TypeScript client with `pnpm --filter @radplan/contracts-client generate`, compares `src/Contracts/RadPlan.Contracts.Client/src/schema.d.ts`, and always restores the committed file. Drift names the regeneration command and never rewrites the repository. |
| `workspace-build` | `workspace` | `pnpm build`. |
| `workspace-typecheck` | `workspace` | `pnpm typecheck`. |
| `workspace-tests` | `workspace` | `pnpm test`; parses node:test TAP and Vitest summaries. Fails on non-zero exit, unparseable output, or reported failures. |
| `vulnerability-scan` | `security` | `dotnet list RadPlanStudio.slnx package --vulnerable --include-transitive` and `pnpm audit --json`. Fails on any NuGet high/critical/unknown finding, npm high/critical count, scanner non-zero exit or malformed scanner output; credentials are not persisted and output tails contain no tokens. |
| `dataset-governance` | `datasets` | Validates `tests/clinical-regression/dataset-index.json`, every dataset manifest, on-disk checksums/sizes, unlisted files, version immutability and synthetic/PHI-free rules via `tools/ci/datasets.mjs`; fails with actionable diagnostics (see [test dataset governance](../engineering/test-dataset-governance.md)). |
| `skip-guard` | `quality` | Derived gate, always selected. When `CI` or `RADPLAN_TEST_POSTGRES` is set, any skipped test in a selected test gate, or a selected test gate whose summary cannot be parsed, fails the run. Locally without those variables skipped tests are allowed and recorded. |
| `clinical-regression` | `clinical-regression` | `not_available` — clinical engines and approved golden datasets arrive with F2/F4 (dataset governance by T1.4.4). |
| `performance-tests` | `performance` | `not_available` — performance budgets arrive with F4/F5. |
| `ui-e2e` | `ui-e2e` | `not_available` — UI/desktop automation arrives with F3/F5. |

Dependencies are pulled in automatically: selecting `dotnet-tests` or `openapi-drift` also selects `dotnet-build`, and workspace gates select `workspace-install`. Any failed gate, tool error, unparseable result, selected unavailable suite or skip-guard failure produces a non-zero exit and a `failureReasons` list naming each gate.

### Change-impact selection (`tests/test-impact-map.json`)

`selectGates` maps changed repository paths to suites through declarative rules (schema version 1):

- `alwaysSuites` (`security`, `datasets`) run for every change set; `fullSuites` (`dotnet`, `contracts`, `workspace`, `security`, `datasets`) run for explicit `--all` and fail-safe fallbacks.
- Suites map to gate ids; rules match path globs in order (all matching rules contribute):
  - contracts/OpenAPI (`src/Contracts/**`) → `dotnet`, `contracts`, `workspace`
  - .NET sources, tests, build props and solution files → `dotnet`, `contracts`
  - web, desktop, generated client, CI tooling and package manifests → `workspace`
  - workflows and deployment files → `dotnet`, `contracts`, `workspace`
  - documentation (`docs/**`, `README.md`, root Markdown/config) → no extra suite beyond `alwaysSuites`
  - native and connector paths → `dotnet`, `clinical-regression` (unavailable → fails)
  - `tests/clinical-regression/**` → `datasets` (governance validation; the unavailable `clinical-regression` suite joins this rule when F2/F4 deliver clinical regression tests); `tests/performance/**` → `performance`; `tests/end-to-end/**` → `ui-e2e`
- Unknown paths, or a missing/empty changed-file list, select `fullSuites` (`mode: unknown-path-fallback` or `all`) so new directories cannot bypass the merge gate.
- The map is validated on load: unknown suites, empty suites/rules, invalid schema and unreadable JSON throw (fail closed).
- Local reproduction:

```bash
node tools/ci/gates.mjs select --changed-files changed.txt   # prints the selection JSON
node tools/ci/gates.mjs run --all --output artifacts/gate-summary.json
node tools/ci/gates.mjs run --changed-files changed.txt --output artifacts/gate-summary.json
```

### Gate summary (`gate-summary.json`)

Every run writes schema version 1 atomically (also on failure; the `gates` array below is abridged and always contains all catalog gates):

```json
{
  "schemaVersion": 1,
  "application": "RadPlan Studio",
  "generatedAt": "2026-12-31T00:00:00.000Z",
  "inputs": [
    { "path": "tests/test-impact-map.json", "present": true, "size": 2457, "sha256": "…" },
    { "path": "global.json", "present": true, "size": 111, "sha256": "…" },
    { "path": "pnpm-lock.yaml", "present": true, "size": 84459, "sha256": "…" }
  ],
  "selection": {
    "mode": "changed-files",
    "reason": "Suites selected by tests/test-impact-map.json",
    "changedFiles": ["apps/web/src/App.tsx"],
    "matchedRules": ["workspace"],
    "unmatchedFiles": [],
    "selectedSuites": ["workspace", "security", "datasets"],
    "selectedGates": ["workspace-install", "workspace-build", "workspace-typecheck", "workspace-tests", "vulnerability-scan", "dataset-governance", "skip-guard"],
    "selectedUnavailableGates": []
  },
  "overall": "passed",
  "failureReasons": [],
  "gates": [
    { "id": "dotnet-build", "suite": "dotnet", "selected": false, "status": "skipped", "reason": "Not selected by the change-impact map for this change set" },
    { "id": "workspace-build", "suite": "workspace", "selected": true, "status": "passed", "command": "pnpm build", "durationMs": 1234 },
    { "id": "dataset-governance", "suite": "datasets", "selected": true, "status": "passed", "command": "dataset governance validation", "details": { "datasetCount": 2 } }
  ]
}
```

- Every catalog gate appears exactly once with `status` in `passed | failed | skipped | not_available`; `overall` is `passed` only when no selected gate failed or was unavailable.
- Failed gates carry `failureReason`, and command-based gates add `exitCode`, `details.outputTail` (tail-capped) and, for test/vulnerability gates, parsed `tests` or `findings` counts.
- `inputs` records SHA-256 digests and sizes of the impact map and lockfiles actually present at run time (`present: false` when absent), tying the summary to the exact change-selection and dependency closure.
- `validateGateSummary` rejects missing fields, malformed `inputs`, duplicate or unknown gate ids, inconsistent `overall`/`failureReasons`, and malformed counts. A missing or invalid summary is a failed piece of evidence for T1.4.3.
- Local runs skip nothing silently: the skip guard is recorded with `enforced` and `skippedTests` so a local summary can never be confused with CI evidence.

### Required checks for branch protection

Repository branch protection on `main` must require these check runs from `.github/workflows/ci.yml` (the stable job ids and workflow display names are shown; configure the check-run names GitHub reports for the workflow):

| Check (job id / name) | Workflow | Purpose |
|---|---|---|
| `quality-gates` / `Quality gates` | CI | Required gate catalog, impact-selected on pull requests and full on `main`; uploads `gate-summary`. |
| `container` / `Server container image` | CI | Server image build + `/health/live` smoke. |
| `reproducibility` / `Reproducible build check` | CI | Deterministic web bundle and server publish digests. |

The `release-candidate.yml` jobs are release-approval gates, not pull-request checks, and must not be marked as required PR checks. Branch-protection settings remain repository administration owned by the repository owner; the workflow only produces the named checks.

## Reproducible builds

- **Pinned inputs:** .NET SDK band pinned by `global.json` (`rollForward: latestFeature`), Node 22 and pnpm 12 pinned by `packageManager`; `pnpm install --frozen-lockfile` rejects lockfile drift; `Directory.Build.props` sets `Deterministic=true` and `ContinuousIntegrationBuild=true` in CI and treats warnings as errors.
- **Deterministic digests:** `tools/ci/digest.mjs <path>` prints the SHA-256 of a file, or for a directory a tree digest defined as SHA-256 over byte-wise sorted rows `relative/path\0size\0sha256\n`. The digest is independent of absolute path, filesystem order and creation order; symlinks are rejected.
- **Verification:** the CI `reproducibility` job rebuilds the web bundle and republishes the server, comparing digests with `diff`. Identical inputs produce identical digests (verified 2026-12-31 for both artifacts).
- Build metadata records the digests of the lockfiles actually used, so evidence is tied to the exact dependency closure.

## Build metadata schema (`build-metadata.json`)

Implemented by `tools/ci/build-metadata.mjs` (Node, no external dependencies):

```json
{
  "schemaVersion": 1,
  "application": "RadPlan Studio",
  "generatedAt": "2026-12-31T00:00:00.000Z",
  "source": { "commit": "abcdef1234567", "ref": "refs/tags/v0.1.0", "tag": "v0.1.0" },
  "version": "0.1.0",
  "workflow": { "name": "Release candidate", "runId": "123", "runAttempt": 1 },
  "toolchain": { "dotnet": "10.0.405", "node": "v22.22.3", "pnpm": "12.16.1" },
  "lockfiles": { "global.json": { "sha256": "…", "size": 86 }, "pnpm-lock.yaml": { "sha256": "…", "size": 4489 } },
  "artifacts": [
    { "name": "server-publish", "kind": "server", "type": "directory", "size": 0, "sha256": "…", "files": 0 }
  ],
  "jobs": [
    { "name": "dotnet", "status": "executed" },
    { "name": "native", "status": "not_available", "reason": "…" }
  ]
}
```

Rules enforced by `createBuildMetadata`/`validateBuildMetadata`:

- `source.commit` is a 7–40 character hex SHA; `ref` and `workflow.name` are required; timestamps are valid ISO-8601.
- At least one artifact and one lockfile; artifact names and job names are unique; artifacts are sorted by name.
- Artifact digests are lowercase SHA-256; sizes/files counts are non-negative integers; file vs directory type is recorded.
- Job status is one of `executed`, `not_available`, `failed`; any non-`executed` status requires a reason.
- CLI usage (the same script used by the workflow):

```bash
node tools/ci/build-metadata.mjs --output build-metadata.json \
  --commit "$GITHUB_SHA" --ref "$GITHUB_REF" --tag "$GITHUB_REF_NAME" --version 0.1.0 \
  --workflow "Release candidate" --run-id "$GITHUB_RUN_ID" --run-attempt "$GITHUB_RUN_ATTEMPT" \
  --tool dotnet=10.0.405 --tool node=v22.22.3 --tool pnpm=12.16.1 \
  --artifact server:server-publish=downloaded/server-publish \
  --artifact web:web-dist=downloaded/web-dist \
  --job dotnet=executed --job native=not_available=no native sources yet
```

The script writes nothing and exits non-zero on invalid arguments, missing artifacts or missing lockfiles. Invalid or incomplete evidence cannot be published.

## Server container image

[`deployment/containers/server/Dockerfile`](../../deployment/containers/server/Dockerfile) is a two-stage build using repository-root context:

- Build stage `mcr.microsoft.com/dotnet/sdk:10.0` restores and publishes `apps/server/RadPlan.Server.csproj` in Release with `UseAppHost=false`.
- Runtime stage `mcr.microsoft.com/dotnet/aspnet:10.0` runs as non-root user `app`, listens on `http://+:8080`, sets `DOTNET_EnableDiagnostics=0`, creates `/app/data/artifacts` owned by `app`, and starts `dotnet RadPlan.Server.dll`.
- No secrets, connection strings or certificates are baked into the image; configuration is supplied at runtime via environment variables or mounted secret files (same conventions as the host).
- `deployment/containers/smoke-test.sh <image> [port]` starts the container on loopback, polls `GET /health/live` for up to 30 s and prints container logs on failure.

Registry push and production OCI image signing require release credentials and are release gates; T1.4.3 adds SBOM/checksum evidence and the detached [container signing hook](../../deployment/release/README.md).

## Clinical dataset governance

[`docs/engineering/test-dataset-governance.md`](../engineering/test-dataset-governance.md) defines dataset lifecycle, roles, storage/PHI rules, the versioned manifest schema, digest/immutability rules, expected-outcome/tolerance approval rules and registry index. `tools/ci/datasets.mjs` validates the repository end to end (`validate`, `references`); `tools/ci/generate-clinical-fixtures.mjs` deterministically generates the synthetic PHI-free fixtures under [`tests/clinical-regression/`](../../tests/clinical-regression/README.md). The `dataset-governance` gate runs on every change set, and the release candidate writes `dataset-references.json` (id/version/digest/eligibility) for the T1.4.3 release manifest. Real golden datasets and clinically approved tolerances remain release gates owned by F2/F4 and clinical validation.

## Signed release evidence bundle (T1.4.3)

Implemented by `deployment/release/` (see [release tooling README](../../deployment/release/README.md)); contracts are validated by `release-contracts.mjs` and used by both assembly and verification.

Bundle (`release/`):

```text
release-manifest.json          # schema v1: version, source, toolchain, lockfiles, artifacts, datasets, evidence digests, signature block, releaseReady
release-manifest.sig.json      # detached Ed25519 signature over manifest bytes (signed candidates only)
checksums.sha256               # "<sha256>  <relative-path>" for every other regular file in the bundle (including artifact files)
checksums.sha256.sig.json      # detached Ed25519 signature over checksums.sha256 (signed candidates only)
build-metadata.json            # T1.4.1 evidence copied from the candidate job
container-evidence.json        # container job image digest, base image digest, smoke test and run identity
gate-summary.json              # T1.4.2 gate summary; assembly/verification require overall "passed"
dataset-references.json        # T1.4.4 dataset id/version/digest/eligibility references
provenance.json                # builder identity/workflow/run, source, toolchain, lockfiles, input/SBOM/artifact digests, job statuses
sbom/sbom-{nuget,npm,container}.cdx.json   # CycloneDX 1.5, offline and deterministic
artifacts/<name>/...           # artifacts copied exactly as verified against build metadata
```

- **Traceability:** every manifest artifact is cross-checked against `build-metadata.json` (name, kind, type, size, file count, SHA-256) and copied into the bundle; `provenance.json` repeats source/toolchain/lockfiles/SBOM/artifact digests; the manifest pins digests of build metadata, gate summary, dataset references, provenance, checksums and each SBOM; `checksums.sha256` covers every other bundle file. Manifest datasets mirror `dataset-references.json`.
- **SBOMs:** `generate-sbom.mjs` parses `dotnet list RadPlanStudio.slnx package --include-transitive --format json` for NuGet and `pnpm-lock.yaml` for npm, and emits a container SBOM whose root component is `radplan-server` with its purl version pinned to the recorded `sha256` image digest (`pkg:oci/radplan-server@sha256%3A…`), `radplan:imageDigest`/`radplan:baseImageDigest` properties and the NuGet inventory. It accepts `--kinds nuget,npm[,container]`; the container SBOM requires `--container-evidence` and fails closed without it or when it disagrees with the version. Components are sorted, serial numbers are content-derived and project paths/credentials are never copied. No external service is required.
- **Container binding:** `container-evidence.json` records the built image reference and immutable `sha256` digest, the resolved base image digest, the passed `/health/live` smoke test, commit and workflow run id/attempt. Assembly requires the container job to be recorded as `executed`, cross-checks version/commit/run id, the SBOM root purl and `radplan:imageDigest`, copies the evidence into the bundle and writes the same `container` block into both manifest and provenance; verification re-checks the evidence digest, SBOM, manifest and provenance binding.
- **Detached signatures:** `release-signing.mjs` signs the canonical descriptor `radplan-detached-signature-v1\n<type>\n<fileName>\n<bytes>\n<sha256>\n` with Ed25519; container signing signs `radplan-container-signature-v1\n<imageReference>\n<imageDigest>\n`. Records carry `algorithm`, `publicKeyId`, target metadata and base64 signature; verification resolves `<publicKeyId>.pub` from the trusted key store. `sign-file.mjs` and `container-signing-hook.mjs` expose the hooks as CLIs.
- **Signing configuration:** only injected secrets are used — `RADPLAN_RELEASE_SIGNING_KEY` (PEM content or path) and `RADPLAN_RELEASE_PUBLIC_KEY_ID`; optional `RADPLAN_RELEASE_PUBLIC_KEY` (PEM public key) lets the assemble job materialize the trusted key store for the self-check. Both signing inputs absent → explicit `signature.state: "unsigned"`, `releaseReady: false`, no signature files. Only one configured, invalid key material, or wrong key id → assembly fails closed. A signed manifest declares `releaseReady: true`; verification requires a trusted key store for signed candidates and rejects unsigned bundles when `--require-release-ready` is passed. `verify-release.mjs` also reads the trusted key directory from `RADPLAN_RELEASE_TRUSTED_KEYS` when `--trusted-keys` is omitted.
- **Verification:** `verifyRelease()` / `verify-release.mjs` checks manifest schema, detached signatures, checksum coverage and digests, artifact digests, provenance/SBOM/gate-summary/dataset-reference consistency, unlisted/stray files, tampered bytes and signature/trust failures with actionable reasons. Unsigned bundles can pass integrity verification (`verified: true`) but stay `releaseReady: false`; they cannot be activated.
- **Atomicity:** assembly stages the complete bundle in a sibling directory and renames it into place (preserving an existing output only on explicit `--overwrite`); any failure leaves no partial manifest or output directory.
- **Desktop pass-through:** target-OS packaging scripts and their signed artifact manifests are unchanged; the desktop directory (installer + signed manifest) enters the release bundle as a `desktop` artifact with platform `windows-x64`/`macos-arm64` and NuGet/npm SBOM references.

## Controlled deployment and promotion (T1.4.5)

[`docs/engineering/controlled-deployment.md`](../engineering/controlled-deployment.md) is the specification; `deployment/release/promote.mjs` implements it and `tools/ci/tests/promotion.test.mjs` tests it.

- **States:** `candidate → verified → approved → site_qualified → activated`; `rejected` is reachable from any pre-activation state; `rolled_back` is reachable only from `activated`. Both `rejected` and `rolled_back` are terminal.
- **Roles and separation:** builder (`init`), verifier (`verify`/`reject`), approver (`approve`/`reject`), site qualifier (`site-qualify`/`reject`) and operator (`activate`/`rollback`/`reject`). Required roles per stage and pairwise identity separation of duties are enforced when recording a transition and re-validated structurally by `validateLedger()` (e.g. an approver identity must differ from the builder and verifier identities).
- **Fail-closed preconditions:** `verify` requires a schema-valid release manifest whose raw-byte SHA-256 matches the promoted digest, a passing `verifyRelease()` with a trusted key store, and a signed `releaseReady=true` bundle — unsigned candidates can be registered but never reach `verified` or `activated`; `approve` requires verified state and an approval evidence reference; `site-qualify` requires approved state, a lowercase site slug (`^[a-z0-9][a-z0-9-]{1,63}$`) and a qualification evidence reference; `activate` re-checks the manifest digest and re-runs `verifyRelease()` with `--trusted-keys` before recording; `rollback` requires a reason and records an optional previous known-good version; skipped stages, stage repetition and pre-activation rejection ordering are rejected with the current state, allowed next states and missing precondition.
- **Ledger:** `promotion-record.json` in `--state-dir` (`schemaVersion: 1`, `promotionId: prom-<first16 of manifestSha256>`, release version/digest/signature state/releaseReady, `currentState`, `history[]`, `ledgerSha256`). Each history record carries `sequence`, `stage`, `fromState`, `actor {identity, role}`, ISO timestamp, `manifestSha256`, evidence, `previousRecordSha256` and `recordSha256`; digests are SHA-256 over canonical JSON. Validation rejects tampered records/ledgers, broken chains, invalid sequences/fromState, timestamp regression, skipped transitions, role/separation violations, malformed evidence and manifest mismatch; confirmation stages require a signed release-ready ledger.
- **Replay/tamper resistance:** `verify` and `activate` bind to the pinned manifest digest so a different bundle cannot be promoted under an existing record; artifacts/signatures/checksums are re-verified at activation, so post-verification tampering blocks activation.
- **Atomic writes:** temp file `<record>.<pid>.tmp` + rename; injected-fs interruption and rename-failure tests prove the previous record stays intact and temp files are cleaned.
- **CI permission boundary:** workflows never invoke `promote.mjs`, hold no promotion state/approval/activation credentials, use read-only permissions and are covered by a boundary test asserting absence of `promote.mjs`/`--state-dir`/`promotion-record.json`/write tokens/unexpected secrets.
- **Audit and rollback relationship:** the append-only hash-chained ledger is designed for F1.5/T1.5.3 audit ingestion (copy bytes/digests, recompute chain, map history to audit events); promotion `rollback` records the organisational decision while T1.2.5 updater rollback executes per-machine reversion to `previousKnownGood`. F5.5 owns real site acceptance and qualification evidence content.

### Internal test environment exemption (F1.6)

The controlled promotion flow above does not apply to the internal test environment delivered by
F1.6 (`deployment/testenv/`, `.github/workflows/deploy-testenv.yml`). The exemption is valid only
for that environment (single cloud VM, synthetic/de-identified data, never PHI) and is bounded by
structural constraints: the workflow holds no registry push or release credentials, never invokes
`deployment/release/promote.mjs`, deploys only to the single host named by the `TESTENV_*`
secrets, and is header-marked "internal test environment only". The exemption shape is pinned by
`tools/ci/tests/testenv-deploy.test.mjs`, and the promotion workflow boundary tests in
`tools/ci/tests/promotion.test.mjs` keep guarding the clinical channel. The decision is recorded
in the [F1.6 entry
review](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.6-internal-test-environment-deployment/entry-review.md)
and the threat model ([T-20](../security/threat-model.md)); see also the full exemption statement
in [controlled deployment](../engineering/controlled-deployment.md).

## Explicit placeholders and future jobs

Jobs whose sources do not exist yet are recorded as `not_available` with an explicit reason in `build-metadata.json`; they are never reported as executed:

| Job | State | Owner |
|---|---|---|
| `native` | `not_available` — no native engine sources yet | F3/F4 |
| `connectors` | `not_available` — directory placeholders only | F2.2/F2.3 |
| `clinical-regression` | `not_available` — gate registration and impact-map routing exist (T1.4.2); dataset governance/synthetic fixtures and registry validation are done by the executable `dataset-governance` gate (T1.4.4); clinical engines/approved golden datasets arrive with F2/F4 | F1.4, F2, F4 |
| `desktop-windows` / `desktop-macos` | `not_available` unless `package_desktop=true` and self-hosted release agents run | Release agents |

When a later feature adds a job, it registers the job in the workflow, adds its artifact entries and updates this table in the same change. A required job that is missing or failed fails the candidate; it is never silently skipped.

## Release gates not yet automated

- Windows Authenticode signing, macOS signing/notarization/stapling and fresh-VM install on self-hosted release agents.
- Production signing keys, HSM/KMS custody, container registry push and production OCI image signing.
- Production operator/approver credentials, approval UI/workflow service and durable/WORM storage or external anchoring of promotion ledgers. Promotion tooling and records are implemented in T1.4.5 (see [controlled deployment](../engineering/controlled-deployment.md)); dataset governance, registry index and synthetic fixtures are implemented in T1.4.4 (see [test dataset governance](../engineering/test-dataset-governance.md)); SBOMs, provenance, checksums, release manifest and detached signing hooks are implemented in T1.4.3 (see [release tooling](../../deployment/release/README.md)).
- Approved golden clinical datasets/tolerances (F2/F4), real site acceptance/periodic checks and qualification evidence content (F5.5), target-OS deployment/activation and independent penetration/supply-chain audit (F5.4).
- Branch-protection settings themselves: the required check names are documented above, but enabling them is repository administration owned by the repository owner.

## Tests and evidence

- `tools/ci/tests/build-metadata.test.mjs` — file/tree digest independent recomputation; creation-order/path independence; metadata schema/validation; invalid input rejection; CLI success and fail-closed paths; digest CLI; symlink rejection.
- `tools/ci/tests/gates.test.mjs` (15 tests) — impact-map validation and selection for docs, contracts, public API, workspace, native/connector, dataset fixtures, unknown-path fallback and `--all`; invalid map fail-closed; .NET/node/Vitest/audit parser fixtures; full gate run with generic + unavailable gates and input digests; malformed summary rejection; dataset-governance tamper failure; OpenAPI drift (mismatch and snapshot failure) leaves the schema restored; skip guard enforced vs local; unparseable test output fails; vulnerability blocking and malformed scanner failure; build failure diagnostics; CLI `select`.
- `tools/ci/tests/datasets.test.mjs` (7 tests) — deterministic fixture generation/check, independent digest oracle, manifest/index/immutability/eligibility negative paths and fail-closed CLI; see [test dataset governance](../engineering/test-dataset-governance.md).
- `tools/ci/tests/pipeline-config.test.mjs` (4 tests) — CI/release workflow job presence, shared gate-runner invocation, container evidence recording and digest-bound container SBOM generation, bundle self-check, gate-summary upload, triggers, read-only permissions, placeholder declarations, desktop job gating/secrets, Dockerfile multi-stage/non-root/secret-free invariants and smoke script assertions.
- `pnpm --filter @radplan/ci-tools test` runs all six tool test files (build metadata, gates, datasets, release, promotion, pipeline configuration) as part of `pnpm test` in CI.
- `tools/ci/tests/release.test.mjs` (12 tests) — deterministic SBOMs/validators, container image digest binding, detached/container signatures, signed and unsigned assembly, fail-closed assembly and verification tamper/traceability paths; see [release tooling](../../deployment/release/README.md).
- `tools/ci/tests/promotion.test.mjs` (10 tests) — promotion happy path and rollback with independent hash-chain recomputation, skipped stages/missing evidence, role/separation enforcement including rehashed bypass, unsigned/tampered/replayed bundle rejection, ledger tamper/chain/skip detection, terminal-state rules, atomic-write interruption, CLI flow and CI workflow boundary; see [controlled deployment](../engineering/controlled-deployment.md).
- Local verification (2026-12-31, after review fixes): tool tests pass (56 tests: 8 build metadata, 15 gates, 7 datasets, 12 release, 10 promotion, 4 pipeline configuration); `bash -n deployment/containers/smoke-test.sh` passes; web build and server publish tree digests match across two builds; the runtime stage started non-root and passed the `/health/live` smoke using the published host artifact; full `node tools/ci/gates.mjs run --all` passes with `RADPLAN_TEST_POSTGRES` configured (160 .NET tests, 139 workspace tests). A full `docker build` of the SDK build stage requires more Docker disk than this Linux workspace provides and is executed by CI (`ci.yml`/`release-candidate.yml` `container` jobs).
