# CI/CD, Quality Gates and Release Evidence

**Status:** Pipeline baseline implemented by T1.4.1 (2026-12-31, in review); gates, release artifacts, dataset governance and controlled promotion are extended by T1.4.2–T1.4.5.  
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
| [`.github/workflows/ci.yml`](../../.github/workflows/ci.yml) | Push to `main`, pull requests | Merge gate: .NET build/tests with PostgreSQL, Node/TS build/typecheck/tests, server container image build + smoke, reproducible build comparison. |
| [`.github/workflows/release-candidate.yml`](../../.github/workflows/release-candidate.yml) | Version tag `v*` or manual `workflow_dispatch` on `main` | Builds a release candidate, runs the same checks on Linux, optionally invokes signed desktop packaging on self-hosted release agents, and publishes `build-metadata.json` evidence. |

Both workflows use `permissions: contents: read`, cancel superseded CI runs and do not request write tokens or OIDC release credentials. Release-candidate artifacts and evidence are retained for 7 days; durable release archives belong to T1.4.3/T1.4.5.

### CI jobs (`.github/workflows/ci.yml`)

| Job | Runner | Checks |
|---|---|---|
| `dotnet` | `ubuntu-latest` + PostgreSQL 16 service | Restore, `dotnet build --no-restore -warnaserror`, `dotnet test --no-build` with `RADPLAN_TEST_POSTGRES`. |
| `node` | `ubuntu-latest` | `pnpm install --frozen-lockfile`, `pnpm build`, `pnpm typecheck`, `pnpm test` (contracts client, web, desktop, CI tooling — including every CI tool test in this repository). |
| `container` | `ubuntu-latest` | `docker build` of `deployment/containers/server/Dockerfile`; liveness smoke against `/health/live` through `deployment/containers/smoke-test.sh`. |
| `reproducibility` | `ubuntu-latest` | Builds the workspace twice and compares deterministic digests of `apps/web/dist`; publishes the server twice and compares deterministic digests of both publish trees. |

### Release-candidate jobs (`.github/workflows/release-candidate.yml`)

| Job | Runner | Behaviour |
|---|---|---|
| `candidate` | `ubuntu-latest` + PostgreSQL 16 service | Resolves the candidate version (input → tag without `v` → `0.0.0-sha.<short>`), runs Release build with warnings as errors, full .NET/Node tests, publishes `artifacts/server-publish` and copies `apps/web/dist` to `artifacts/web-dist`, records tool versions, uploads `candidate-artifacts`. |
| `container` | `ubuntu-latest` | Builds the server image and runs the liveness smoke. |
| `desktop-windows` | `[self-hosted, windows, release-agent]` | Runs only when manual dispatch sets `package_desktop=true`; invokes `deployment/desktop-installers/package-windows.ps1` with signing/secret inputs from repository secrets. The script fails closed when signing configuration is missing. Uploads `desktop-windows`. |
| `desktop-macos` | `[self-hosted, macos, release-agent]` | Same gating; invokes `package-macos.sh <version> arm64` and uploads `desktop-macos`. |
| `assemble` | `ubuntu-latest` | Runs when `candidate` succeeded (even if optional jobs failed/skipped). Downloads artifacts and writes `build-metadata.json` with per-job statuses, uploading it as `release-evidence`. |

Job results are mapped explicitly into build metadata: `success → executed`, `skipped → not_available` with a reason, `failure/cancelled → failed` with a reason. A skipped or unavailable job can never appear as a successful build.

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

Registry push and production OCI image signing require release credentials and are release gates; T1.4.3 attaches SBOM/checksum evidence and a signing hook.

## Explicit placeholders and future jobs

Jobs whose sources do not exist yet are recorded as `not_available` with an explicit reason in `build-metadata.json`; they are never reported as executed:

| Job | State | Owner |
|---|---|---|
| `native` | `not_available` — no native engine sources yet | F3/F4 |
| `connectors` | `not_available` — directory placeholders only | F2.2/F2.3 |
| `clinical-regression` | `not_available` — governance and suite wiring arrive with T1.4.2/T1.4.4; engines/datasets with F2/F4 | F1.4, F2, F4 |
| `desktop-windows` / `desktop-macos` | `not_available` unless `package_desktop=true` and self-hosted release agents run | Release agents |

When a later feature adds a job, it registers the job in the workflow, adds its artifact entries and updates this table in the same change. A required job that is missing or failed fails the candidate; it is never silently skipped.

## Release gates (not claimed by T1.4.1)

- Windows Authenticode signing, macOS signing/notarization/stapling and fresh-VM install on self-hosted release agents.
- Production signing keys, HSM/KMS custody, container registry push and production OCI image signing.
- Full gate catalog, skip guard, vulnerability scans and change-impact selection (T1.4.2); SBOM/provenance/checksum/release manifest and signing hooks (T1.4.3); dataset governance/synthetic fixtures (T1.4.4); controlled promotion and site qualification records (T1.4.5).
- Approved golden clinical datasets/tolerances (F2/F4), site acceptance/periodic checks (F5.5) and independent penetration/supply-chain audit (F5.4).

## Tests and evidence

- `tools/ci/tests/build-metadata.test.mjs` — file/tree digest independent recomputation; creation-order/path independence; metadata schema/validation; invalid input rejection; CLI success and fail-closed paths; digest CLI; symlink rejection.
- `tools/ci/tests/pipeline-config.test.mjs` — CI/release workflow job presence, triggers, read-only permissions, placeholder declarations, desktop job gating/secrets, Dockerfile multi-stage/non-root/secret-free invariants and smoke script assertions.
- `pnpm --filter @radplan/ci-tools test` runs both suites as part of `pnpm test` in CI.
- Local verification (2026-12-31): tool tests pass; `bash -n deployment/containers/smoke-test.sh` passes; web build and server publish tree digests match across two builds; the runtime stage started non-root and passed the `/health/live` smoke using the published host artifact. A full `docker build` of the SDK build stage requires more Docker disk than this Linux workspace provides and is executed by CI (`ci.yml` `container` job).
