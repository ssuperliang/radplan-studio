# Feature F1.5: Observability, audit and operations

**Status:** In progress  
**Progress:** entry review accepted 2026-12-31 (ADR-009 accepted); T1.5.1–T1.5.5 Review — structured logs, metrics/tracing, tamper-evident audit, operational dashboards and backup/restore tooling implemented; awaiting F1.5 feature review  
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

- All child tasks Done with evidence links and reviewed exceptions.
- Feature-level integration and negative-path tests pass: PHI/secret leak fixtures rejected by redaction; end-to-end correlation ID spans logs, ProblemDetails and audit events; audit chain tamper matrix detected with first-broken-sequence reporting; alerts reference only implemented instruments and diagnostics degrade actionably; backup verification detects missing/tampered members and refuses unconfirmed reactivation.
- Requirements, risk controls and architecture/interface traceability reviewed: TPS-FR-113/166/167/183/187/188 mapped to tasks and tests; ADR-009 and observability/audit/operations documentation updated; centralized backends, clinical event sources, site DR infrastructure and downtime UX remain explicit release gates.

## Reviewer and approval

- Owner: TBD
- Engineering/clinical reviewers: TBD
- Approval record: TBD
