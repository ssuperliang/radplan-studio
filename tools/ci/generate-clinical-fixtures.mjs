import { existsSync, lstatSync, mkdirSync, readdirSync, readFileSync, renameSync, writeFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { pathToFileURL } from "node:url";
import { DATASET_SCHEMA_VERSION, DEFAULT_DATASET_ROOT, computeDatasetDigest, sha256Hex, validateDatasetManifest } from "./datasets.mjs";

/**
 * Deterministic generator for the synthetic, PHI-free clinical-regression fixtures governed by
 * T1.4.4. Running the script writes the fixture files, manifests and dataset index; `--check`
 * verifies the committed files match deterministic generation without writing anything.
 *
 * No real patient data, no clinical expected results and no clinical tolerances are produced.
 * Every fixture is labelled synthetic/non-clinical and carries a pending_approval placeholder
 * tolerance where relevant so it can never back a clinical release-gate claim.
 */
const GENERATED_AT = "2026-12-31T00:00:00.000Z";

function fixtureDefinitions() {
  return [
    {
      datasetId: "synthetic-phantom-grid",
      version: "1.0.0",
      title: "Synthetic 8x8 phantom grid",
      description:
        "Self-generated synthetic grid fixture used to validate dataset governance, checksums and index immutability. Not clinical data; contains no patient information.",
      kind: "geometry",
      files: {
        "phantom-grid.json": `${JSON.stringify(
          {
            kind: "synthetic-geometry-grid",
            nonClinical: true,
            containsPatientData: false,
            label: "SYNTHETIC-NON-CLINICAL-GRID",
            columns: 8,
            rows: 8,
            spacingMm: [1, 1],
            originMm: [0, 0],
          },
          null,
          2,
        )}\n`,
      },
      expectedOutcomes: [
        {
          id: "EO-GRID-01",
          description: "Synthetic grid declares 8 columns and 8 rows",
          expected: "columns=8, rows=8",
          status: "synthetic",
        },
        {
          id: "EO-GRID-02",
          description: "Synthetic grid origin is 0,0 with 1 mm spacing",
          expected: "originMm=[0,0], spacingMm=[1,1]",
          status: "synthetic",
        },
      ],
      tolerances: [
        {
          id: "TOL-SYN-01",
          metric: "phantom grid extent",
          description:
            "Placeholder only: clinical numerical tolerances are owned by F4.3/F4.5 and are not approved here.",
          status: "pending_approval",
          approvingDocument: null,
        },
      ],
    },
    {
      datasetId: "synthetic-qa-array",
      version: "1.0.0",
      title: "Synthetic 4x4 QA array",
      description:
        "Self-generated synthetic QA array fixture used to validate dataset governance for qa-kind datasets. Not clinical data; contains no patient information.",
      kind: "qa",
      files: {
        "qa-array.json": `${JSON.stringify(
          {
            kind: "synthetic-qa-array",
            nonClinical: true,
            containsPatientData: false,
            label: "SYNTHETIC-NON-CLINICAL-QA-ARRAY",
            columns: 4,
            rows: 4,
            values: Array.from({ length: 16 }, (_, index) => ((index % 7) - 3) * 0.5),
          },
          null,
          2,
        )}\n`,
      },
      expectedOutcomes: [
        {
          id: "EO-QA-01",
          description: "Synthetic QA array contains 16 deterministic entries",
          expected: "rows=4, columns=4, entries=16",
          status: "synthetic",
        },
      ],
      tolerances: [],
    },
  ];
}

function buildManifest(definition) {
  const fileEntries = Object.keys(definition.files)
    .sort()
    .map((name) => {
      const content = Buffer.from(definition.files[name], "utf8");
      return { path: name, size: content.length, sha256: sha256Hex(content) };
    });
  const storagePath = `${DEFAULT_DATASET_ROOT}/datasets/${definition.datasetId}/${definition.version}/data`;

  return {
    schemaVersion: DATASET_SCHEMA_VERSION,
    datasetId: definition.datasetId,
    version: definition.version,
    title: definition.title,
    description: definition.description,
    kind: definition.kind,
    classification: "synthetic",
    containsPatientData: false,
    provenance: {
      source: "self-generated",
      origin: "tools/ci/generate-clinical-fixtures.mjs",
      createdAt: GENERATED_AT,
      license: "CC0-1.0",
      consent: "not-applicable-no-patient-data",
    },
    storage: {
      type: "repository",
      path: storagePath,
    },
    files: fileEntries,
    expectedOutcomes: definition.expectedOutcomes,
    tolerances: definition.tolerances,
  };
}

/**
 * Builds the complete deterministic output map (relative repository path -> file content) for
 * the synthetic fixtures, manifests and dataset index.
 */
export function buildFixtureOutputs() {
  const definitions = fixtureDefinitions();
  const outputs = new Map();
  const indexEntries = [];

  for (const definition of definitions) {
    const manifest = buildManifest(definition);
    const manifestRelativePath = `${DEFAULT_DATASET_ROOT}/datasets/${definition.datasetId}/${definition.version}/manifest.json`;
    const descriptor = validateDatasetManifest(manifest, {
      manifestPath: manifestRelativePath,
      skipFileChecks: true,
    });

    for (const [name, content] of Object.entries(definition.files)) {
      outputs.set(`${DEFAULT_DATASET_ROOT}/datasets/${definition.datasetId}/${definition.version}/data/${name}`, content);
    }
    outputs.set(manifestRelativePath, `${JSON.stringify(manifest, null, 2)}\n`);

    indexEntries.push({
      datasetId: descriptor.datasetId,
      version: descriptor.version,
      kind: descriptor.kind,
      manifest: descriptor.manifest,
      status: "active",
      classification: descriptor.classification,
      containsPatientData: descriptor.containsPatientData,
      toleranceStatus: descriptor.toleranceStatus,
      releaseEligible: descriptor.releaseEligible,
      digest: computeDatasetDigest(manifest.files),
    });
  }

  indexEntries.sort((left, right) => {
    if (left.datasetId !== right.datasetId) return left.datasetId < right.datasetId ? -1 : 1;
    return left.version < right.version ? -1 : left.version > right.version ? 1 : 0;
  });

  outputs.set(
    `${DEFAULT_DATASET_ROOT}/dataset-index.json`,
    `${JSON.stringify({ schemaVersion: DATASET_SCHEMA_VERSION, datasets: indexEntries }, null, 2)}\n`,
  );

  return { outputs, index: { schemaVersion: DATASET_SCHEMA_VERSION, datasets: indexEntries } };
}

function listExistingGeneratedFiles(root) {
  const generated = [];
  const visit = (directory, prefix) => {
    if (!existsSync(directory)) return;
    for (const entry of readdirSync(directory, { withFileTypes: true })) {
      const fullPath = join(directory, entry.name);
      const relativePath = `${prefix}/${entry.name}`;
      const stats = lstatSync(fullPath);
      if (stats.isSymbolicLink()) throw new Error(`symbolic links are not permitted in fixtures: ${relativePath}`);
      if (stats.isDirectory()) visit(fullPath, relativePath);
      else if (stats.isFile()) generated.push(relativePath);
    }
  };
  visit(join(root, DEFAULT_DATASET_ROOT, "datasets"), `${DEFAULT_DATASET_ROOT}/datasets`);
  const indexPath = `${DEFAULT_DATASET_ROOT}/dataset-index.json`;
  if (existsSync(join(root, indexPath)) && !generated.includes(indexPath)) generated.push(indexPath);
  return generated.sort();
}

function writeTextAtomically(filePath, content) {
  mkdirSync(dirname(filePath), { recursive: true });
  const temporaryPath = `${filePath}.${process.pid}.tmp`;
  writeFileSync(temporaryPath, content, "utf8");
  renameSync(temporaryPath, filePath);
}

export function generateSyntheticFixtures({ root = process.cwd() } = {}) {
  const resolvedRoot = resolve(root);
  const { outputs } = buildFixtureOutputs();
  for (const [relativePath, content] of outputs.entries()) {
    writeTextAtomically(join(resolvedRoot, relativePath), content);
  }
  return [...outputs.keys()].sort();
}

export function checkSyntheticFixtures({ root = process.cwd() } = {}) {
  const resolvedRoot = resolve(root);
  const { outputs } = buildFixtureOutputs();
  const differences = [];
  const expectedPaths = [...outputs.keys()].sort();

  for (const relativePath of expectedPaths) {
    const fullPath = join(resolvedRoot, relativePath);
    if (!existsSync(fullPath)) {
      differences.push(`missing generated fixture file: ${relativePath}`);
      continue;
    }
    const actual = readFileSync(fullPath, "utf8");
    if (actual !== outputs.get(relativePath)) {
      differences.push(`generated fixture file differs from deterministic output: ${relativePath}`);
    }
  }

  for (const existing of listExistingGeneratedFiles(resolvedRoot)) {
    if (!outputs.has(existing)) differences.push(`unexpected file in generated fixture tree: ${existing}`);
  }

  return { ok: differences.length === 0, differences };
}

function parseCliArguments(argv) {
  const options = { check: false };
  for (let index = 0; index < argv.length; index += 1) {
    const flag = argv[index];
    if (flag === "--check") {
      options.check = true;
      continue;
    }
    const value = argv[index + 1];
    if (value === undefined || value.startsWith("--")) throw new Error(`Missing value for ${flag}`);
    index += 1;
    if (flag === "--root") options.root = value;
    else throw new Error(`Unknown argument: ${flag}`);
  }
  return options;
}

const invokedDirectly = process.argv[1] !== undefined && import.meta.url === pathToFileURL(process.argv[1]).href;
if (invokedDirectly) {
  try {
    const options = parseCliArguments(process.argv.slice(2));
    const root = resolve(options.root ?? process.cwd());
    if (options.check) {
      const result = checkSyntheticFixtures({ root });
      if (!result.ok) {
        for (const difference of result.differences) console.error(`fixtures: ${difference}`);
        console.error("fixtures: committed synthetic fixtures are stale; run node tools/ci/generate-clinical-fixtures.mjs");
        process.exitCode = 1;
      } else {
        console.log("Synthetic clinical fixtures match deterministic generation.");
      }
    } else {
      const files = generateSyntheticFixtures({ root });
      console.log(`Generated ${files.length} synthetic fixture file(s) under ${DEFAULT_DATASET_ROOT}.`);
    }
  } catch (error) {
    console.error(`fixtures: ${error.message}`);
    process.exitCode = 1;
  }
}
