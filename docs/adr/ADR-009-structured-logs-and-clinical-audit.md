# ADR-009: Structured Logs and a Separate Clinical Audit Trail

**Status:** Accepted for F1.5 (2026-12-31)  
**Requirements:** AR-008; TPS-FR-113, 166, 183, 187  
**Related:** [architecture v0.3 §10/§14](../Software%20Architecture%20Design%20v0.3.md) · [observability](../architecture/observability.md) · [clinical audit](../architecture/clinical-audit.md) · [ADR-010](ADR-010-validated-release-pipeline.md) · [threat model](../security/threat-model.md)

## Context

RadPlan Studio is a clinical system: diagnostic logs and the clinical audit trail have different
consumers, integrity requirements and lifecycles. TPS-FR-113 requires a tamper-evident,
access-controlled audit of clinical actions; TPS-FR-183 requires security auditing of privileged
access, failed authentication, import/export and configuration changes; TPS-FR-166/187 require
operational health monitoring and PHI-safe incident investigation. Architecture v0.3 AR-008 and
§10 prescribe Serilog structured logs, OpenTelemetry telemetry and a **separate** append-only,
tamper-evident clinical audit; §14 models `audit_events` with an integrity hash.

At entry review (2026-12-31) the server used only the default Microsoft logger, had no telemetry
and no audit surface, although the permission catalog already defines `audit.read` and the
ProblemDetails convention carries a `traceId` for log/audit correlation.

## Decision

1. **Diagnostic logs** use Serilog with a structured JSON console sink by default. Enrichers add
   correlation/trace ID, job ID (when present), service version, environment and component.
   PHI, raw DICOM payloads and secrets are removed by pipeline-level redaction (destructuring
   policy integrated with the F1.3 `SecretValue`/`SecretRedactor` primitives), never left to
   individual call sites. Extra sinks (file, HTTP) are configuration-driven and disabled by
   default; invalid logging configuration fails startup.
2. **Telemetry** uses the OpenTelemetry .NET SDK for traces and metrics: ASP.NET Core and
   HttpClient instrumentation plus a first-party `RadPlan.Server` activity source and meter for
   API, import, artifact and persistence operations. OTLP export is opt-in via configuration and
   no collector is required for development or tests (in-memory exporters are used in tests).
   W3C trace correlation flows through ProblemDetails `traceId`, logs and audit events.
3. **Clinical audit** is a separate append-only trail in a dedicated PostgreSQL `audit` schema
   (`audit.audit_events`), written only through the audit service. Each event records actor,
   action, target revision/object, outcome, justification, correlation/trace ID, a payload digest
   and the previous event's digest (hash chain). Chain verification recomputes digests and detects
   any alteration; reads/exports require the `audit.read` permission; retention is configuration
   owned by operations, never silently deleted by application code. The trail is for clinical and
   security events only — it is not a diagnostic log sink.
4. **Operational monitoring** (dashboards/alarms) consumes the metrics and health signals above
   through provisioning files and an admin-gated diagnostics endpoint; centralized backends remain
   optional deployment wiring, not a runtime dependency of the product.

## Consequences

- Routine logs are safe to collect centrally without PHI exposure; redaction rules are testable
  and versioned.
- The audit chain makes post-hoc edits detectable; it does not by itself provide external
  non-repudiation — WORM storage or external hash anchoring remains a release gate.
- OpenTelemetry adds two small dependencies to the server; exporters are optional so local and CI
  runs stay hermetic.
- Clinical features (F2–F4) append audit events through the service; today only platform/security
  events exist, and queue/GPU/transfer telemetry stays an explicit `not_available` placeholder
  until those sources exist.
- Backups must include the `audit` schema so audit history survives restore (TPS-FR-167), and
  restore drills re-verify the chain before clinical reactivation.
