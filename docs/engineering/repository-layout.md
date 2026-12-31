# Repository layout

**Status:** Baseline — established by [T1.1.1](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.1-monorepo-and-modular-backend/T1.1.1-create-monorepo-solution-layout.md) (2026-12-30).  
**Source of truth:** this page describes the actual repository layout; the target product architecture is in [Software Architecture Design v0.3](../Software%20Architecture%20Design%20v0.3.md) §12.

## Top-level areas

```text
apps/web/                 React + TypeScript client, shared browser/desktop shell (T1.2.1)
apps/desktop/             Windows/macOS desktop host and installer packaging (T1.2.2)
apps/server/              ASP.NET Core modular-monolith host (T1.1.2)
apps/compute-worker/      Isolated CPU/GPU compute worker host (T4.2.1)
src/BuildingBlocks/       Cross-cutting technical building blocks
src/BuildingBlocks/       Cross-cutting platform building blocks (RadPlan.Capabilities)
src/Contracts/            Shared contracts: RadPlan.Contracts (.NET), openapi/ (versioned
                          OpenAPI snapshots), RadPlan.Contracts.Client (generated TypeScript client)
src/Modules/              Clinical and platform modules (patient, imaging, structures, planning,
                          dose, approval, interoperability, workspace)
src/Infrastructure/       Persistence, event/outbox and infrastructure adapters
native/                   C++/CUDA numerical engines:
  geometry/ imaging/ registration/ optimization/ dose/
connectors/               Source and target adapters:
  dicom-folder/ dimse/ dicomweb/ custom-api/
tests/                    Test suites:
  unit/ integration/ contract/ clinical-regression/ performance/ security/ recovery/ end-to-end/
deployment/               containers/ testenv/ observability/ operations/ release/ desktop-installers/ on-prem/
docs/                     Requirements, architecture, work items, engineering docs;
  architecture/ adr/ requirements/ risk-controls/ verification/ engineering/
tools/                    Repository automation and developer tooling
```

Directories that belong to later work items contain only a `.gitkeep` placeholder until their work item lands. Do not infer progress from directory existence — progress is tracked in [STATUS.csv](../WorkItems/STATUS.csv).

## Toolchain and configuration

| Concern | File | Notes |
|---|---|---|
| .NET SDK selection | `global.json` | Pins the 10.0.1xx feature band; `rollForward: latestFeature` accepts any 10.0.1xx–10.0.9xx SDK. Current build agent: 10.0.405. |
| .NET build defaults | `Directory.Build.props` | `LangVersion=latest`, nullable + implicit usings on, warnings as errors, deterministic builds. |
| .NET solution | `RadPlanStudio.slnx` | .NET 10 XML solution. Projects are added under solution folders matching the repository areas (`/src/…`, later `/apps/…`, `/tests/…`). |
| JavaScript workspace | `pnpm-workspace.yaml`, `package.json`, `pnpm-lock.yaml` | pnpm 12 workspace: `@radplan/contracts-client` (T1.1.4), `@radplan/web` (shared React shell, T1.2.1), `@radplan/desktop` (Tauri host prototype, T1.2.2) and `@radplan/ci-tools` (CI/release tooling, T1.4.1). `onlyBuiltDependencies` explicitly approves esbuild. Root scripts fan out with `pnpm -r --if-present <script>`. |
| Editor + ignore rules | `.editorconfig`, `.gitignore` | UTF-8/LF, 4-space C#, 2-space YAML/JSON, build/node/IDE output ignored. |
| Code ownership | `.github/CODEOWNERS` | Every path maps to an owner; enable "Require review from Code Owners" in branch protection to enforce. |

Target framework for new .NET projects: `net10.0` (set per project; `Directory.Build.props` carries shared quality settings).

## Build from a clean checkout

Prerequisites: .NET SDK 10.0.1xx or later; Node.js 22+ and pnpm 12 for the client workspace.

```bash
# .NET solution
dotnet build RadPlanStudio.slnx -c Release

# JavaScript workspace (contracts client + apps/web React shell)
pnpm install --frozen-lockfile
pnpm build
pnpm test

# Contract generation workflow (details in docs/architecture/api-contract-conventions.md)
RADPLAN_UPDATE_OPENAPI_SNAPSHOT=1 dotnet test tests/contract/RadPlan.Server.ContractTests/RadPlan.Server.ContractTests.csproj -c Release
pnpm --filter @radplan/contracts-client generate
```

## Current contents

- .NET projects:
  - `src/Contracts/RadPlan.Contracts/RadPlan.Contracts.csproj` — shared `net10.0` contracts (module markers, `RadPlanErrorCodes`, `ProblemDocument`, `PageRequest`/`PageResponse<T>`), no business logic.
  - `src/Modules/<Name>/RadPlan.Modules.<Name>.Contracts` + `RadPlan.Modules.<Name>` — eight module pairs (Patient, Imaging, Structures, Planning, Dose, Approval, Interoperability, Workspace). Each `*.Contracts` project is the public boundary; implementations are referenced only by composition roots. Boundary rules and the dependency matrix: [docs/architecture/module-boundaries.md](../architecture/module-boundaries.md) (T1.1.3).
  - `apps/server/RadPlan.Server.csproj` — ASP.NET Core host with `/health/live`, `/health/ready`, `/api/v1/capabilities` (T1.1.5), `/api/v1/system/schema` (T1.3.1, permission-gated from T1.3.4), `/api/v1/session` (T1.3.3, `Security/SessionEndpoint.cs`), artifact access/download (T1.3.5, `Artifacts/ArtifactEndpoints.cs`), no-store API cache policy, validated options, ProblemDetails error responses, Serilog structured logging with PHI/secret redaction and trace correlation (T1.5.1, `Logging/`) and OpenTelemetry traces/metrics with first-party operation spans/instruments and opt-in OTLP export (T1.5.2, `Telemetry/`), audit read endpoints `/api/v1/audit/events` and `/api/v1/audit/verify` with audit-read self-recording (T1.5.3, `Audit/`), the Prometheus `/metrics` scrape endpoint and the admin-gated `/api/v1/diagnostics/operations` snapshot with readiness gauges (T1.5.4, `Diagnostics/`); authenticated by default except bootstrap endpoints. See [apps/server/README.md](../../apps/server/README.md) and [docs/architecture/observability.md](../architecture/observability.md).
  - `src/BuildingBlocks/RadPlan.Audit/RadPlan.Audit.csproj` — tamper-evident clinical audit trail (T1.5.3): `AuditTrail` (append-only hash-chained events over canonical-JSON SHA-256, serialized by a database advisory lock; verification naming the first broken sequence; paged reads with opaque cursors), `AuditChain`/`CanonicalJson` (documented digest algorithm) and `AuditTrailOptions` (fail-closed validation, retention configuration); events carry opaque stable IDs only — no PHI. See [clinical audit](../architecture/clinical-audit.md).
  - `src/BuildingBlocks/RadPlan.Capabilities/RadPlan.Capabilities.csproj` — site capability registry (configuration model, startup validation, evaluation against licences/commissioning/regional authorization) and the reusable `RequireCapability` endpoint filter (T1.1.5).
  - `src/BuildingBlocks/RadPlan.Persistence/RadPlan.Persistence.csproj` — EF Core/Npgsql persistence foundation: platform and module schemas, migrations, `DatabaseSchemaService` (apply/rollback/compatibility) and `postgresql` readiness check (T1.3.1). See [persistence](../architecture/persistence.md).
  - `src/BuildingBlocks/RadPlan.Artifacts/RadPlan.Artifacts.csproj` — immutable content-addressed artifact store: filesystem and S3-compatible backends, staged publication, checksum verification, quarantine and metadata repository (T1.3.2). See [artifacts](../architecture/artifacts.md).
  - `src/BuildingBlocks/RadPlan.Security/RadPlan.Security.csproj` — OIDC/JWT bearer authentication with guarded development signing-key mode, JIT user provisioning (`platform.users`/`platform.user_roles`), current-user accessor and problem-details auth challenges (T1.3.3); role/permission catalog, `IClinicalAuthorization` scoped-grant evaluation and the `RequirePermission` endpoint filter (T1.3.4); secret resolver/redaction, AES-256-GCM field encryption with rotation, certificate loading/expiry checks, short-lived artifact access tokens and no-store cache middleware (T1.3.5). See [security](../architecture/security.md), [authorization](../architecture/authorization.md), [secrets and encryption](../architecture/secrets-and-encryption.md) and the [threat model](../security/threat-model.md).
  - `tests/integration/RadPlan.Server.Tests/RadPlan.Server.Tests.csproj` — host integration tests (`WebApplicationFactory<Program>`) and capability-gate pipeline tests (TestServer).
  - `tests/unit/RadPlan.Architecture.Tests/RadPlan.Architecture.Tests.csproj` — module boundary enforcement over `.csproj` and compiled assembly references.
  - `tests/unit/RadPlan.Contracts.Tests/RadPlan.Contracts.Tests.csproj` — error-code and pagination primitive tests.
  - `tests/unit/RadPlan.Capabilities.Tests/RadPlan.Capabilities.Tests.csproj` — capability registry evaluation, catalog integrity and configuration-validation tests.
  - `tests/contract/RadPlan.Server.ContractTests/RadPlan.Server.ContractTests.csproj` — server OpenAPI document vs committed snapshot, plus live problem/health payload conformance.
  - `tests/integration/RadPlan.Persistence.Tests/RadPlan.Persistence.Tests.csproj` — PostgreSQL schema apply/rollback/compatibility tests (run when `RADPLAN_TEST_POSTGRES` is set; CI provides a PostgreSQL service).
  - `tests/integration/RadPlan.Artifacts.Tests/RadPlan.Artifacts.Tests.csproj` — artifact store tests (filesystem, S3 fake client, metadata with PostgreSQL when configured).
  - `tests/integration/RadPlan.Server.Tests/Audit/` — audit trail integration tests (append/verify, tamper matrix, concurrency, append-only trigger, permission enforcement, audit-read self-recording; PostgreSQL when `RADPLAN_TEST_POSTGRES` is set).
  - `tests/integration/RadPlan.Security.Tests/RadPlan.Security.Tests.csproj` — authentication options validation, JwtBearer registration, user-provisioning, role/scope authorization, secret resolution, field encryption/rotation, certificate checks and artifact access token tests (PostgreSQL when `RADPLAN_TEST_POSTGRES` is set).
- Contract artifacts: `src/Contracts/openapi/radplan-api-v1.json` (server-generated OpenAPI v1 snapshot) and `src/Contracts/RadPlan.Contracts.Client` (`@radplan/contracts-client`: generated `src/schema.d.ts`, `createRadPlanClient`, `toProblemError`, capability and permission gates, vitest suite); shared security contract values in `src/Contracts/RadPlan.Contracts/Security` (`RadPlanRoleKeys`, `PermissionKeys`, `AuthorizationScopeTypes`).
- Frontend app packages: `apps/web` (`@radplan/web`, T1.2.1) — React 19 + TypeScript + Vite shell with task routes, persistent safety context, keyboard/accessibility, en/zh-CN localization, fail-closed capability panel, first-run connection wizard/diagnostics, client/server compatibility gate, permission gate/session access panel (`src/auth/PermissionContext.tsx`, `src/components/SessionAccessPanel.tsx`, T1.3.4) and 38 component/unit tests. See [docs/architecture/client-shell.md](../architecture/client-shell.md) and [docs/architecture/connection-setup.md](../architecture/connection-setup.md).
- Desktop host: `apps/desktop` (`@radplan/desktop`, T1.2.2) — Tauri 2 connected-client prototype loading the same web `dist/`, least-privilege CSP/IPC, host-contract/packaging tests, updater controller tests and a cargo manifest check. Target-OS qualification and fallback decision are in [ADR-023](../adr/ADR-023-desktop-host-prototype.md).
- CI and release tooling: `tools/ci` (`@radplan/ci-tools`, T1.4.1/T1.4.2/T1.4.4/T1.4.5) — `build-metadata.mjs` (validated build metadata: source/workflow/toolchain/lockfile/artifact/job digests), `gates.mjs` (required gate catalog, change-impact selection, skip guard, vulnerability scans, dataset governance and `gate-summary.json`), `datasets.mjs` (clinical dataset manifest/index validator and release references), `generate-clinical-fixtures.mjs` (deterministic synthetic fixture generator with `--check`) and `digest.mjs` (file or deterministic tree SHA-256), with node:test suites for tooling, gates, datasets, release, promotion, pipeline configuration, backup/restore and testenv deployment; `tests/test-impact-map.json` (path-to-suite selection map); `tests/clinical-regression/` (governed synthetic PHI-free fixtures, manifests and `dataset-index.json`, see [test dataset governance](test-dataset-governance.md)); `.github/workflows/ci.yml` (merge gates, container image, reproducibility), `.github/workflows/release-candidate.yml` (tag/manual candidate build, optional desktop packaging on self-hosted release agents, metadata, gate-summary and dataset-reference evidence) and `.github/workflows/deploy-testenv.yml` (internal test environment deployment, F1.6). See [release pipeline](../architecture/release-pipeline.md) and [controlled deployment](controlled-deployment.md).
- Installer packaging: `deployment/desktop-installers` (T1.2.3) — Windows NSIS/macOS DMG packaging scripts with fail-closed signing/notarization checks and release artifact manifests; see its [README](../../deployment/desktop-installers/README.md).
- Operational monitoring samples: `deployment/observability` (T1.5.4) — Prometheus scrape config and alert rules (`prometheus/prometheus.yml`, `prometheus/rules-radplan.yml`) and Grafana dashboard provisioning (`grafana/radplan-operations.json`, `grafana/datasource.yml`) referencing only the documented instrument catalog, with explicit `not_available` placeholders for queue/GPU/DICOM sources (F4.2/F2.2); validated by `tools/ci/tests/observability.test.mjs`; see [observability](../architecture/observability.md).
- Backup/restore operations: `deployment/operations` (T1.5.5) — `backup-bundle.mjs` (versioned `schemaVersion: 1` manifest over split application/audit PostgreSQL dumps, per-file artifact snapshot digests, secret-reference-only configuration and pending safe-reactivation gate; fails closed on missing audit coverage or secret material) and `verify-restore.mjs` (member/artifact size + SHA-256 verification, missing/extra/tampered detection, manifest digest re-computation, explicit confirmation recording operator/timestamp); `backup-manifest-contract.mjs`/`operations-io.mjs` hold the contract and atomic-write helpers; verified by `tools/ci/tests/backup-restore.test.mjs`; see the [backup/restore runbook](operations-backup-restore.md).
- Container deployment: `deployment/containers` (T1.4.1) — `server/Dockerfile` (multi-stage, non-root `app` user, port 8080, no baked secrets) and `smoke-test.sh` (liveness probe); see its [README](../../deployment/containers/README.md).
- Internal test environment: `deployment/testenv` (F1.6, T1.6.1–T1.6.3) — `docker-compose.yml` (server + PostgreSQL stack, `.env`-injected configuration, compose-internal PostgreSQL, fail-closed required variables), `.env.example`, `deploy.sh` (health-gated deploy polling `/health/ready`, atomic `current-tag`/`previous-tag` records, automatic rollback) and README (host initialization, `TESTENV_*` secrets inventory, synthetic-data-only policy); deployed by `.github/workflows/deploy-testenv.yml` (CI-success `workflow_run` + manual dispatch, guard job with green skip on missing secrets, no registry, never a clinical release channel — threat model T-20); validated by `tools/ci/tests/testenv-deploy.test.mjs`.
- Release evidence tooling: `deployment/release` (T1.4.3/T1.4.5) — `generate-sbom.mjs` (offline deterministic CycloneDX SBOMs for NuGet/npm/container, container bound to the recorded image digest), `container-evidence.mjs` (container image/base digests + smoke-test evidence), `assemble-release.mjs` (atomic release bundle: manifest, provenance, checksums, SBOMs, container evidence, artifacts, optional Ed25519 signatures), `verify-release.mjs` (integrity/signature/traceability/container-binding verifier), `sign-file.mjs` and `container-signing-hook.mjs` (detached signing hooks), `promote.mjs` (controlled promotion state machine, separation of duties, hash-chained `promotion-record.json` and rollback), `release-contracts.mjs`/`release-signing.mjs`; see its [README](../../deployment/release/README.md) and [controlled deployment](controlled-deployment.md).
- Upgrade operations: `apps/desktop/updater/update-controller.mjs` + `scripts/upgrade.mjs` (T1.2.5) — staged versioned installs, atomic activation, rollback, repair, interrupted-operation recovery and data preservation; see [versioning and upgrades](../architecture/versioning-and-upgrades.md).
- Native code, connectors and `deployment/on-prem`: directories only (placeholder).

## Adding a new area or project

1. Add the directory under the correct top-level area (do not create new roots without an architecture decision).
2. For .NET: create the project, add it to `RadPlanStudio.slnx` under the matching solution folder.
3. For client packages: add `package.json` under the package directory; the workspace glob in `pnpm-workspace.yaml` picks it up.
4. Update `.github/CODEOWNERS` so the new path has an explicit owner.
5. Update this document and the related work item documents in the same commit.
