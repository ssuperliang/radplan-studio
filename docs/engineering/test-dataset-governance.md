# Clinical Test Dataset Governance

**Status:** Framework, validator, registry index and synthetic PHI-free fixtures implemented by T1.4.4 (2026-12-31; F1.4 accepted as Done). Real golden datasets and approved clinical tolerances remain release gates owned by F2/F4 and clinical validation.  
**Requirements:** TPS-FR-165, 182, 186  
**Decision:** [ADR-010](../adr/ADR-010-validated-release-pipeline.md) (accepted for F1.4)  
**Related:** [release pipeline](../architecture/release-pipeline.md) · [feature entry review](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.4-ci-cd-quality-and-release-evidence/entry-review.md) · [synthetic fixtures](../../tests/clinical-regression/README.md)

## Purpose and scope

Clinical and physics test datasets must be traceable, versioned, integrity-checked and free of patient-identifying data before they can support any regression or release-gate claim. This document defines the governance rules for:

- dataset identity, versioning and immutable change control;
- roles and lifecycle from proposal to retirement;
- storage boundaries for synthetic fixtures versus clinical/derived datasets;
- provenance, synthetic/PHI-free declarations, checksums, expected outcomes and tolerance status;
- the versioned manifest schema, registry index, validator and CI gate integration;
- how validated dataset references are exposed to the release manifest.

No clinical numerical tolerance, expected clinical result or real patient dataset is defined here. Those arrive with F2/F4 (DICOM/geometry/dose/QA data, dose engines) and clinical validation under this same schema.

## Roles and lifecycle

| Role | Responsibility |
|---|---|
| Dataset owner / proposer | Creates the dataset version, manifest, checksums and provenance; requests review. |
| Dataset curator (engineering) | Maintains the registry index, validator and generator; verifies storage location and version immutability. |
| Independent reviewer | Reviews provenance, licensing/consent, PHI-free declaration and expected outcomes; is not the proposer. |
| Clinical/physics approver | Approves expected outcomes and numerical tolerances with a referenced approving document; owns the clinical validity of the values. |
| Quality/regulatory reviewer | Confirms traceability to requirements, approval records and release evidence. |

Lifecycle states apply to a dataset **version** (the registry entry status):

1. **Propose** — author adds a new dataset version directory and manifest, computes checksums and opens review.
2. **Review** — independent reviewer checks provenance, storage, PHI-free/synthetic classification, files and expected outcomes.
3. **Approve** — clinical/physics and quality approvers reference an approving document. Only `approved` expected outcomes/tolerances may cite an approving document; `pending_approval` entries cannot support a release-gate claim.
4. **Activate** — the curator adds/updates the registry entry with `status: active`. At most one version per dataset ID may be active; activating a new version retires the previous one in the same change.
5. **Retire** — the entry becomes `status: retired` and remains in the index so historical evidence stays resolvable.

Changing a file, manifest field or expected outcome requires a **new version** and a new index entry. The old version is never rewritten.

## Storage and PHI rules

| Storage type | Permitted content | Validation |
|---|---|---|
| `repository` (`storage.type: "repository"`, `storage.path` under `tests/clinical-regression/`) | Self-generated **synthetic** fixtures only: `classification: "synthetic"`, `containsPatientData: false`, `provenance.source: "self-generated"`. | Every manifest file is read from disk: size and SHA-256 must match, every file in the storage directory must be listed, symlinks are rejected. |
| `controlled-artifact-store` (`storage.type: "controlled-artifact-store"`) | Derived or clinical datasets held in controlled storage, referenced by `storage.locator` and `storage.digest`. The repository contains only the manifest, never patient data. | Manifest files, checksums and `storage.digest` must be internally consistent; `containsPatientData` may be `true` only outside repository storage. The controlled store itself is outside this repository and must enforce access/consent controls. |

Rules enforced by the validator:

- Repository datasets must be synthetic, PHI-free and self-generated; `containsPatientData: true` or `classification: "clinical"`/`"derived"` in repository storage fails validation.
- Paths in `storage.path` and `files[].path` must be safe relative POSIX paths with no `..`, absolute paths or backslashes; `storage.path` must stay under `tests/clinical-regression/`.
- Files must be sorted by path, unique and non-empty; each entry records `size` (bytes) and lowercase SHA-256.
- Expected outcomes and tolerances must be explicit; a manifest with missing provenance fields (source, origin, createdAt, license, consent) fails.

## Manifest schema (version 1)

Implement by `tools/ci/datasets.mjs` (`validateDatasetManifest`, `validateClinicalDatasetRepository`). Example synthetic repository manifest:

```json
{
  "schemaVersion": 1,
  "datasetId": "synthetic-phantom-grid",
  "version": "1.0.0",
  "title": "Synthetic 8x8 phantom grid",
  "description": "Self-generated synthetic grid fixture … Not clinical data; contains no patient information.",
  "kind": "geometry",
  "classification": "synthetic",
  "containsPatientData": false,
  "provenance": {
    "source": "self-generated",
    "origin": "tools/ci/generate-clinical-fixtures.mjs",
    "createdAt": "2026-12-31T00:00:00.000Z",
    "license": "CC0-1.0",
    "consent": "not-applicable-no-patient-data"
  },
  "storage": {
    "type": "repository",
    "path": "tests/clinical-regression/datasets/synthetic-phantom-grid/1.0.0/data"
  },
  "files": [
    { "path": "phantom-grid.json", "size": 235, "sha256": "…" }
  ],
  "expectedOutcomes": [
    { "id": "EO-GRID-01", "description": "Synthetic grid declares 8 columns and 8 rows", "expected": "columns=8, rows=8", "status": "synthetic" }
  ],
  "tolerances": [
    { "id": "TOL-SYN-01", "metric": "phantom grid extent", "description": "Placeholder only …", "status": "pending_approval", "approvingDocument": null }
  ]
}
```

Field rules:

- `schemaVersion` must be `1`; unknown versions fail closed.
- `datasetId` is a lowercase slug (3–64 chars, `a-z0-9-`); `version` is a semantic version such as `1.0.0`.
- `kind` is one of `dicom`, `geometry`, `dose`, `qa`, `other`; `classification` is one of `synthetic`, `derived`, `clinical`.
- `containsPatientData` is a boolean and must be `false` for repository storage.
- `provenance` requires `source`, `origin`, `createdAt` (ISO-8601), `license` and `consent`.
- `storage` is `repository` (with `path`) or `controlled-artifact-store` (with `digest: {sha256, size, files}`, optional `locator`).
- `expectedOutcomes` is non-empty; each entry has `id` (unique), `description`, `expected` and `status`:
  - `synthetic` — deterministic check on synthetic fixture content; allowed only for `classification: "synthetic"`; no approving document.
  - `pending_approval` — placeholder awaiting clinical approval; must not carry an approving document and cannot back a release-gate claim.
  - `approved` — requires a non-empty `approvingDocument` reference to an approved verification/validation document.
- `tolerances` is an array (use `[]` when none applies); each entry has `id` (unique), `metric`, optional `description`, `value` (finite number), `unit` and `status`:
  - `approved` requires a non-empty `approvingDocument`.
  - `pending_approval` must not set `approvingDocument`.

### Dataset digest and immutability

`computeDatasetDigest(files)` computes the deterministic dataset digest: SHA-256 over byte-sorted rows `path\0size\0sha256\n` (the same convention as `tools/ci/digest.mjs`), plus total `size` and `files` count. The registry index pins this digest per `datasetId@version`. If manifest files change (checksums, names, contents), the computed digest no longer matches the index and validation fails with the expected and computed digests and the instruction to publish a new dataset version. When on-disk fixture content changes without a manifest update, validation fails with the exact file, expected size/checksum and actual size/checksum. A manifest on disk that is not listed in the index fails validation.

### Release eligibility

`releaseEligible` is computed, never supplied freely: a dataset can back a clinical release-gate claim only when it is a non-synthetic `controlled-artifact-store` dataset whose expected outcomes and tolerances are all `approved`. Synthetic fixtures and any dataset with a `pending_approval` outcome or tolerance are always `releaseEligible: false`; they validate tooling and governance only.

## Registry index (`tests/clinical-regression/dataset-index.json`)

```json
{
  "schemaVersion": 1,
  "datasets": [
    {
      "datasetId": "synthetic-phantom-grid",
      "version": "1.0.0",
      "kind": "geometry",
      "manifest": "tests/clinical-regression/datasets/synthetic-phantom-grid/1.0.0/manifest.json",
      "status": "active",
      "classification": "synthetic",
      "containsPatientData": false,
      "toleranceStatus": "pending_approval",
      "releaseEligible": false,
      "digest": { "sha256": "…", "size": 235, "files": 1 }
    }
  ]
}
```

The index is validated as a whole:

- schema version 1; entry `status` is `active` or `retired`; duplicate `datasetId@version` entries fail;
- at most one `active` version per `datasetId`; retire the previous version in the same change that activates a new one;
- each entry's manifest must exist, validate and match `datasetId`, `version`, `kind`, `classification`, `containsPatientData`, `toleranceStatus`, `releaseEligible` and `digest`;
- every `manifest.json` under `tests/clinical-regression/datasets/` must be listed.

Writes use temporary files plus atomic rename (`writeJsonAtomically`), so an interrupted update cannot leave a partially written index or reference file.

## Synthetic fixtures and generator

- `tools/ci/generate-clinical-fixtures.mjs` deterministically generates the fixture files, manifests and index under `tests/clinical-regression/`. Running the script rewrites the generated files atomically; `--check` compares committed files against deterministic generation without writing and exits non-zero on drift or unexpected files.
- Current fixtures: `synthetic-phantom-grid` (kind `geometry`, 8×8 grid) and `synthetic-qa-array` (kind `qa`, 4×4 deterministic values). Both are labelled synthetic/non-clinical, contain no patient data, have `pending_approval` placeholder or no tolerances, and are `releaseEligible: false`.
- Fixtures are generated from constants, carry a fixed `createdAt` and no timestamps/randomness, so regeneration is byte-identical. `tests/clinical-regression/README.md` states the PHI-free, non-clinical boundary.

## Validation, CI gate and release integration

Commands:

```bash
node tools/ci/datasets.mjs validate --root .                     # validates index, manifests, checksums and fixtures
node tools/ci/datasets.mjs references --output artifacts/dataset-references.json
node tools/ci/generate-clinical-fixtures.mjs --check             # deterministic fixture drift check
```

- The T1.4.2 gate runner registers an executable `dataset-governance` gate (suite `datasets`, always selected alongside `security`). It calls `validateClinicalDatasetRepository` on the repository root and fails the gate summary on any validation problem; its details record the dataset count and per-dataset digest/eligibility references. The separate `clinical-regression` gate remains explicitly `not_available` until F2/F4 deliver clinical engines and approved golden datasets.
- Change-impact rules map `tests/clinical-regression/**` to the `datasets` suite (governance validation), not to the unavailable `clinical-regression` suite; when the clinical regression suite lands, the rule adds that suite.
- The release-candidate `candidate` job writes `artifacts/dataset-references.json` (`buildDatasetReferences`: schema version 1, schema/application/timestamp and the list of validated dataset references with `datasetId`, `version`, `kind`, `classification`, `containsPatientData`, `manifest`, `digest`, `status`, `toleranceStatus`, `releaseEligible`). It is uploaded with `candidate-artifacts` and published in `release-evidence`; T1.4.3 embeds these references in the release manifest.
- The validator is read-only with respect to datasets and clinical state: it never edits manifests, fixtures or the index.

## Adding datasets in F2/F4 and later

1. Real DICOM/geometry/dose/QA datasets are placed in controlled artifact storage (never the repository) and referenced by digest in a `controlled-artifact-store` manifest with full provenance, license/consent and `containsPatientData` set truthfully.
2. Expected outcomes and clinically approved tolerances are added with `status: "approved"` and an `approvingDocument` referencing the approved validation/verification record owned by F4.3/F4.5 and clinical validation. Values must not be invented by engineering or CI.
3. New versions are added as new manifest files and index entries; a manifest can be copied as a template without schema rework. Until clinical approval exists, entries stay `pending_approval` and the dataset stays `releaseEligible: false`.

**Release gates not claimed here:** approved golden clinical datasets and numerical tolerances (F2/F4, clinical validation), DICOM import/parsing (F2.2), clinical numerical regression execution (F2/F4), site acceptance/periodic checks (F5.5).

## Tests and evidence

- `tools/ci/tests/datasets.test.mjs` (7 tests) — deterministic fixture generation/check and drift detection; repository end-to-end validation with independent digest recomputation; rejection of missing provenance, PHI in repository storage, missing/incorrect checksums, invalid schema versions/kinds, unsorted files, unapproved or contradictory tolerance/outcome statuses; controlled-storage approval and eligibility rules; index duplicate/active-version/unregistered-manifest/metadata-mismatch/immutability rejection; CLI `references` and fail-closed `validate`.
- `tools/ci/tests/gates.test.mjs` — `dataset-governance` selected in impact-map cases, executed in full gate run, and failing the summary when a fixture is tampered.
- Local verification (2026-12-31): `node tools/ci/datasets.mjs validate --root .` → 2 datasets, both `releaseEligible: false`; generator `--check` clean; `node tools/ci/gates.mjs run --all` passes with `dataset-governance: passed`.
- Trace links: TPS-FR-165 (versioned release evidence), TPS-FR-182 (traceable verification evidence), TPS-FR-186 (change-impact selection); ADR-010 dataset governance decision.
