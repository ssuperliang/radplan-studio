import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import { cpSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";
import {
  buildDatasetReferences,
  computeDatasetDigest,
  sha256Hex,
  validateClinicalDatasetRepository,
  validateDatasetManifest,
} from "../datasets.mjs";
import {
  buildFixtureOutputs,
  checkSyntheticFixtures,
  generateSyntheticFixtures,
} from "../generate-clinical-fixtures.mjs";

const toolDirectory = fileURLToPath(new URL("../", import.meta.url));
const repositoryRoot = join(toolDirectory, "../..");
const datasetRoot = "tests/clinical-regression";
const indexRelativePath = `${datasetRoot}/dataset-index.json`;
const geometryManifestRelativePath = `${datasetRoot}/datasets/synthetic-phantom-grid/1.0.0/manifest.json`;
const geometryFixtureRelativePath = `${datasetRoot}/datasets/synthetic-phantom-grid/1.0.0/data/phantom-grid.json`;

function withRepositoryCopy(callback) {
  const root = mkdtempSync(join(tmpdir(), "radplan-datasets-"));
  cpSync(join(repositoryRoot, datasetRoot), join(root, datasetRoot), { recursive: true });
  try {
    return callback(root);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
}

function readJson(root, relativePath) {
  return JSON.parse(readFileSync(join(root, relativePath), "utf8"));
}

function writeJson(root, relativePath, data) {
  const fullPath = join(root, relativePath);
  mkdirSync(dirname(fullPath), { recursive: true });
  writeFileSync(fullPath, `${JSON.stringify(data, null, 2)}\n`);
}

function loadManifest(root, relativePath = geometryManifestRelativePath) {
  return readJson(root, relativePath);
}

function eligibleManifest() {
  const content = Buffer.from("synthetic-dark-console-dose-reference\n", "utf8");
  const files = [{ path: "reference.bin", size: content.length, sha256: createHash("sha256").update(content).digest("hex") }];
  return {
    schemaVersion: 1,
    datasetId: "approved-golden-dose",
    version: "2.1.0",
    title: "Golden dose reference dataset",
    description: "Controlled-store dataset example used only to validate governance rules.",
    kind: "dose",
    classification: "clinical",
    containsPatientData: false,
    provenance: {
      source: "controlled-artifact-store",
      origin: "dataset-import-batch-42",
      createdAt: "2026-12-31T00:00:00.000Z",
      license: "site-data-agreement-2026",
      consent: "recorded-in-approval-record",
    },
    storage: {
      type: "controlled-artifact-store",
      locator: "s3://controlled-datasets/approved-golden-dose/2.1.0",
      digest: computeDatasetDigest(files),
    },
    files,
    expectedOutcomes: [
      {
        id: "EO-DOSE-01",
        description: "Reference outcome description",
        expected: "value within approved tolerance",
        status: "approved",
        approvingDocument: "CV-DOSE-001",
      },
    ],
    tolerances: [
      {
        id: "TOL-DOSE-01",
        metric: "dose difference",
        value: 0.5,
        unit: "%",
        status: "approved",
        approvingDocument: "CV-DOSE-001",
      },
    ],
  };
}

test("committed synthetic fixtures are deterministic, synthetic and validate end to end", () => {
  const { outputs } = buildFixtureOutputs();
  for (const [relativePath, content] of outputs.entries()) {
    assert.equal(readFileSync(join(repositoryRoot, relativePath), "utf8"), content, relativePath);
  }

  assert.deepEqual(checkSyntheticFixtures({ root: repositoryRoot }), { ok: true, differences: [] });

  const result = validateClinicalDatasetRepository({ root: repositoryRoot });
  assert.equal(result.datasetCount, 2);
  const [grid, qa] = result.datasets;
  assert.equal(grid.datasetId, "synthetic-phantom-grid");
  assert.equal(grid.kind, "geometry");
  assert.equal(grid.classification, "synthetic");
  assert.equal(grid.containsPatientData, false);
  assert.equal(grid.toleranceStatus, "pending_approval");
  assert.equal(grid.releaseEligible, false);
  assert.equal(qa.datasetId, "synthetic-qa-array");
  assert.equal(qa.kind, "qa");
  assert.equal(qa.toleranceStatus, "none");
  assert.equal(qa.releaseEligible, false);

  // Independent oracle: recompute the digest directly from the committed manifest files.
  const manifest = loadManifest(repositoryRoot);
  const rows = manifest.files
    .map((file) => `${file.path}\0${file.size}\0${file.sha256}\n`)
    .sort()
    .join("");
  assert.equal(grid.digest.sha256, createHash("sha256").update(rows).digest("hex"));
  assert.equal(grid.digest.files, 1);
  assert.equal(grid.digest.size, 235);

  const fixture = readJson(repositoryRoot, geometryFixtureRelativePath);
  assert.equal(fixture.nonClinical, true);
  assert.equal(fixture.containsPatientData, false);
  assert.match(fixture.label, /SYNTHETIC-NON-CLINICAL/);
});

test("fixture generation is deterministic and check mode detects drift without writing", () => {
  withRepositoryCopy((root) => {
    const fixturePath = join(root, geometryFixtureRelativePath);
    writeFileSync(fixturePath, readFileSync(fixturePath, "utf8").replace("8", "9"));
    const drifted = checkSyntheticFixtures({ root });
    assert.equal(drifted.ok, false);
    assert.ok(drifted.differences.some((difference) => difference.includes(geometryFixtureRelativePath)));

    // --check must not repair the drift.
    assert.match(readFileSync(fixturePath, "utf8"), /"columns": 9/);

    generateSyntheticFixtures({ root });
    assert.deepEqual(checkSyntheticFixtures({ root }), { ok: true, differences: [] });
  });
});

test("synthetic repository manifests reject PHI, missing provenance, checksums and unapproved claims", () => {
  withRepositoryCopy((root) => {
    const base = loadManifest(root);

    const reject = (mutate, pattern) => {
      const manifest = structuredClone(base);
      mutate(manifest);
      assert.throws(
        () => validateDatasetManifest(manifest, { root, manifestPath: geometryManifestRelativePath }),
        pattern,
      );
    };

    reject((manifest) => delete manifest.provenance.license, /provenance\.license is required/);
    reject((manifest) => {
      manifest.containsPatientData = true;
    }, /containsPatientData must be false for repository datasets/);
    reject((manifest) => {
      manifest.classification = "clinical";
    }, /repository datasets must have classification 'synthetic'/);
    reject((manifest) => {
      manifest.storage.path = "../outside";
    }, /storage\.path must be a safe relative path/);
    reject((manifest) => {
      manifest.storage.path = "outside/data";
    }, /storage\.path must be inside tests\/clinical-regression\//);
    reject((manifest) => {
      manifest.schemaVersion = 2;
    }, /schemaVersion must be 1/);
    reject((manifest) => {
      manifest.kind = "video";
    }, /kind must be one of/);
    reject((manifest) => {
      manifest.files.push({ path: "another.json", size: 0, sha256: "0".repeat(64) });
    }, /files must be sorted by path/);
    reject((manifest) => {
      manifest.files[0].sha256 = "0".repeat(64);
    }, /checksum mismatch for phantom-grid\.json: manifest says 0{64}, actual [0-9a-f]{64}/);
    reject((manifest) => {
      manifest.files[0].size = 1;
    }, /size mismatch for phantom-grid\.json: manifest says 1, actual 235/);
    reject((manifest) => {
      manifest.expectedOutcomes[0].status = "approved";
    }, /expectedOutcomes\[0\]\.approvingDocument is required when status is approved/);
    reject((manifest) => {
      manifest.tolerances[0].status = "approved";
    }, /tolerances\[0\]\.approvingDocument is required when status is approved/);
    reject((manifest) => {
      manifest.tolerances[0].approvingDocument = "UNREVIEWED";
    }, /tolerances\[0\]\.approvingDocument must not be set while status is pending_approval/);
    reject((manifest) => {
      manifest.tolerances = "none";
    }, /tolerances must be an array/);
  });
});

test("manifest validation detects tampered content and unlisted files on disk", () => {
  withRepositoryCopy((root) => {
    const fixturePath = join(root, geometryFixtureRelativePath);
    writeFileSync(fixturePath, readFileSync(fixturePath, "utf8").replace("SYNTHETIC-NON-CLINICAL-GRID", "TAMPERED"));
    assert.throws(
      () => validateClinicalDatasetRepository({ root }),
      /files\[0\] checksum mismatch for phantom-grid\.json: manifest says [0-9a-f]{64}, actual [0-9a-f]{64}/,
    );

    // Even when the manifest is rewritten to match the changed content, the indexed digest
    // pins the old version and requires a new version for content changes.
    const rewritten = loadManifest(root);
    const content = readFileSync(fixturePath);
    rewritten.files[0].size = content.length;
    rewritten.files[0].sha256 = sha256Hex(content);
    writeJson(root, geometryManifestRelativePath, rewritten);
    assert.throws(
      () => validateClinicalDatasetRepository({ root }),
      /content digest mismatch: index expects sha256=[0-9a-f]{64} .*; content changes require a new dataset version/,
    );

    cpSync(join(repositoryRoot, datasetRoot), join(root, datasetRoot), { recursive: true });
    const extraPath = join(root, `${datasetRoot}/datasets/synthetic-qa-array/1.0.0/data/extra.json`);
    writeFileSync(extraPath, "{}\n");
    assert.throws(
      () => validateClinicalDatasetRepository({ root }),
      /unlisted file in dataset directory: .*extra\.json/,
    );
  });
});

test("controlled-artifact-store manifests enforce digest, approval and release eligibility rules", () => {
  const manifest = eligibleManifest();
  const descriptor = validateDatasetManifest(manifest);
  assert.equal(descriptor.releaseEligible, true);
  assert.equal(descriptor.toleranceStatus, "approved");

  const pending = structuredClone(manifest);
  pending.tolerances[0].status = "pending_approval";
  delete pending.tolerances[0].approvingDocument;
  assert.equal(validateDatasetManifest(pending).releaseEligible, false);

  const unapproved = structuredClone(manifest);
  delete unapproved.tolerances[0].approvingDocument;
  assert.throws(() => validateDatasetManifest(unapproved), /approvingDocument is required/);

  const wrongDigest = structuredClone(manifest);
  wrongDigest.storage.digest.sha256 = "f".repeat(64);
  assert.throws(() => validateDatasetManifest(wrongDigest), /storage\.digest mismatch/);

  const missingDigest = structuredClone(manifest);
  delete missingDigest.storage.digest;
  assert.throws(() => validateDatasetManifest(missingDigest), /storage\.digest is required/);

  const patientData = structuredClone(manifest);
  patientData.containsPatientData = true;
  assert.equal(validateDatasetManifest(patientData).containsPatientData, true);
  assert.equal(validateDatasetManifest(patientData).releaseEligible, true);
});

test("dataset index rejects duplicate versions, multiple active versions, unregistered manifests and metadata drift", () => {
  withRepositoryCopy((root) => {
    const index = readJson(root, indexRelativePath);
    const original = structuredClone(index);

    const rejectIndex = (mutate, pattern) => {
      const next = structuredClone(original);
      mutate(next);
      writeJson(root, indexRelativePath, next);
      assert.throws(() => validateClinicalDatasetRepository({ root }), pattern);
    };

    rejectIndex((value) => {
      value.datasets.push(structuredClone(value.datasets[0]));
    }, /duplicate dataset version in index: synthetic-phantom-grid@1\.0\.0/);

    rejectIndex((value) => {
      value.schemaVersion = 99;
    }, /index schemaVersion must be 1/);

    rejectIndex((value) => {
      value.datasets[0].digest.sha256 = "a".repeat(64);
    }, /content digest mismatch: index expects sha256=a{64}.*; content changes require a new dataset version/);

    rejectIndex((value) => {
      value.datasets[0].releaseEligible = true;
    }, /releaseEligible mismatch for synthetic-phantom-grid@1\.0\.0: index says true, manifest computes false/);

    rejectIndex((value) => {
      value.datasets[0].manifest = `${datasetRoot}/datasets/missing/1.0.0/manifest.json`;
    }, /manifest does not exist/);

    // Multiple active versions of one dataset are rejected.
    writeJson(root, indexRelativePath, original);
    const extraManifestPath = `${datasetRoot}/datasets/synthetic-phantom-grid/1.1.0/manifest.json`;
    const extraDataPath = `${datasetRoot}/datasets/synthetic-phantom-grid/1.1.0/data/phantom-grid.json`;
    writeJson(root, extraManifestPath, {
      ...loadManifest(root),
      version: "1.1.0",
      storage: {
        type: "repository",
        path: `${datasetRoot}/datasets/synthetic-phantom-grid/1.1.0/data`,
      },
    });
    cpSync(join(root, geometryFixtureRelativePath), join(root, extraDataPath));
    const withExtra = structuredClone(original);
    const extraDigest = computeDatasetDigest(loadManifest(root, extraManifestPath).files);
    withExtra.datasets.push({
      ...withExtra.datasets[0],
      version: "1.1.0",
      manifest: extraManifestPath,
      digest: extraDigest,
    });
    writeJson(root, indexRelativePath, withExtra);
    assert.throws(
      () => validateClinicalDatasetRepository({ root }),
      /multiple active versions \(1\.0\.0, 1\.1\.0\)/,
    );

    // A manifest present on disk but absent from the index is rejected.
    writeJson(root, indexRelativePath, original);
    const qaManifest = loadManifest(root, `${datasetRoot}/datasets/synthetic-qa-array/1.0.0/manifest.json`);
    writeJson(root, extraManifestPath, { ...qaManifest, datasetId: "synthetic-phantom-grid", version: "1.1.0" });
    assert.throws(
      () => validateClinicalDatasetRepository({ root }),
      /manifest .*synthetic-phantom-grid\/1\.1\.0\/manifest\.json is not listed in the dataset index/,
    );
  });
});

test("references CLI emits digest-pinned dataset references and validation CLI is fail-closed", () => {
  withRepositoryCopy((root) => {
    const outputPath = join(root, "artifacts", "dataset-references.json");
    const references = buildDatasetReferences({ root, generatedAt: "2026-12-31T00:00:00.000Z" });
    assert.equal(references.schemaVersion, 1);
    assert.equal(references.datasets.length, 2);

    const cli = spawnSync(
      process.execPath,
      [join(toolDirectory, "datasets.mjs"), "references", "--root", root, "--output", outputPath, "--generated-at", "2026-12-31T00:00:00.000Z"],
      { encoding: "utf8" },
    );
    assert.equal(cli.status, 0, cli.stderr);
    assert.deepEqual(readJson(root, "artifacts/dataset-references.json"), references);

    const validateCli = spawnSync(process.execPath, [join(toolDirectory, "datasets.mjs"), "validate", "--root", root], {
      encoding: "utf8",
    });
    assert.equal(validateCli.status, 0, validateCli.stderr);
    assert.equal(JSON.parse(validateCli.stdout).datasetCount, 2);

    const fixturePath = join(root, geometryFixtureRelativePath);
    writeFileSync(fixturePath, readFileSync(fixturePath, "utf8").replace("SYNTHETIC-NON-CLINICAL-GRID", "TAMPERED"));
    const failedCli = spawnSync(process.execPath, [join(toolDirectory, "datasets.mjs"), "validate", "--root", root], {
      encoding: "utf8",
    });
    assert.equal(failedCli.status, 1);
    assert.match(failedCli.stderr, /Clinical dataset validation failed: .*checksum mismatch/);
  });
});
