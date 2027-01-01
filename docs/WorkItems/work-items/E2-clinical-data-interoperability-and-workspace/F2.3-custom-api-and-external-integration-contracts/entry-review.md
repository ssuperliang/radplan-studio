# Feature Entry Review: F2.3 Custom API and external integration contracts

**Date:** 2027-01-01
**Reviewer:** @chengbudang (backend service engineer)
**Baseline reviewed:** main @ 8759cd3 (F2.2 closed Done), architecture v0.3 §4/§12, ADR-007/012/013 (accepted).

## Inputs reviewed
- Design docs / ADRs: `docs/Software Architecture Design v0.3.md` §4 (import/export architecture), §12 (security); ADR-012 (unified source adapters, accepted); ADR-013 (typed reference graph); `docs/architecture/module-boundaries.md`.
- Completed work / evidence: F2.2 connectors (`connectors/{dicom-common,dicom-folder,dimse,dicomweb}`), connector port + DTOs in `RadPlan.Modules.Interoperability.Contracts/Connectors/` (`ISourceConnector` seven methods, `SourceCapabilities`, `SourceDiagnostic`, audit stub), staged import pipeline (`ImportStagingService`/`ImportPublishService`, imaging schema), server import endpoints (`sourceKind` already admits `custom-api`), `PermissionKeys` (closed list, `plan.import` = interop permission).
- Requirements: TPS-FR-140 (OIS exchange), 141 (contouring/AI exchange, reconciliation + version conflict), 142 (QA export, no inferred success), 143 (spatial registration — F2.2 already carries REG), 144 (machine-readable capability profiles, reject unsupported before transfer), 145 (authenticated encrypted channels, cert validation, no insecure downgrade), 146 (queue/status/retry/reconciliation, identify failed objects), 147 (versioned APIs), 149 (planning API — import portion already delivered by F2.2 endpoints).
- Feature and task files: `feature.md`, `T2.3.1`–`T2.3.5`.

## Findings
- **Goal fit:** T2.3.1 formalises the F2.2 connector contract into a **versioned SDK** with source provenance; T2.3.2 adds the `custom-api` adapter behind the same port so a non-DICOM source lands in the identical canonical graph; T2.3.3 implements FR-144 capability profiles with pre-transfer rejection; T2.3.4 implements FR-146 outbound transfer journal (destination/checksum/receipt/retry/idempotency/reconciliation); T2.3.5 proves FR-145 negative paths. OIS/QA *product* integrations are correctly non-goals — the adapter + journal are the validated interface vehicles.
- **Design fit:** ADR-012 already reserves `SourceKind.CustomApi` and the port; module boundary rule 2 keeps the adapter under `connectors/`. Capability profiles and the outbound journal are the first **stateful** interop artefacts → persistence belongs in the `imaging` schema next to import staging, with SchemaCatalog bumps.
- **Dependencies and reuse:** reuse `DicomInstanceHeader` as the universal source header contract, `SourceDiagnostic`, `DicomWebRetryPolicy`/`DimseRetryPolicy` patterns, SHA-256 checksum conventions, `ClinicalDiagnostic` staging flow, `RequirePermission` endpoint guards, audit event drafts.
- **Interface impact:** additive contract types (no break to the three shipped adapters); two new migrations (1.11.0 capability profiles, 1.12.0 outbound journal); new OpenAPI paths for profile/journal + generated TS client sync.
- **Safety, security and clinical controls:** no silent insecure downgrade (TLS validation on by default, custom API adapter refuses plaintext unless explicitly opted in per deployment config); PHI never logged (guard test extended); outbound transfers are **not** clinical publishes — they reference staged/published objects and never mutate the canonical graph; failed transfers are never marked delivered (invariant + tests); no inferred success from missing receipts (FR-142 acceptance).
- **Testability:** in-process fake `HttpMessageHandler` servers for custom API + security tests; conformance kit runs against the SDK mock provider and adapters; Postgres integration for profile/journal state machines.

## Decisions
- [x] Design change — SDK versioning + custom API mapping + two persistence artefacts (recorded below; ADR-012 remains the governing architecture record, no new ADR file).

### D1 — Versioned connector SDK: additive metadata, no interface break
- **Chosen:** the seven-method port stays unchanged (ADR-012). The SDK gains an explicit contract version — `ConnectorSdkContracts.Version` ("1.0.0") in Interoperability.Contracts — and `SourceCapabilities` gains a trailing optional `SdkVersion` + `ConnectorProvenance` record (adapter implementation name/version, target SDK version, source kind). Adapters declare the SDK version they implement; the composition root rejects adapters whose **major** version differs from the SDK the pipeline was built against (minor/patch drift is tolerated and surfaced as a diagnostic). A reusable conformance kit (`ConnectorSdkConformance`) validates any `ISourceConnector` against the SDK rules; the mock provider passes it.
- **Rejected — breaking `ISourceConnector` into `ISourceConnector2`:** three shipped adapters and their tests would churn for zero safety gain; additive metadata carries the same compatibility guarantee.
- **Rejected — wire-level version negotiation protocol for custom APIs:** the adapter process is the version boundary; a bespoke negotiation protocol would be unstandardised and untestable against real sites this segment.

### D2 — Custom API adapter maps to the DICOM header contract; no synthetic Part 10
- **Chosen:** `connectors/custom-api` (`CustomApiSourceConnector : ISourceConnector`) consumes a site-configured HTTPS endpoint returning **JSON object manifests** (patient identifier/issuer, study/series/SOP UIDs, modality, transfer syntax, frame of reference, referenced SOP UIDs, inline base64 bytes or absolute fetch URL). Mapping validates: required UIDs/identity fields present, UID syntax, frame-of-reference required for spatial modalities (CT/MR/PT/RT*/REG); violations become typed `SourceDiagnostic`s and the object is staged as quarantined — never silently repaired or fabricated. `ChecksumSha256` = SHA-256 of the raw payload bytes; `ByteLength` = payload length. Downstream the header flows through the **same** header→draft→`StageAsync`→publish path as DICOM, so the canonical graph (patients, anchors, objects, references, provenance) is byte-for-byte the same shape — proven by an integration test staging equivalent DICOM and custom-api payloads.
- **Rejected — adapter fabricates DICOM Part 10 bytes from JSON:** inventing transfer syntaxes/datasets creates fake provenance and is clinically unsafe.
- **Rejected — a second, non-DICOM staging path for custom sources:** architecture §4 mandates one pipeline ending in the canonical graph; a parallel path would fork identity matching, reference resolution and audit.

### D3 — Capability profiles: persisted, refreshed, enforced pre-transfer
- **Chosen:** new table `imaging.connector_capability_profiles` (migration 1.11.0) keyed by `(source_kind, source_label)` with JSON payloads for SOP classes/transfer syntaxes/protocols, SDK version, receiver support (FR-144 "machine-readable"), recorded/verified timestamps and actor. Profiles are created/refreshed from `GetCapabilitiesAsync` and **enforced before any bytes move**: a pre-flight guard (`CapabilityProfileGuard`) throws a typed conflict when an operation (query/retrieve/store/push) or SOP class/transfer syntax is unsupported — surfaced as 409, never discovered mid-transfer. Optional pinned-profile mode: a source may be configured to require exact profile match.
- **Rejected — config-file-only profiles:** no evidence trail, drifts from reality, unverifiable.
- **Rejected — inferring capabilities from successful transfers:** absence of failure ≠ support (FR-144 acceptance requires rejection *before* transfer).

### D4 — Outbound transfer journal: receipts, not optimism
- **Chosen:** new table `imaging.outbound_transfers` (migration 1.12.0): destination (kind + label), object refs (staged batch/published object ids), source ids, checksums, **idempotency key unique per destination**, state machine `Pending → InFlight → Delivered | Failed | NeedsReconciliation` (service guard + DB CHECK), attempt count with capped backoff, remote receipt (token + accepted ids + observed checksums). **Delivered is only ever set from a receipt whose accepted ids and checksums match** (FR-142 "no inferred success"); failures record diagnostics and stay Failed; reconciliation compares journal state against fresh receipts and only ever marks Delivered/Failed — it never deletes or auto-retries (operator-triggered retry only). Journal rows are immutable evidence: state transitions append, prior state is retained.
- **Rejected — generic job-queue framework:** durable orchestration is F4.2's scope; the journal records and drives transfers without a scheduler dependency.
- **Rejected — outbox-in-same-transaction-as-publish:** outbound pushes are site-level exchanges referencing already-published/staged objects; clinical publish already has its own atomic audit trail (F2.2), and coupling the two would make external systems part of clinical transactionality.

### D5 — Endpoints and permissions: reuse `plan.import`, no new permission keys
- **Chosen:** profile endpoints (`GET/POST refresh` `/interoperability/capability-profiles`) and journal endpoints (`GET /interoperability/outbound-transfers`, `POST {id}/retry`, `POST reconcile`) are gated by `PermissionKeys.PlanImport` — the interop permission F2.2 established (planner + physicist; admins hold no clinical/interop permissions by repository invariant). OpenAPI + generated TS client synced.
- **Rejected — new permission keys (`interop.manage` etc.):** the closed permission list is a governance decision; introducing keys mid-feature without owner approval risks breaking role matrices. Escalate at feature review if the owner wants finer granularity.

### D6 — Security test scope (T2.3.5)
- **Chosen:** `tests/unit/RadPlan.Connectors.Security.Tests`: invalid TLS certificate rejected (no insecure downgrade), wrong-patient payloads quarantined (never published), malformed JSON/UIDs → typed diagnostics, timeouts → typed failures with capped retries, 429 rate limiting → backoff not crash, failure containment with audit events. PHI-free log guard extended to all new source files.
- **Rejected — only positive-path coverage in adapter unit tests:** FR-145 acceptance is explicitly about negative paths.

### D7 — Non-goals confirmed
No MOSAIQ/OIS product-specific integration (the custom API adapter + profiles are the validated interface; site mapping configs are deployment data); no QA-system product integration; no new clinical object kinds or reference edges; no scheduler/worker process (retries are operator/service-triggered within the API process); RT-series canonical registration stays deferred to F2.4 per the F2.2 adjudication.

## Resulting edits
- Files changed before implementation: `entry-review.md` (this file), `feature.md` (entry-review link + `Status: In progress`), T2.3.1–T2.3.5 task files (`Status: In progress`).
- Follow-ups or release gates: real OIS/QA conformance validation against vendor systems remains a release gate; profile pinning mode is implemented but its rollout policy is a deployment decision.

## Addendum 2027-01-01 — post-implementation trade-off resolutions (owner direction)

The owner directed that both trade-offs flagged at review be resolved as recommended (commit
eeb5dc0). These refine D1/D3/D4 without changing scope:

- **D1 (SDK additive versioning)** — the seven-method port is unchanged; SDK 1.1.0 adds the
  optional `ITransferVerificationConnector` capability + `TransferObjectKey` /
  `TransferVerificationRequest` / `TransferVerificationResult` DTOs. Adapters that cannot query
  their destination simply do not implement it (callers fail closed). Rejected: accepting
  operator-typed receipts on `/reconcile` (an assertion, not a fresh destination receipt).
- **D3 (capability profiles)** — the recorded profile is now the single source of truth for
  outbound drives as well: `/attempt` enforces `EnsureOperationAllowedAsync(Push)` plus per-object
  SOP class / transfer syntax checks (parsed from verified bytes); no recorded profile fails
  closed. Rejected: reading live `GetCapabilitiesAsync` at drive time (two sources of truth that
  can disagree).
- **D4 (outbound journal)** — reconciliation derives a fresh receipt from destination
  verification (DICOMweb QIDO-RS presence probes; object identities recorded server-side at
  attempt start), settles Failed rows only through `ReconcileFromVerificationAsync` and only by
  receipt matching; the operator-typed `receipt` field is removed from the API; a reason-only
  request flags `NeedsReconciliation` and never settles. Rejected: trusting operator-supplied
  receipts, and inferring delivery from absence of failure.
