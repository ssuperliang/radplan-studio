# Epic E1 Exit Review: Platform, Deployment and Engineering Foundation

**Date:** 2026-12-31
**Owner/Reviewer:** @ssuperliang
**Baseline reviewed:** `main` @ `c3eb9be`; architecture v0.3 (ADR-009, ADR-010 accepted; ADR-023 qualified for prototyping)
**Conclusion:** **E1 Done** — F1.1–F1.5 Done, F1.6 Deferred with accepted rationale and reactivation trigger; epic acceptance criteria met per the 2026-12-31 revision recorded in [epic.md](epic.md).

## 1. Feature status and evidence index

| Feature | Status | Scope delivered | Evidence |
|---|---|---|---|
| [F1.1 Monorepo and modular backend](F1.1-monorepo-and-modular-backend/feature.md) | Done (2026-12-31) | T1.1.1–T1.1.5: monorepo layout, ASP.NET Core host, module boundaries, contract generation, capability registry | Feature/task records; [repository layout](../../../engineering/repository-layout.md), [module boundaries](../../../architecture/module-boundaries.md), [API contract conventions](../../../architecture/api-contract-conventions.md) |
| [F1.2 Cross-platform client and one-click install](F1.2-cross-platform-client-and-one-click-install/feature.md) | Done (2026-12-31) | T1.2.1–T1.2.5: shared React shell, Tauri desktop host prototype ([ADR-023](../../../adr/ADR-023-desktop-host-prototype.md)), signed installer packaging, first-run connection wizard, upgrade/rollback/repair | Feature/task records; [client shell](../../../architecture/client-shell.md), [versioning and upgrades](../../../architecture/versioning-and-upgrades.md) |
| [F1.3 Persistence, identity and security](F1.3-persistence-identity-and-security/feature.md) | Done (2026-12-31) | T1.3.1–T1.3.5: PostgreSQL persistence and migrations, immutable artifact store, enterprise authentication, contextual authorization, secrets/encryption and threat model baseline | Feature/task records; review fixes merged in PR #135; [threat model](../../../security/threat-model.md) baseline (T-01–T-16) |
| [F1.4 CI/CD, quality and release evidence](F1.4-ci-cd-quality-and-release-evidence/feature.md) | Done (2026-12-31) | T1.4.1–T1.4.5: CI/release-candidate pipelines, required gates and change-impact selection, dataset governance, digest-bound signed release evidence, controlled promotion state machine ([ADR-010](../../../adr/ADR-010-validated-release-pipeline.md)) | Feature/task records; real CI runs [52905744456](https://github.com/ssuperliang/radplan-studio/actions/runs/52905744456) and [52906023903](https://github.com/ssuperliang/radplan-studio/actions/runs/52906023903); local verification 2026-12-31 (56/56 tool tests, 160 .NET tests with PostgreSQL, 139 workspace tests); [release pipeline](../../../architecture/release-pipeline.md), [controlled deployment](../../../engineering/controlled-deployment.md) |
| [F1.5 Observability, audit and operations](F1.5-observability-audit-and-operations/feature.md) | Done (accepted at this exit review, 2026-12-31) | T1.5.1–T1.5.5: structured logs, metrics/tracing, tamper-evident clinical audit, operational dashboards, backup/restore drills ([ADR-009](../../../adr/ADR-009-structured-logs-and-clinical-audit.md)) | Feature/task records; review findings addressed in PR #136 (audit atomicity, verify locking, backup tooling); threat model T-17/T-18/T-19; [observability](../../../architecture/observability.md), [clinical audit](../../../architecture/clinical-audit.md), [backup/restore runbook](../../../engineering/operations-backup-restore.md) |
| [F1.6 Internal test environment deployment](F1.6-internal-test-environment-deployment/feature.md) | **Deferred** (2026-12-31) | T1.6.1–T1.6.3 engineering deliverables merged on `main` via PR #137: testenv compose stack + deploy script, GitHub Actions deployment pipeline, rollback hardening, documentation, 91/91 tool tests green | [Entry review](F1.6-internal-test-environment-deployment/entry-review.md) (accepted 2026-12-31); threat model [T-20](../../../security/threat-model.md); exemption statements in [controlled deployment](../../../engineering/controlled-deployment.md), [release pipeline](../../../architecture/release-pipeline.md) and [ADR-010](../../../adr/ADR-010-validated-release-pipeline.md) |

**F1.6 deferral rationale and reactivation trigger.** Deferred 2026-12-31: no cloud host is
available for the internal test environment. All engineering deliverables are complete and merged;
the deploy workflow is dormant by design (green skip with an explanatory summary while `TESTENV_*`
secrets are absent). The controlled promotion state machine does not apply to this environment —
the exemption is recorded twice (the F1.6 entry review and threat model T-20) and is bounded by
structural constraints: no registry or release credentials, no `promote.mjs` invocation, single
`TESTENV_*` host, workflow header marking, and static tests pinning that shape.
**Reactivation trigger:** cloud-host provisioning plus `TESTENV_*` secrets configuration; no code
change is required. This satisfies the revised epic acceptance criterion "Done, or Deferred with
accepted rationale and reactivation trigger".

**Carried items into later epics / release gates.**

- **T-19 (audit-chain external trust anchor):** pending release gate. `AuditTrail.VerifyAsync`
  proves internal chain consistency only; external head-digest anchoring (WORM/external store +
  divergence alerting) is tracked in the threat model release gates.
- **T-20 (test environment operations):** live VM hardening review, SSH key rotation schedule,
  security-group audit and DNS/TLS policy remain owner/operator responsibilities once the host is
  provisioned; larger synthetic dataset seeding awaits the F2 clinical schema.
- The remaining release gates recorded in the [threat model](../../../security/threat-model.md)
  (real IdP interoperability, HSM/KMS custody, production TLS, S3 qualification, penetration test,
  DR drills) and per-feature records are unchanged and remain outside E1 scope.

## 2. CI run and merge references

| Reference | What it proves |
|---|---|
| [CI run 52905744456](https://github.com/ssuperliang/radplan-studio/actions/runs/52905744456) | `ci.yml` green on `d966834` (full gate catalog, container image build + smoke, reproducibility) |
| [CI run 52906023903](https://github.com/ssuperliang/radplan-studio/actions/runs/52906023903) | `release-candidate.yml` succeeded end to end on `d966834`: digest-bound container evidence, unsigned bundle with `releaseReady: false`, `verify-release.mjs` self-check passed |
| PR #134 | Implementation/review-fix merge on `main` referenced in the E1 evidence pack |
| PR #135 | F1.3 review fixes (`e67a6a7`) |
| PR #136 | F1.5 review findings addressed (audit atomicity, verify locking, backup tooling, `1d80819`) |
| PR #137 | F1.6 internal test environment deployment merged (`1941828`); deferral recorded at `c3eb9be` |

## 3. Risk traceability conclusion

The threat model maps controls to automated tests for T-01 through T-20: T-01–T-18 are covered by
CI-executed suites (authentication/authorization, artifacts, secrets/encryption, persistence,
audit, backup/restore); T-19 is a documented trust boundary whose mitigation is a tracked release
gate; T-20 is a documented exemption boundary whose shape is locked by
`tools/ci/tests/testenv-deploy.test.mjs` with the clinical promotion boundary still guarded by
`tools/ci/tests/promotion.test.mjs`. Epic acceptance item "no outstanding critical patient safety
or data integrity defect" is met: no critical defect is open against E1 scope, and the residual
risks above are explicitly recorded as release gates rather than silent gaps.

## 4. Exit review record

- **Architecture review** (E1 close-out architecture review): accepted 2026-12-31. Findings landed
  as document changes in this review set: ADR index corrections (SAD §13/§23), the internal test
  environment exemption statements (controlled deployment, release pipeline, ADR-010), the
  threat-model scope statement (F1.3 + F1.5 + F1.6) and the T-19/T-20 wording fixes.
- **Acceptance-evidence review**: accepted 2026-12-31. Feature statuses and the evidence index in
  §1 were checked against the feature/task records and the CI run references in §2.
- **QA report:** the Go/No-Go conditions B1–B3 are closed by the same change set that lands this
  exit review; the epic approval below is conditional on that closure.

## 5. Conclusion

**E1 is Done** as of 2026-12-31: F1.1–F1.5 Done, F1.6 Deferred with accepted rationale and
reactivation trigger, risk traceability complete with recorded residual gates, and the epic
acceptance criteria (as revised 2026-12-31) satisfied. Epic owner approval is recorded in
[epic.md](epic.md) ("Reviewer and approval").
