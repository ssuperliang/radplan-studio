# Clinical-regression test datasets (governed fixtures)

Everything under this directory is **synthetic, non-clinical and free of patient data** (`containsPatientData: false`).
The fixtures exist to validate dataset governance, deterministic generation, checksums and the
versioned registry; they are not clinical reference data, do not encode clinical tolerances and
cannot support a clinical release-gate claim (`releaseEligible: false`).

Rules and lifecycle: [docs/engineering/test-dataset-governance.md](../../docs/engineering/test-dataset-governance.md).

## Layout

- `dataset-index.json` — versioned registry index pinning every dataset version and its digest.
- `datasets/<datasetId>/<version>/manifest.json` — dataset manifest (provenance, checksums,
  expected outcomes, tolerance status).
- `datasets/<datasetId>/<version>/data/` — the manifest-listed fixture files.

## Regenerating and checking

The fixtures are deterministic: do not edit generated files by hand.

```bash
node tools/ci/generate-clinical-fixtures.mjs          # regenerate files, manifests and index
node tools/ci/generate-clinical-fixtures.mjs --check  # verify committed files match generation
node tools/ci/datasets.mjs validate --root .          # validate manifests, checksums and index
```

Real golden DICOM/geometry/dose/QA datasets and approved clinical tolerances arrive with F2/F4
and clinical validation under the same manifest schema, stored in controlled artifact storage
and referenced by digest — never as loose files in this repository.
