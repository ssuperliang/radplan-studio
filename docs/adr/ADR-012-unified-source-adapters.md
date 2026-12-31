# ADR-012: Unified source adapters for folder / DIMSE / DICOMweb / custom API

**Status:** Accepted (formalised from the F2.2 feature entry review, 2026-12-31)
**Supersedes:** the "Proposed" row for ADR-012 in the architecture ADR index.
**Related:** ADR-007 (immutable clinical revisions), ADR-013 (typed clinical reference graph).

## Context

RadPlan must import medical data from multiple DICOM sources — a local/network
folder, DIMSE services, DICOMweb services and (later) a custom data API — and
stage every source behind one pipeline that ends in the F2.1 canonical clinical
graph (architecture v0.3 §4). The import pipeline must not let any source gain
privileged database access, must preserve DICOM provenance and SOP Instance UIDs,
and must never silently merge patients or reference frames.

## Decision

### 1. One connector port, adapters under `connectors/`

The seven-method port — `DiscoverAsync`, `QueryAsync`, `FetchAsync`, `ImportAsync`,
`GetCapabilitiesAsync`, `GetStatusAsync`, `CancelAsync` — and its plain DTOs live in
`RadPlan.Modules.Interoperability.Contracts` under a `Connectors/` subfolder. Three
adapter projects (`connectors/dicom-folder`, `connectors/dimse`, `connectors/dicomweb`)
implement it and reference only `RadPlan.Contracts`, the Interoperability contracts
assembly, and fo-dicom. The composition root (`apps/server`) wires adapters behind the
port. Adapters return source metadata and byte streams, never database access.

Rejected:
- **A shared `connectors/RadPlan.Connectors.Contracts`:** module boundary rule 2 forbids
  the Interoperability implementation (the pipeline consumer) from referencing anything
  under `connectors/`; legalising it would re-open the enforced boundary matrix for a
  single port.
- **Putting the port in `RadPlan.Contracts`:** that assembly is reserved for
  version-stable primitives (identifiers, error envelopes, pagination); connector DTOs are
  DICOM/import-domain types and would couple every module to import semantics.

### 2. DICOM library: fo-dicom (Fellow Oak DICOM) 5.2.6

`fo-dicom` 5.2.6 (core package) provides Part 10 parsing, DIMSE
(`DicomServer`/`DicomClient`) and DICOM JSON (`DicomJson`), with the 2026b dictionary and
an MS-PL license (captured by the CycloneDX SBOM). The core package targets
`netstandard2.0`, which .NET 10 consumes.

The core package does **not** ship a DICOMweb client; the DICOMweb connector therefore
implements QIDO-RS/WADO-RS/STOW-RS over `HttpClient` using `DicomJson` for metadata, while
Part 10 binary handling reuses the shared parser.

Rejected:
- **Hand-rolled Part 10 parser:** reimplementing transfer syntax / VR / sequences /
  compressed-pixel parsing is clinically unsafe and would not deliver DIMSE/DICOMweb.
- **Evil-DICOM / DICOMSharp:** unmaintained, no DIMSE + DICOMweb in one library, weaker
  conformance, no net10 CI.
- **Commercial toolkits (LEADTOOLS / ClearCanvas / etc.):** licensing cost and coupling
  outweigh the need.
- **`fo-dicom.Imaging.*` / `fo-dicom.Codecs`:** rendering and codec packages are out of
  scope for the connector layer (metadata + byte streams only); deferred until a viewer or
  compressed-pixel consumer exists.

## Consequences

- One import pipeline consumes three sources through a single, testable port.
- DICOM source adapters stay stateless and outside the module boundary graph.
- PHI is extracted only into typed in-memory headers for identity matching and is never
  logged (enforced by a source-scan log guard test); UID collisions are flagged, never
  silently overwritten.
- Real-device DIMSE/DICOMweb conformance against vendor systems remains a release gate;
  in-process protocol tests prove behaviour only.
- The custom-API adapter (`connectors/custom-api`) is designed-for but not yet implemented
  (F2.3+).
