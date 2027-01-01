# Feature F2.3: Custom API and external integration contracts

**Status:** Done  
**Entry review:** [entry-review.md](entry-review.md) — accepted 2027-01-01 (SDK v1 additive versioning; custom API maps to DicomInstanceHeader, no synthetic Part 10; capability profiles + outbound journal in imaging schema)
**Epic:** E2  
**Requirements:** TPS-FR-140-147,149  
**Architecture baseline:** v0.3, proposed

## Objective and scope

Deliver the capability **Custom API and external integration contracts** through the implementation tasks below, maintaining clinical safety and interoperability constraints.

## Deliverables and interfaces

- Deliverables and interface changes are detailed in the linked task files.
- Review applicable client/backend contracts IF-01–IF-16 and typed clinical data models from architecture v0.3.
- Provide versioned interfaces, tests, diagnostic events and documentation where applicable.

## Dependencies and risks

- Depends on relevant foundation, canonical clinical data model and approved clinical requirements.
- Risks: clinical data integrity, interoperability semantics, numerical reproducibility, security, and regression impacts as applicable.
- Resolve exact cross-feature blockers during refinement; record them in the status register.

## Tasks (5)

- [T2.3.1: Define versioned connector SDK](T2.3.1-define-versioned-connector-sdk.md)
- [T2.3.2: Implement custom API adapter](T2.3.2-implement-custom-api-adapter.md)
- [T2.3.3: Implement interface capability profiles](T2.3.3-implement-interface-capability-profiles.md)
- [T2.3.4: Implement outbound transfer journal](T2.3.4-implement-outbound-transfer-journal.md)
- [T2.3.5: Build connector security tests](T2.3.5-build-connector-security-tests.md)

## Implementation summary (2027-01-01)

All five tasks implemented on `main`, one commit per task, awaiting owner review:

- **T2.3.1** (ac280ac): `ConnectorSdkContracts.Version` ("1.0.0") + `ConnectorProvenance` + reusable
  `ConnectorSdkConformance` kit; adapters declare provenance; major-version drift rejected at wiring.
- **T2.3.2** (72200b4): `connectors/custom-api` adapter mapping site JSON manifests onto
  `DicomInstanceHeader` (no synthetic Part 10), typed diagnostics for invalid fields, fail-closed
  checksum verification, same-origin SSRF containment; canonical-graph parity proven against DICOM
  by an integration test.
- **T2.3.3** (b117f28): `imaging.connector_capability_profiles` (migration 1.11.0) with pinned
  evidence, advisory-lock refresh, typed pre-flight refusals (TPS-FR-144), refusal auditing, all
  four connectors wired in the composition root behind the unified port.
- **T2.3.4** (30f45fd): `imaging.outbound_transfers` journal (migration 1.12.0) with receipts,
  bounded operator retries, idempotent creation per (destination, idempotency key), reconciliation
  flagging; Delivered reachable ONLY from a matching destination receipt (TPS-FR-142); server-side
  checksum verification refuses pushes without consuming an attempt; endpoints under `plan.import`
  with six audit slugs.
- **T2.3.5** (cdbfd09): connector security suite — self-signed-certificate HTTPS server proves TLS
  validation rejects invalid certificates with typed containment; static insecure-downgrade guard;
  429 storms back off with bounded retries; hung remotes surface typed timeouts; malformed
  UIDs/JSON become typed diagnostics with no fabricated values; audit trail proven PHI-free;
  wrong-patient retransmissions flagged conflicting and ambiguous identities quarantined — publish
  refused in both cases. Discovered connector gap fixed: Discover/Query failures now record Failed
  audit events.

## Independent review response (2027-01-01)

A self-review of the F2.3 implementation found and fixed the following defects (commits
8ea8852, af50bfd, edcdeb6):

- **Connector boundary (8ea8852)** — TLS certificate failures were classified as transient
  `HttpRequestException` and retried; now a typed non-retryable `ConnectorAuthenticationException`
  after exactly one attempt. Request timeout did not cover the response body; now the whole
  response is bounded. Malformed manifest JSON escaped as raw `JsonException`; now wrapped in
  `ConnectorFailureException`. Added a wrong-object substitution guard (manifest UID must match the
  requested UID), post-redirect origin check plus no-auto-redirect on the `InteropSource` client
  (SSRF containment), Failed audit for status-check failures, and the custom-api adapter now runs
  in the SDK conformance suite.
- **Capability profiles (af50bfd)** — `pg_advisory_xact_lock` was executed outside a transaction
  (lock released before the lookup/insert); now inside an explicit transaction with a
  cross-process `hashtext` key. Pinned evidence was refreshed without acknowledgement (endpoint
  passed config `Pinned`) and could not be unpinned; refresh now requires explicit
  acknowledgement (`acknowledgePinnedRefresh`), with acknowledged refresh and unpin both
  supported. Refusal codes centralised in `RadPlanErrorCodes`; OpenAPI + TS client synced.
- **Outbound journal (edcdeb6)** — transitions were read-modify-write across separate DbContexts
  with no lock (concurrent calls could duplicate pushes / lose attempt counts); every mutation is
  now transactional under a per-transfer advisory lock. A Failed transfer could be settled to
  Delivered directly by a receipt (violating the red line); receipts now only settle InFlight or
  NeedsReconciliation rows, Failed rows must be flagged for reconciliation first. Contradictory
  receipts (accepted ∩ rejected) fail closed; a failed reconciliation clears stale `DeliveredAt`.
  Idempotency keys are bound to the payload set (`outbound.idempotency_conflict` on mismatch);
  payload refs and lengths are validated. Drive endpoint: malformed base64 / duplicate source ids
  return 400, cancelled requests persist Failed + audit with `CancellationToken.None` (no stuck
  InFlight rows), overlong messages are truncated. Create endpoint returns 404 for an unknown
  staged batch and 409 for idempotency conflicts. Reconcile audits under Delivered/Failed slugs.
- **Test coverage added** — Failed-never-directly-delivered, contradictory receipt, reconciliation
  settle/clear, payload-bound idempotency, concurrent attempt single-winner, message truncation,
  endpoint drive happy-path + partial receipt + retry to Delivered (STOW-RS stub), validation and
  404 paths, pinned acknowledgement endpoints.

## Design trade-off resolutions (2027-01-01, per owner direction)

The two trade-offs flagged at review were resolved as recommended (commit eeb5dc0):

- **Reconciliation derives a fresh receipt from the destination, not from an operator claim** —
  the connector SDK gains an additive optional capability `ITransferVerificationConnector`
  (`ConnectorSdkContracts.Version` 1.1.0; the seven-method port is unchanged). `DicomWebSourceConnector`
  implements it with QIDO-RS instance presence probes. The drive endpoint parses the
  checksum-verified bytes server-side and records each object's study/series/SOP identity on the
  journal payload ref (no schema change: stored in the existing `payload_refs` document).
  `POST /outbound-transfers/{id}/reconcile` no longer accepts an operator-supplied receipt (the
  `receipt` request field and `ReceiptDto` schema were removed; OpenAPI + TS client synced):
  it queries the destination for the recorded objects, counts only source ids proven present as
  accepted (everything else is rejected, fail-closed), and settles through the new
  `ReconcileFromVerificationAsync` — the only path that may settle a Failed row, and only by the
  same receipt-matching rule. A destination that cannot verify returns
  `outbound.verification_unsupported`; a failed verification query returns
  `outbound.verification_unavailable` and settles nothing. A reason-only request only flags
  `NeedsReconciliation` (never settles). A Delivered row that verification no longer finds is
  flagged, never silently failed. DIMSE/folder connectors do not implement verification (C-STORE
  receipts are synchronous; failed pushes are retried or flagged, never settled by assertion).
- **Driving a transfer is gated by the recorded capability profile** — `/attempt` calls
  `EnsureOperationAllowedAsync` against the recorded profile (T2.3.3) instead of reading the
  connector's live capability declaration: no recorded profile fails closed (404, refresh first);
  an undeclared Push returns `outbound.push_unsupported`; per-object SOP class / transfer syntax
  (parsed from the verified bytes) is checked against the profile and refused with
  `interop.sop_class_unsupported` / `interop.transfer_syntax_unsupported` before an attempt is
  consumed. Profile refresh remains an explicit operator action.

## Feature acceptance and evidence

- All child tasks Done with evidence above; independent review fixes applied; both flagged
  design trade-offs resolved per owner direction (eeb5dc0); owner accepted Done 2027-01-01.
- Full regression green at eeb5dc0: Persistence 190, Server 129, contract 16, audit 18,
  capabilities 20, conformance 8, custom-api 23, security 13, folder 20, dicomweb 19, dimse 13,
  architecture 12, integration security 37, artifacts 11, contracts 21, TS client 22, web 49.
- Requirements, risk controls and architecture/interface traceability reviewed at entry review;
  FR-145 negative paths proven by T2.3.5; FR-142/144/146 red lines re-verified by the review tests
  and the destination-verification reconciliation tests (operator claims cannot settle; live
  destination verification settles Failed -> Delivered without a new push; recorded profile, not
  live capability read, gates drives).

## Feature review record (2027-01-01)

Owner accepted F2.3 Done after reviewing the implementation, the independent review fixes
(8ea8852 / af50bfd / edcdeb6) and the two trade-off resolutions (eeb5dc0):

1. **Connector SDK v1 additive versioning** — accepted; SDK 1.1.0 adds only the optional
   `ITransferVerificationConnector` capability, the seven-method port is unchanged.
2. **Custom API adapter maps to `DicomInstanceHeader`** — accepted (no synthetic Part 10);
   wrong-object substitution and cross-origin redirects are refused.
3. **Capability profiles as the single source of truth** — accepted; outbound drives are gated by
   the recorded profile (operation + per-object SOP class / transfer syntax), failing closed when
   no profile is recorded.
4. **Outbound reconciliation from destination verification** — accepted; operator-supplied receipts
   are removed from the contract, Delivered is only reachable from a matching receipt, and a
   Failed row is only settled by live destination verification (`ReconcileFromVerificationAsync`).
5. **DIMSE / folder connectors have no destination-verification capability** — accepted reviewed
   limitation: C-STORE receipts are synchronous, failed pushes are retried or flagged
   `NeedsReconciliation`, never settled by assertion. Reactivation trigger: an outbound
   DIMSE/folder destination requires post-hoc settlement, or a connector query capability lands.

## Reviewer and approval

- Owner: @ssuperliang — accepted Done 2027-01-01 (see feature review record above)
- Engineering/clinical reviewers: independent implementation self-review performed 2027-01-01
  (8ea8852 / af50bfd / edcdeb6) and both flagged trade-offs resolved per owner direction (eeb5dc0)
- Approval record: owner instruction 2027-01-01 — "F2.3 帮我核准为 Done"
