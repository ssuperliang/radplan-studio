# Feature F1.5: Observability, audit and operations

**Status:** Done  
**Progress:** T1.5.1–T1.5.5 Done — entry review accepted 2026-12-31 (ADR-009 accepted); feature review completed in two rounds with findings closed by PR #136 (`1d80819`: audit atomicity, verify locking, backup tooling hardening); accepted per the Epic E1 exit review (architecture review + QA evidence audit)
**Epic:** E1  
**Requirements:** TPS-FR-113,166-167,183,187-188  
**Architecture baseline:** v0.3, proposed  
**Entry review:** [entry-review.md](entry-review.md) (2026-12-31, accepted by @ssuperliang)

## Objective and scope

Deliver platform observability, a tamper-evident clinical audit trail and operational readiness tooling: structured PHI-free logs, OpenTelemetry metrics/traces, an append-only hash-chained audit store with permissioned verification, operator dashboards/alarms and verified backup/restore with safe reactivation.

Per the [entry review](entry-review.md):

- T1.5.1: Serilog structured JSON logs with correlation/version enrichers and pipeline-level PHI/secret redaction (TPS-FR-183/187).
- T1.5.2: OpenTelemetry traces/metrics for API, artifact and persistence operations with opt-in OTLP export (TPS-FR-166/187).
- T1.5.3: separate append-only, tamper-evident `audit` schema with chain verification, `audit.read`-guarded read/verify endpoints and the promotion-ledger ingestion mapping (TPS-FR-113/183/187).
- T1.5.4: Prometheus alert rules + Grafana dashboard provisioning and an admin-gated diagnostics endpoint; queue/GPU/transfer sources are explicit `not_available` placeholders (TPS-FR-166).
- T1.5.5: backup bundle manifest/verification tooling covering PostgreSQL (incl. audit), artifacts and configuration, with a safe-reactivation gate, restore runbook and drill template; read-only downtime semantics (TPS-FR-167/188).

Clinical event sources (plan edits/approvals/exports), compute-worker/queue/GPU telemetry, centralized telemetry backends, site backup/DR infrastructure and clinical downtime UX are explicit release gates owned by F2–F5 and operations, not claimed here.

## Deliverables and interfaces

- Server instrumentation: Serilog pipeline (redaction, enrichers), OpenTelemetry traces/meters, audit/verify and diagnostics endpoints (versioned OpenAPI; snapshot and TypeScript client regenerated in the same commits).
- New building block `src/BuildingBlocks/RadPlan.Audit` with an `audit` PostgreSQL schema and `IAuditTrail` service.
- `deployment/observability/` (alert rules, dashboard provisioning) and `deployment/operations/` (backup/restore tooling).
- ADR-009; `docs/architecture/observability.md`; `docs/architecture/clinical-audit.md`; `docs/engineering/operations-backup-restore.md`; README, repository layout and tracker updates.
- No breaking v1 API change; audit/diagnostics endpoints are additive and permissioned.

## Dependencies and risks

- Depends on F1.1–F1.4 (`Done`/in review): host and ProblemDetails `code`/`traceId` conventions, persistence/migrations, artifact store, authorization (`audit.read`), secrets redaction, release/promotion evidence.
- Risks: PHI or secret leakage into logs/telemetry (mitigated by pipeline redaction and tests), audit tampering (hash chain + append-only + verification), alert noise or silent gaps (schema-validated rules tied to the documented instrument catalog), restore of inconsistent state (single restore point + SHA-256 verification + safe-reactivation gate), PHI in backups (manifest secret/PHI scan; site infrastructure owns encrypted storage).
- Release gates (not claimed as done): production log/telemetry backends and retention enforcement; WORM/external audit anchoring; real clinical event sources and queue/GPU/transfer telemetry; site backup/DR drills on production data and RTO/RPO verification; clinical downtime mode UX; independent security audit.

## Feature entry review

Completed 2026-12-31 before T1.5.1: see [entry-review.md](entry-review.md). ADR-009 is accepted for F1.5; no requirement change; task order T1.5.1 → T1.5.2 → T1.5.3 → T1.5.4 → T1.5.5.

## Tasks (5)

- [T1.5.1: Instrument structured logs](T1.5.1-instrument-structured-logs.md)
- [T1.5.2: Instrument metrics and tracing](T1.5.2-instrument-metrics-and-tracing.md)
- [T1.5.3: Build tamper-evident clinical audit](T1.5.3-build-tamper-evident-clinical-audit.md)
- [T1.5.4: Add operational dashboards](T1.5.4-add-operational-dashboards.md)
- [T1.5.5: Implement backup/restore drills](T1.5.5-implement-backup-restore-drills.md)

## Feature acceptance and evidence

- All child tasks Done with evidence links and reviewed exceptions. — T1.5.1–T1.5.5 are Done (approved by @ssuperliang, 2026-12-31); the first-round feature-review findings were closed by PR #136 (`1d80819`: transactional audit append for provisioning, verification advisory-lock isolation, CanonicalJson/cursor hardening, backup `--audit-chain-head` cross-check, confirmed-reactivation file isolation, `/metrics` authentication option, threat-model T-19).
- Feature-level integration and negative-path tests pass. — Measured 2026-12-31: 17 structured-logging tests, 19 telemetry tests, 28 audit tests (18 unit with independent SHA-256/canonical-JSON oracles + 10 PostgreSQL integration), 8 observability tests (5 alert/dashboard consistency + 3 diagnostics endpoint) and 9 backup/restore tests; the whole-repository node tool suite passes 91/91 (re-measured post PR #136 and F1.6). Negative paths verified: PHI/secret leak fixtures rejected by pipeline redaction; end-to-end correlation ID spans logs, ProblemDetails and audit events; audit chain tamper matrix detected with first-broken-sequence reporting; alerts reference only implemented instruments and diagnostics degrade actionably; backup verification detects missing/tampered members and refuses unconfirmed reactivation. Full report: [F1.5 verification report](../../../../verification/F1.5-verification-report.md).
- Requirements, risk controls and architecture/interface traceability reviewed: TPS-FR-113/166/167/183/187/188 mapped to tasks and tests; ADR-009 accepted and observability/audit/operations documentation updated; threat-model controls T-17/T-19 recorded. CI green: PR #136 records Quality gates, Server container image and Reproducible build check passing; pipeline run evidence under F1.4 (ci.yml run 52905744456, release-candidate run 52906023903). Centralized backends, clinical event sources, site DR infrastructure and downtime UX remain explicit release gates.

## Reviewer and approval

- Owner: @ssuperliang
- Engineering/clinical reviewers: @ssuperliang (engineering, 2026-12-31); clinical/physics review deferred to clinical deployment milestones (F4.1/F5.4)
- Approval record: @ssuperliang, 2026-12-31, accepted per Epic E1 exit review (architecture review + QA evidence audit, this change closes blockers B1-B3)
