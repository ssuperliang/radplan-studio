# Feature F1.6: Internal test environment deployment

**Status:** Deferred  
**Progress:** entry review accepted 2026-12-31; T1.6.1–T1.6.3 engineering deliverables merged on main (testenv compose/deploy script, GitHub Actions deployment pipeline, rollback hardening and documentation). Deferred 2026-12-31: no cloud host available for the test environment — the deploy workflow is dormant by design (green skip while `TESTENV_*` secrets are absent). Re-activates on host provisioning + secrets configuration; no code change required  
**Epic:** E1  
**Requirements:** TPS-FR-165,182,186 (engineering/infrastructure; no clinical requirement claims)  
**Architecture baseline:** v0.3, proposed  
**Entry review:** [entry-review.md](entry-review.md) (2026-12-31, accepted by @ssuperliang)

## Objective and scope

Give the engineering team an automated, repeatable deployment of the RadPlan Studio server to a
single cloud VM ("internal test environment") after every successful CI run on `main`:

- A docker compose stack (server container + PostgreSQL) driven entirely by an on-host `.env`
  file, with the deployed image reference parameterized so any built tag can be deployed.
- A deploy/rollback script (`deployment/testenv/deploy.sh`) that loads/transfers an image,
  brings the stack up, polls the server readiness endpoint and automatically falls back to the
  last known-good tag when the new deployment fails its health check.
- A GitHub Actions pipeline (`.github/workflows/deploy-testenv.yml`) triggered after CI succeeds
  on `main` (plus manual dispatch) that builds the image from the same CI-gated Dockerfile,
  transfers it over public SSH and runs the deploy script with health-check evidence in the job
  summary. Missing credentials cause a clear skip, never a red pipeline.
- Documentation: target-host initialization checklist, GitHub Secrets inventory, synthetic-data
  policy, rollback runbook and known limitations.

**Scope boundary (recorded in the entry review and the threat model, T-20):** this environment
holds only synthetic or de-identified data and never PHI. It is an explicit exemption from the
controlled clinical release pipeline ([controlled deployment](../../../../engineering/controlled-deployment.md)):
the candidate → verified → approved → site_qualified → activated state machine does **not** apply
to the internal test environment. The exemption is valid only because (a) no clinical release
authorization is required for internal test deployments and (b) the tooling and secrets here are
structurally incapable of serving as a clinical channel — the workflow holds no registry or
release credentials, never invokes `deployment/release/promote.mjs` transitions and deploys only
to the single host identified by `TESTENV_*` secrets.

## Deliverables and interfaces

- `deployment/testenv/docker-compose.yml`: server + PostgreSQL compose stack; ports, credentials
  and image reference injected via `.env`; health checks on both services; named volumes for
  PostgreSQL data and server artifacts.
- `deployment/testenv/deploy.sh`: idempotent deploy + automatic rollback script executable both
  from CI (over SSH) and by an operator on the host; atomic `current`/`previous` tag records
  (write-to-temp + rename) so an interrupted deployment cannot corrupt rollback state.
- `deployment/testenv/README.md`: one-time host initialization checklist, firewall/security-group
  guidance, SSH account least-privilege advice, Secrets/variables inventory, synthetic-data
  policy (T1.4.4 tooling references) and known limitations.
- `.github/workflows/deploy-testenv.yml`: `workflow_run` (CI on `main` succeeded) +
  `workflow_dispatch` triggers; guard job that skips with an explanatory summary when
  `TESTENV_*` secrets are absent; build → `docker save` → `scp` → SSH `deploy.sh` flow with
  timeouts, host-key policy and deployment evidence in `$GITHUB_STEP_SUMMARY`.
- `tools/ci/tests/testenv-deploy.test.mjs`: static and behavioural tests (compose parseability,
  workflow guard shape, deploy.sh rollback on health-check failure, atomic tag records).

No application code, API contract, OpenAPI surface or generated client changes. Existing
release-candidate tooling, `promote.mjs` and the CI workflows are untouched.

## Dependencies and risks

- Depends on F1.4 (Done): server Dockerfile, CI quality gates, container smoke test, release
  evidence tooling and the controlled deployment boundary test; on F1.3 (Done): PostgreSQL
  persistence, migrations (`Persistence:ApplyMigrationsOnStartup` with `Pooling=false`),
  health endpoints (`/health/live`, `/health/ready`) and Development-mode authentication
  validation; on T1.4.4 dataset governance for the synthetic-data vocabulary.
- Risks: PHI accidentally loaded into the test environment (mitigated by synthetic-only policy,
  no clinical data import path in the stack, documented in threat model T-20); SSH credential
  compromise (least-privilege host account, optional pinned `TESTENV_KNOWN_HOSTS`, secrets never
  printed); test automation drifting into a clinical channel (workflow header, guard job,
  threat-model constraint, promotion workflow boundary tests remain in force); rollback state
  corruption on interrupted deployments (atomic temp-file + rename records, tested).
- Release gates (not claimed here): cloud vendor account/VM procurement, public DNS/TLS for the
  test host, database seeding of larger synthetic datasets (clinical schema arrives with F2),
  monitoring/alerting on the test host, and any future clinical/site deployment automation.

## Feature entry review

Completed 2026-12-31 before implementation: see [entry-review.md](entry-review.md). Task order
T1.6.1 → T1.6.2 → T1.6.3.

## Tasks (3)

- [T1.6.1: Provision test environment compose and deploy script](T1.6.1-provision-testenv-compose-and-deploy-script.md)
- [T1.6.2: Build GitHub Actions test environment deploy pipeline](T1.6.2-build-github-actions-testenv-deploy-pipeline.md)
- [T1.6.3: Add test environment rollback hardening and documentation](T1.6.3-add-testenv-rollback-hardening-and-documentation.md)

## Feature acceptance and evidence

- Compose stack parses and boots locally with the parameterized image; server reaches
  `/health/ready` = Healthy against the stack's PostgreSQL with migrations applied on startup.
- Deploy script evidence: health-check failure against a new tag automatically redeploys the
  previous successful tag; `current`/`previous` records are written atomically (no partial or
  staging files after interruption); manual `--rollback` path restores the previous tag and
  re-records it as current.
- Workflow evidence: guard job skips deployment with a human-readable summary when secrets are
  missing; static tests pin the trigger/guard/timeout/host-key policy shape; CI test suite fully
  green.
- Traceability: TPS-FR-165/182/186 engineering requirements; threat model T-20; entry review
  exemption boundary; no clinical release-gate claims.

## Reviewer and approval

- Owner: TBD
- Engineering/clinical reviewers: TBD
- Approval record: TBD
