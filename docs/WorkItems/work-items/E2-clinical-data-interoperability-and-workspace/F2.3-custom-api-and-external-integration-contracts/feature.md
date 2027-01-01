# Feature F2.3: Custom API and external integration contracts

**Status:** Review  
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

## Feature acceptance and evidence

- All child tasks implemented with evidence above; owner review pending.
- Full regression green at cdbfd09: Persistence 181, Server 124, contract 16, audit 18,
  TS client 22, web 49, security 13, connector/architecture suites green.
- Requirements, risk controls and architecture/interface traceability reviewed at entry review;
  FR-145 negative paths proven by T2.3.5.

## Reviewer and approval

- Owner: TBD (review requested 2027-01-01)
- Engineering/clinical reviewers: TBD
- Approval record: TBD
