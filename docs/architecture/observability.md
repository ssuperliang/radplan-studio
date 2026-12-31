# Observability: Structured Logs, Telemetry and Operations

**Status:** Logging implemented by T1.5.1 (2026-12-31, in review); telemetry/metrics (T1.5.2) and dashboards/alarms (T1.5.4) are next in F1.5.  
**Requirements:** AR-008; TPS-FR-183, 187 (logging); TPS-FR-166, 187 (telemetry); TPS-FR-166 (dashboards)  
**Decision:** [ADR-009](../adr/ADR-009-structured-logs-and-clinical-audit.md) (accepted for F1.5)  
**Related:** [clinical audit](clinical-audit.md) (T1.5.3) · [secrets and encryption](secrets-and-encryption.md) · [threat model](../security/threat-model.md) · [release pipeline](release-pipeline.md)

## Purpose and boundaries

Platform observability covers three separate channels with different consumers and integrity
requirements (architecture v0.3 AR-008 / §10):

1. **Diagnostic logs** — structured JSON for operators and incident investigation. Never contain
   PHI, raw DICOM payloads or secrets.
2. **Telemetry** — OpenTelemetry traces and metrics for latency, throughput and failures (T1.5.2).
3. **Clinical audit** — a separate append-only, tamper-evident trail for clinical and security
   events (T1.5.3, [clinical audit](clinical-audit.md)). Diagnostic logs are never a substitute for
   audit records.

Centralized backends (Grafana/Prometheus/Loki/Tempo or equivalents) are optional deployment
wiring, not a runtime dependency; local and CI runs stay hermetic.

## Structured logging (T1.5.1)

The server uses **Serilog** with a structured JSON console sink by default
(`Serilog.Formatting.Compact.CompactJsonFormatter`). Configuration lives in the `Serilog` section
(`apps/server/appsettings.json`) and is validated at startup — an unknown level, an enabled file
sink without a path or a configuration with no sink at all fails the host instead of silently
discarding diagnostics:

```json
"Serilog": {
  "MinimumLevel": "Information",
  "MinimumLevelOverrides": { "Microsoft.AspNetCore": "Warning" },
  "Console": { "Enabled": true },
  "File": { "Enabled": false, "Path": "" }
}
```

- **Sinks:** the JSON console sink is the default; an optional rolling JSON file sink
  (`Serilog:File`) supports deployments that collect local files. No network sink ships enabled;
  additional sinks (HTTP/collection agents) are deployment wiring and remain release gates.
- **Enrichers** (`apps/server/Logging/`):
  - `ServiceIdentityEnricher` — `Service`, `ServiceVersion`, `Environment` on every event, so
    centralized collection can separate versions/environments without payload inspection.
  - `TraceIdEnricher` — `TraceId` from the current activity; events outside an activity carry no
    TraceId rather than inventing one.
  - `PhiRedactionEnricher` — pipeline-level PHI/secret redaction (below).
- **Request logging** — `RequestLoggingMiddleware` logs one event per request
  (`HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {ElapsedMilliseconds:0.0} ms (trace {TraceId})`).
  5xx responses are `Error`, health probes are `Debug` (readiness polling must not drown
  operational signals), everything else is `Information`. It is implemented on
  `ILogger<T>` so events flow through the host's logger pipeline deterministically.
- **Correlation:** W3C activity IDs (or `HttpContext.TraceIdentifier` when no activity exists)
  appear as `TraceId` in log events and in the ProblemDetails `traceId` extension, so one
  identifier ties a response to its log lines (and, from T1.5.3, to audit events).

### PHI and secret redaction

`PhiRedactionEnricher` walks every event's property tree (including destructured objects,
sequences and dictionaries) and replaces the **value** of any property whose name matches a
PHI-like or secret-like pattern with a marker — `[redacted:phi]` for patient data,
`[redacted]` (the shared `SecretRedactor` marker) for credentials:

| Category | Matched property names (case-insensitive, whole key) |
|---|---|
| PHI | `patient*`, `dob`, `birth_date`/`birthdate`, `date_of_birth`, `accession*`, `mrn`, `medical_record_number`, `diagnosis*`, `clinical_note`, `dicom…dataset/payload/bytes/file`, `phi*` |
| Secrets | keys ending in `secret`, `token`, `credential`, `password`, `passwd`, `pwd`; `api_key`; `private…key`; `authorization`; `connection_string` |

This is a safety net, not a licence: call sites must never construct log payloads from patient
data, raw DICOM payloads or revealed secret values (secrets are wrapped in
`SecretValue`, whose string form is always `[redacted]`). The name matching is exact — arbitrary
string values are not scanned heuristically; the rules are documented here and tested against
known leak patterns.

### Error taxonomy

Log events carry the same stable machine-readable codes as ProblemDetails responses
(`RadPlanErrorCodes`, e.g. `not_found`, `unauthorized` — see
[API contract conventions](api-contract-conventions.md)), so an error observed by a client can be
found in logs by `code` + `TraceId`.

## Telemetry (T1.5.2 — planned)

OpenTelemetry traces/metrics for API, artifact and persistence operations; instrument catalog and
attribute rules will be documented here when implemented. Correlation reuses the `TraceId`
convention above.

## Dashboards and alarms (T1.5.4 — planned)

Prometheus alert rules and Grafana dashboard provisioning plus an admin-gated operations
diagnostics endpoint; the dashboard/alarm catalog will be documented here when implemented.
Queue/GPU/DICOM-transfer sources do not exist yet and will be explicit `not_available` placeholders.

## Explicit release gates not claimed here

- Production log/telemetry backends, retention enforcement and long-term archive storage.
- Network/collection sinks and their credential handling.
- Real clinical event sources (F2–F4), compute-worker/queue/GPU telemetry (F4.2/F3/F4).
- Clinical audit trail integrity anchoring (WORM/external hash anchoring) — see
  [clinical audit](clinical-audit.md) (T1.5.3).

## Tests and evidence

- `tests/integration/RadPlan.Server.Tests/Logging/StructuredLoggingTests.cs` (17 tests):
  PHI/secret redaction across nested structures, arrays and dictionaries with positive-value
  preservation; exact key-name matching (no heuristic scanning of arbitrary strings); logging
  configuration validation fail-closed negatives (invalid level, invalid override, file sink
  without path, no sink, negative retention; file-only configuration passes); `TraceId` enricher
  with and without an activity; service-identity enricher; request/response trace-ID equality
  against ProblemDetails; service identity on every captured event; health probes demoted to
  debug level with `Serilog:MinimumLevel=Debug`; unauthorized request events free of redaction
  markers.
- `xunit.runner.json` disables parallel test collections for this assembly: hosts set the
  process-wide Serilog logger at startup, so concurrent hosts in parallel collections would race
  request-log routing; sequential collection execution keeps host-level log capture deterministic.
- Local verification (2026-12-31): `dotnet test tests/integration/RadPlan.Server.Tests` → 52/52
  pass (three consecutive runs); full solution suite passes (177 .NET tests).
