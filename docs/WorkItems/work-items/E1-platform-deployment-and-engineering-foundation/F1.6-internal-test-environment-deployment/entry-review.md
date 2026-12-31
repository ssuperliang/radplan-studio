# Feature Entry Review: F1.6 Internal test environment deployment

**Date:** 2026-12-31  
**Reviewer:** @ssuperliang (decisions recorded 2026-12-31)  
**Baseline reviewed:** commit `1d80819`; architecture v0.3 (proposed); F1.1–F1.4 Done, F1.5 tasks in Review; CI run evidence for `d966834`/`1d80819`; `deployment/containers/server/Dockerfile`, `.github/workflows/ci.yml`, `.github/workflows/release-candidate.yml`, `deployment/release/promote.mjs`

## Inputs reviewed

- Design docs / ADRs: [architecture v0.3](../../../../Software%20Architecture%20Design%20v0.3.md) §9 (deployment/operations), §10 (observability); [ADR-010](../../../../adr/ADR-010-validated-release-pipeline.md) (accepted, F1.4 release pipeline); [release pipeline](../../../../architecture/release-pipeline.md); [controlled deployment](../../../../engineering/controlled-deployment.md); [threat model](../../../../security/threat-model.md); [feature entry review](../../../../engineering/feature-entry-review.md); [test dataset governance](../../../../engineering/test-dataset-governance.md); [repository layout](../../../../engineering/repository-layout.md).
- Completed work / evidence: F1.4 (Dockerfile + smoke test, gates.mjs, dataset governance, signed release evidence, promotion state machine with CI workflow boundary test), F1.3 (PostgreSQL persistence/migrations, health endpoints, Development-mode authentication validator that refuses Production, secrets resolver), F1.5 (health/readiness gauges, structured logs). Deployment layout: `deployment/containers`, `deployment/release`, `deployment/on-prem` (placeholder).
- Feature and task files: [F1.6 feature](feature.md), T1.6.1–T1.6.3 task files; user-confirmed decisions (cloud VM + Docker, public SSH from GitHub-hosted runners, deploy on every green `main` merge, synthetic/de-identified data only, controlled five-step flow not applicable to this environment).

## Findings

- **Goal fit:** The feature is an engineering-infrastructure capability traceable to TPS-FR-165/182/186 (release/deployment engineering) and makes **no clinical requirement or release-gate claim**. The objective — an automatically refreshed internal test environment after every green `main` merge — is fully deliverable with existing building blocks: the CI-gated server Dockerfile produces deployable images, `/health/ready` (self + postgresql checks) is the health oracle, and the F1.3/F1.4 configuration/validation conventions (fail-closed options validation, no baked secrets) already constrain how the stack must be configured. No requirement text change is needed.
- **Design fit:** The repository has no registry (release candidates are Actions artifacts only) and clinical sites are served by the controlled promotion state machine (`deployment/release/promote.mjs`), which CI deliberately cannot invoke (enforced by a workflow boundary test). A single-VM docker compose target with `docker save`/`scp` transfer fits this model: images move as artifacts, never through a registry, so no new trust boundary into image distribution is introduced. Compose (not K8s) is correct for one VM and for a test-only environment; the `deployment/on-prem` placeholder stays reserved for qualified site deployments. The stack reuses the same Dockerfile and health endpoints; no architecture decision is superseded and no ADR is required — the only policy decision (controlled-flow exemption) is recorded here and in the threat model instead, because it changes no shipped architecture.
- **Controlled-deployment relationship (exemption boundary):** The five-step promotion flow (`candidate → verified → approved → site_qualified → activated`, ADR-010) exists to protect clinical releases. The internal test environment requires no clinical release authorization, so applying the state machine there would add ceremony without protecting anything. The exemption is bounded by hard constraints: (1) test environment holds synthetic/de-identified data only, never PHI; (2) the deploy workflow contains no clinical release credentials, no registry push, no signing keys and never calls `promote.mjs`; (3) it deploys only to the single host named by `TESTENV_*` secrets; (4) the workflow file is header-marked "internal test environment only" and static tests pin that shape; (5) the promotion workflow boundary tests in `tools/ci/tests/promotion.test.mjs` continue to guard the clinical channel. Images deployed by this pipeline are built from the same CI-gated Dockerfile but carry no release evidence and must never be presented as release candidates.
- **Dependencies and reuse:** Reused: server Dockerfile + smoke-test conventions (T1.4.1), health endpoints `/health/live` and `/health/ready` (F1.1), fail-closed options validators (F1.3), Development-mode authentication (explicitly Production-rejected, therefore acceptable only because the compose stack sets a non-production environment), `Persistence:ApplyMigrationsOnStartup` with `Pooling=false` (F1.3 validator contract), T1.4.4 dataset tooling vocabulary (`tools/ci/generate-clinical-fixtures.mjs`, `datasets.mjs`) for the synthetic-data policy. Prerequisites F1.1–F1.4 are Done; F1.5 work in Review does not block this feature. No dependency outside E1.
- **Interface impact:** None. No API, OpenAPI, client or module-boundary changes; only new files under `deployment/testenv/`, one new workflow file and one new CI test file. Repository layout doc gains a `deployment/testenv` entry.
- **Safety, security and clinical controls:** PHI is excluded by policy and by absence: the stack has no import path for clinical data, PostgreSQL contains only migration-created platform schema, and the README/entry review record the synthetic-only rule (threat model T-20). SSH credentials are least-privilege (dedicated host account scoped to the compose directory and docker), the workflow supports pinning `known_hosts` (`TESTENV_KNOWN_HOSTS`) and otherwise performs a logged trust-on-first-use keyscan — a documented, deliberate trade-off for an ephemeral test host. Secrets never appear in logs or job summaries. The deploy script's health gate prevents a broken image from becoming the running version: on failure it automatically redeploys the last recorded-good tag; tag records use temp-file + rename so an interrupted run cannot corrupt rollback state. The server never runs with `Authentication:Mode=Development` in a Production environment — the compose stack sets a non-production environment, and the F1.3 validator remains the backstop.
- **Testability and evidence:** Automatable: static workflow/compose/script assertions plus behavioural bash tests that source `deploy.sh` with stubbed compose/health functions to prove (a) failed health checks trigger redeployment of the previous tag, (b) success records `current`/`previous` tags, (c) state writes are atomic (no staging residue), and (d) `docker compose config` parses the stack with required variables present (dynamic skip where Docker is unavailable). Evidence that remains a release gate: actual cloud VM procurement, live end-to-end deployment over public SSH, DNS/TLS for external tester access and larger synthetic dataset seeding (clinical schema arrives with F2).
- **Documentation and tracking:** New `deployment/testenv/` README; `docs/engineering/repository-layout.md` gains the testenv entry; threat model gains T-20 with the exemption boundary; `docs/WorkItems/README.md`, `STATUS.csv` and `STATUS.md` updated for the new feature/tasks. No architecture doc changes; `controlled-deployment.md` is referenced (not modified) as the boundary the exemption applies to.

## Confirmed decisions

| Topic | Decision |
|---|---|
| Target environment | One cloud VM (vendor pending procurement) running Docker Engine + compose plugin; engineering implementation assumes any SSH-reachable Linux host. Public SSH from GitHub-hosted runners; credentials exclusively in GitHub Secrets. |
| Trigger model | `workflow_run` on CI success for `main` plus `workflow_dispatch`; no direct `push:` trigger so the pipeline never races CI and always deploys a CI-verified commit. Missing `TESTENV_*` secrets cause an explicit, green skip with an explanatory job summary. |
| Delivery | No registry. Build image on the runner from the CI-gated Dockerfile, `docker save | gzip`, `scp` to the host, run `deployment/testenv/deploy.sh` there. |
| Health gate and rollback | `deploy.sh` polls `/health/ready` for `Healthy`; on timeout it automatically redeploys the previous successful tag and exits non-zero. Tag history is two atomic files (`current-tag`, `previous-tag`) written via temp file + rename. |
| Data policy | Synthetic/de-identified data only; PHI is prohibited. Seeding of larger synthetic sets reuses the T1.4.4 tooling vocabulary; clinical schema/data arrive with F2 and are out of scope. |
| Controlled-flow exemption | The promotion state machine does not apply to this environment; the exemption is bounded by the constraints in the "Controlled-deployment relationship" finding and recorded in the threat model (T-20). |
| Task order | T1.6.1 (compose + deploy script) → T1.6.2 (GitHub Actions pipeline) → T1.6.3 (rollback hardening + documentation). |

## Decisions

- [ ] No change
- [ ] Design change — none; compose/single-VM/SSH model fits the existing architecture and introduces no new shipped interface. No ADR needed; the controlled-flow exemption is a policy boundary recorded in this review and `docs/security/threat-model.md` (T-20).
- [ ] Requirement change — none. Engineering traceability refined: F1.6 → TPS-FR-165, 182, 186. No clinical requirement is claimed.
- [x] Task/scope change — feature added to E1 as F1.6 with three tasks (T1.6.1–T1.6.3) created from the task template; F1.4 stays Done and F1.5 keeps its observability scope (deployment is not folded into F1.5). Tracker files updated with exact counts.
- [ ] Deferral / blocker — none. Cloud vendor/VM procurement is a user-side prerequisite tracked in the feature release gates; all engineering deliverables are completed without it.

## Resulting edits

- `feature.md` added with In progress status; `entry-review.md` (this file) linked from it; T1.6.1–T1.6.3 task files created.
- New implementation files: `deployment/testenv/docker-compose.yml`, `deployment/testenv/.env.example`, `deployment/testenv/deploy.sh`, `deployment/testenv/README.md`, `.github/workflows/deploy-testenv.yml`, `tools/ci/tests/testenv-deploy.test.mjs`.
- Tracker/security docs: `docs/WorkItems/STATUS.csv`, `docs/WorkItems/STATUS.md`, `docs/WorkItems/README.md` (counts 5 epics / 26 features / 133 tasks), `docs/security/threat-model.md` (T-20), `docs/engineering/repository-layout.md`.

## Follow-ups and release gates

- Cloud vendor account, VM provisioning, public IP/DNS and security-group configuration (user procurement; engineering ready for any SSH-reachable Linux host).
- Live end-to-end deployment evidence over public SSH once the host exists; rotation schedule for `TESTENV_SSH_KEY`.
- Optional TLS termination / reverse proxy on the test host if it is exposed beyond the operator tunnel.
- Larger synthetic dataset seeding once F2 delivers the clinical schema; monitoring/alerting for the test host (may reuse F1.5 observability samples).
- Any future clinical/site deployment automation remains owned by the controlled promotion pipeline (ADR-010) and later epics; this feature's tooling must not be repurposed for it.

## Implementation sequence

1. **T1.6.1** — `deployment/testenv/docker-compose.yml` (server + PostgreSQL, `.env`-injected configuration, health checks, named volumes), `deploy.sh` (load/transfer image → compose up → health poll → automatic rollback) and `.env.example`.
2. **T1.6.2** — `.github/workflows/deploy-testenv.yml`: guard job, build/save/scp/ssh flow with timeouts and host-key policy, job-summary evidence, failure rollback guidance.
3. **T1.6.3** — rollback hardening validation, README (host initialization, secrets inventory, limitations), threat model T-20, tracker/layout updates, `tools/ci/tests/testenv-deploy.test.mjs`.
