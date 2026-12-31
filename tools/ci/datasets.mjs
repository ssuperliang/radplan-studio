import { createHash } from "node:crypto";
import {
  existsSync,
  lstatSync,
  mkdirSync,
  readdirSync,
  readFileSync,
  renameSync,
  writeFileSync,
} from "node:fs";
import { dirname, join, resolve } from "node:path";
import { pathToFileURL } from "node:url";

/**
 * Clinical test dataset governance (T1.4.4, ADR-010).
 *
 * A dataset manifest is an immutable, versioned declaration of one dataset: provenance,
 * synthetic/PHI-free classification, file checksums, expected outcomes and tolerance status.
 * Repository datasets must be self-generated synthetic, PHI-free fixtures; real/derived
 * datasets live in controlled artifact storage and are referenced by digest. The index pins
 * the digest of every dataset version so changing content under an existing version fails
 * validation until the version is bumped.
 */
export const DATASET_SCHEMA_VERSION = 1;
export const DEFAULT_DATASET_ROOT = "tests/clinical-regression";
export const DEFAULT_DATASET_INDEX = "tests/clinical-regression/dataset-index.json";
export const DATASET_KINDS = ["dicom", "geometry", "dose", "qa", "other"];
export const DATASET_CLASSIFICATIONS = ["synthetic", "derived", "clinical"];
export const TOLERANCE_STATUSES = ["approved", "pending_approval"];
export const EXPECTED_OUTCOME_STATUSES = ["synthetic", "pending_approval", "approved"];
export const DATASET_STATUSES = ["active", "retired"];

const SLUG_PATTERN = /^[a-z0-9][a-z0-9-]{2,63}$/;
const VERSION_PATTERN = /^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$/;
const SHA256_PATTERN = /^[0-9a-f]{64}$/;

export function sha256Hex(content) {
  return createHash("sha256").update(content).digest("hex");
}

function isNonEmptyString(value) {
  return typeof value === "string" && value.trim().length > 0;
}

function isSafeRelativePath(value) {
  if (!isNonEmptyString(value)) return false;
  if (value.startsWith("/") || value.includes("\\")) return false;
  const parts = value.split("/");
  return parts.every((part) => part.length > 0 && part !== "." && part !== "..");
}

function normalizePath(value) {
  return value.replace(/\\/g, "/");
}

function validateDateString(value) {
  return typeof value === "string" && !Number.isNaN(Date.parse(value));
}

/**
 * Deterministic digest over a dataset file list: SHA-256 over rows
 * `relative/path\0size\0sha256\n` sorted by path (same convention as tools/ci/digest.mjs).
 */
export function computeDatasetDigest(files) {
  const sorted = [...files].sort((left, right) => (left.path < right.path ? -1 : left.path > right.path ? 1 : 0));
  const hash = createHash("sha256");
  let size = 0;
  for (const file of sorted) {
    hash.update(`${file.path}\0${file.size}\0${file.sha256}\n`);
    size += file.size;
  }
  return { sha256: hash.digest("hex"), size, files: sorted.length };
}

function sameDigest(left, right) {
  return (
    left &&
    right &&
    left.sha256 === right.sha256 &&
    left.size === right.size &&
    left.files === right.files
  );
}

function describeDigest(digest) {
  if (!digest) return "missing digest";
  return `sha256=${digest.sha256} size=${digest.size} files=${digest.files}`;
}

function walkFiles(root, startDirectory) {
  const files = [];
  const visit = (directory, prefix) => {
    const entries = readdirSync(directory, { withFileTypes: true }).sort((left, right) =>
      left.name < right.name ? -1 : left.name > right.name ? 1 : 0,
    );
    for (const entry of entries) {
      const fullPath = join(directory, entry.name);
      const relativePath = prefix ? `${prefix}/${entry.name}` : entry.name;
      const stats = lstatSync(fullPath);
      if (stats.isSymbolicLink()) {
        throw new Error(`symbolic links are not permitted in datasets: ${relativePath}`);
      }
      if (stats.isDirectory()) visit(fullPath, relativePath);
      else if (stats.isFile()) files.push({ path: relativePath, fullPath, size: stats.size });
    }
  };
  visit(startDirectory, "");
  return files;
}

function findManifestFiles(root, datasetRoot, problems) {
  const start = join(root, datasetRoot);
  if (!existsSync(start)) return [];
  const discovered = [];
  try {
    for (const file of walkFiles(start, start)) {
      if (file.path === "manifest.json" || file.path.endsWith("/manifest.json")) {
        discovered.push(`${datasetRoot}/${file.path}`);
      }
    }
  } catch (error) {
    problems.push(error.message);
  }
  return discovered.sort();
}

function validateToleranceStatus(problems, tolerance, field) {
  if (!TOLERANCE_STATUSES.includes(tolerance.status)) {
    problems.push(`${field}.status must be one of ${TOLERANCE_STATUSES.join(", ")}`);
    return;
  }

  if (tolerance.status === "approved") {
    if (!isNonEmptyString(tolerance.approvingDocument)) {
      problems.push(`${field}.approvingDocument is required when status is approved`);
    }
  } else if (
    tolerance.approvingDocument !== undefined &&
    tolerance.approvingDocument !== null &&
    String(tolerance.approvingDocument).trim() !== ""
  ) {
    problems.push(`${field}.approvingDocument must not be set while status is pending_approval`);
  }
}

function validateFilesForRepository({ root, manifest, problems }) {
  const storageRelativePath = manifest.storage.path;
  const storageDirectory = join(root, storageRelativePath);
  if (!existsSync(storageDirectory) || !lstatSync(storageDirectory).isDirectory()) {
    problems.push(`storage.path does not exist as a directory: ${storageRelativePath}`);
    return;
  }

  let actualFiles;
  try {
    actualFiles = walkFiles(storageDirectory, storageDirectory);
  } catch (error) {
    problems.push(error.message);
    return;
  }

  const listedPaths = new Set();
  for (const [index, file] of manifest.files.entries()) {
    if (!isSafeRelativePath(file.path)) continue;
    listedPaths.add(file.path);
    const fullPath = join(storageDirectory, file.path);
    if (!existsSync(fullPath)) {
      problems.push(`files[${index}] is missing on disk: ${storageRelativePath}/${file.path}`);
      continue;
    }
    const content = readFileSync(fullPath);
    if (content.length !== file.size) {
      problems.push(
        `files[${index}] size mismatch for ${file.path}: manifest says ${file.size}, actual ${content.length}`,
      );
    }
    const actualDigest = sha256Hex(content);
    if (actualDigest !== file.sha256) {
      problems.push(
        `files[${index}] checksum mismatch for ${file.path}: manifest says ${file.sha256}, actual ${actualDigest}`,
      );
    }
  }

  for (const actual of actualFiles) {
    if (!listedPaths.has(actual.path)) {
      problems.push(`unlisted file in dataset directory: ${storageRelativePath}/${actual.path}`);
    }
  }
}

function collectManifestProblems(manifest, context = {}) {
  const problems = [];
  const {
    root = process.cwd(),
    manifestPath = "",
    datasetRoot = DEFAULT_DATASET_ROOT,
  } = context;

  if (!manifest || typeof manifest !== "object" || Array.isArray(manifest)) {
    return { problems: ["manifest must be a JSON object"], descriptor: null };
  }

  if (manifest.schemaVersion !== DATASET_SCHEMA_VERSION) {
    problems.push(
      `schemaVersion must be ${DATASET_SCHEMA_VERSION} (got ${JSON.stringify(manifest.schemaVersion)}); unsupported dataset manifest schema`,
    );
  }

  if (!isNonEmptyString(manifest.datasetId) || !SLUG_PATTERN.test(manifest.datasetId)) {
    problems.push("datasetId must be a lowercase slug (3-64 characters: a-z, 0-9, hyphen)");
  }
  if (!isNonEmptyString(manifest.version) || !VERSION_PATTERN.test(manifest.version)) {
    problems.push("version must be a semantic version such as 1.0.0");
  }
  if (!isNonEmptyString(manifest.title)) problems.push("title is required");
  if (!isNonEmptyString(manifest.description)) problems.push("description is required");
  if (!DATASET_KINDS.includes(manifest.kind)) {
    problems.push(`kind must be one of ${DATASET_KINDS.join(", ")}`);
  }
  if (!DATASET_CLASSIFICATIONS.includes(manifest.classification)) {
    problems.push(`classification must be one of ${DATASET_CLASSIFICATIONS.join(", ")}`);
  }
  if (typeof manifest.containsPatientData !== "boolean") {
    problems.push("containsPatientData must be a boolean");
  }

  const provenance = manifest.provenance;
  if (!provenance || typeof provenance !== "object" || Array.isArray(provenance)) {
    problems.push("provenance is required");
  } else {
    for (const field of ["source", "origin", "license", "consent"]) {
      if (!isNonEmptyString(provenance[field])) problems.push(`provenance.${field} is required`);
    }
    if (!validateDateString(provenance.createdAt)) {
      problems.push("provenance.createdAt must be a valid ISO-8601 timestamp");
    }
  }

  let storageType;
  const storage = manifest.storage;
  if (!storage || typeof storage !== "object" || Array.isArray(storage)) {
    problems.push("storage is required");
  } else {
    storageType = storage.type;
    if (storageType !== "repository" && storageType !== "controlled-artifact-store") {
      problems.push("storage.type must be 'repository' or 'controlled-artifact-store'");
    } else if (storageType === "repository") {
      if (!isSafeRelativePath(storage.path)) {
        problems.push("storage.path must be a safe relative path for repository storage");
      } else {
        const normalizedStoragePath = normalizePath(storage.path);
        if (!normalizedStoragePath.startsWith(`${datasetRoot}/`)) {
          problems.push(`storage.path must be inside ${datasetRoot}/ for repository storage`);
        }
      }
      if (manifest.containsPatientData !== false) {
        problems.push("containsPatientData must be false for repository datasets (no PHI in the repository)");
      }
      if (manifest.classification !== "synthetic") {
        problems.push("repository datasets must have classification 'synthetic'");
      }
      if (provenance && isNonEmptyString(provenance.source) && provenance.source !== "self-generated") {
        problems.push("provenance.source must be 'self-generated' for repository datasets");
      }
    } else {
      const digest = storage.digest;
      if (!digest || typeof digest !== "object" || Array.isArray(digest)) {
        problems.push("storage.digest is required for controlled-artifact-store datasets");
      } else {
        if (!SHA256_PATTERN.test(digest.sha256 ?? "")) {
          problems.push("storage.digest.sha256 must be a lowercase SHA-256");
        }
        if (!Number.isInteger(digest.size) || digest.size < 0) {
          problems.push("storage.digest.size must be a non-negative integer");
        }
        if (!Number.isInteger(digest.files) || digest.files < 0) {
          problems.push("storage.digest.files must be a non-negative integer");
        }
      }
    }
  }

  const files = [];
  if (!Array.isArray(manifest.files) || manifest.files.length === 0) {
    problems.push("files must be a non-empty array");
  } else {
    const seenPaths = new Set();
    let previousPath = "";
    for (const [index, file] of manifest.files.entries()) {
      if (!file || typeof file !== "object" || Array.isArray(file)) {
        problems.push(`files[${index}] must be an object`);
        continue;
      }
      if (!isSafeRelativePath(file.path)) {
        problems.push(`files[${index}].path must be a safe relative POSIX path`);
      } else {
        if (seenPaths.has(file.path)) problems.push(`files[${index}].path is duplicated: ${file.path}`);
        seenPaths.add(file.path);
        if (previousPath && file.path < previousPath) {
          problems.push("files must be sorted by path so dataset digests are deterministic");
        }
        previousPath = file.path;
      }
      if (!Number.isInteger(file.size) || file.size < 0) {
        problems.push(`files[${index}].size must be a non-negative integer`);
      }
      if (!SHA256_PATTERN.test(file.sha256 ?? "")) {
        problems.push(`files[${index}].sha256 must be a lowercase SHA-256`);
      }
      if (isSafeRelativePath(file.path) && Number.isInteger(file.size) && SHA256_PATTERN.test(file.sha256 ?? "")) {
        files.push({ path: file.path, size: file.size, sha256: file.sha256 });
      }
    }
  }

  if (!Array.isArray(manifest.expectedOutcomes) || manifest.expectedOutcomes.length === 0) {
    problems.push("expectedOutcomes must be a non-empty array");
  } else {
    const seenIds = new Set();
    for (const [index, outcome] of manifest.expectedOutcomes.entries()) {
      const field = `expectedOutcomes[${index}]`;
      if (!outcome || typeof outcome !== "object" || Array.isArray(outcome)) {
        problems.push(`${field} must be an object`);
        continue;
      }
      if (!isNonEmptyString(outcome.id)) problems.push(`${field}.id is required`);
      else if (seenIds.has(outcome.id)) problems.push(`${field}.id is duplicated: ${outcome.id}`);
      else seenIds.add(outcome.id);
      if (!isNonEmptyString(outcome.description)) problems.push(`${field}.description is required`);
      if (!isNonEmptyString(outcome.expected)) problems.push(`${field}.expected is required`);
      if (!EXPECTED_OUTCOME_STATUSES.includes(outcome.status)) {
        problems.push(`${field}.status must be one of ${EXPECTED_OUTCOME_STATUSES.join(", ")}`);
      }
      if (outcome.status === "synthetic" && manifest.classification !== "synthetic") {
        problems.push(`${field}.status 'synthetic' is only valid for synthetic datasets`);
      }
      if (outcome.status === "approved") {
        if (!isNonEmptyString(outcome.approvingDocument)) {
          problems.push(`${field}.approvingDocument is required when status is approved`);
        }
      } else if (
        outcome.approvingDocument !== undefined &&
        outcome.approvingDocument !== null &&
        String(outcome.approvingDocument).trim() !== ""
      ) {
        problems.push(`${field}.approvingDocument must not be set unless status is approved`);
      }
    }
  }

  if (!Array.isArray(manifest.tolerances)) {
    problems.push("tolerances must be an array (use [] when no tolerance applies)");
  } else {
    const seenIds = new Set();
    for (const [index, tolerance] of manifest.tolerances.entries()) {
      const field = `tolerances[${index}]`;
      if (!tolerance || typeof tolerance !== "object" || Array.isArray(tolerance)) {
        problems.push(`${field} must be an object`);
        continue;
      }
      if (!isNonEmptyString(tolerance.id)) problems.push(`${field}.id is required`);
      else if (seenIds.has(tolerance.id)) problems.push(`${field}.id is duplicated: ${tolerance.id}`);
      else seenIds.add(tolerance.id);
      if (!isNonEmptyString(tolerance.metric)) problems.push(`${field}.metric is required`);
      if (tolerance.description !== undefined && !isNonEmptyString(tolerance.description)) {
        problems.push(`${field}.description must be a non-empty string when present`);
      }
      if (tolerance.value !== undefined && (typeof tolerance.value !== "number" || !Number.isFinite(tolerance.value))) {
        problems.push(`${field}.value must be a finite number when present`);
      }
      if (tolerance.unit !== undefined && !isNonEmptyString(tolerance.unit)) {
        problems.push(`${field}.unit must be a non-empty string when present`);
      }
      validateToleranceStatus(problems, tolerance, field);
    }
  }

  if (problems.length > 0) {
    return { problems, descriptor: null };
  }

  const computedDigest = computeDatasetDigest(files);

  if (storageType === "controlled-artifact-store") {
    if (!sameDigest(storage.digest, computedDigest)) {
      problems.push(
        `storage.digest mismatch: manifest says ${describeDigest(storage.digest)}, computed ${describeDigest(computedDigest)}`,
      );
    }
  } else if (storageType === "repository" && root && !context.skipFileChecks) {
    validateFilesForRepository({ root, manifest: { ...manifest, files }, problems });
  }

  if (problems.length > 0) {
    return { problems, descriptor: null };
  }

  const toleranceStatuses = manifest.tolerances.map((tolerance) => tolerance.status);
  const outcomeStatuses = manifest.expectedOutcomes.map((outcome) => outcome.status);
  const toleranceStatus = toleranceStatuses.includes("pending_approval")
    ? "pending_approval"
    : toleranceStatuses.length === 0
      ? "none"
      : "approved";

  // Synthetic fixtures validate the governance framework but can never back a clinical
  // release claim. A dataset becomes release-eligible only when it is a non-synthetic
  // controlled-storage dataset with every expected outcome and tolerance explicitly approved.
  const releaseEligible =
    manifest.classification !== "synthetic" &&
    storageType === "controlled-artifact-store" &&
    outcomeStatuses.length > 0 &&
    outcomeStatuses.every((status) => status === "approved") &&
    toleranceStatuses.every((status) => status === "approved");

  const normalizedManifestPath = manifestPath ? normalizePath(manifestPath) : "";

  return {
    problems: [],
    descriptor: {
      datasetId: manifest.datasetId,
      version: manifest.version,
      kind: manifest.kind,
      classification: manifest.classification,
      containsPatientData: manifest.containsPatientData,
      manifest: normalizedManifestPath,
      digest: computedDigest,
      toleranceStatus,
      releaseEligible,
    },
  };
}

export function validateDatasetManifest(manifest, context = {}) {
  const { problems, descriptor } = collectManifestProblems(manifest, context);
  const label = context.manifestPath ? normalizePath(context.manifestPath) : "(in-memory manifest)";
  if (problems.length > 0) {
    throw new Error(`Invalid dataset manifest ${label}: ${problems.join("; ")}`);
  }
  return descriptor;
}

function validateIndexEntry(entry, index, problems, context) {
  const field = `datasets[${index}]`;
  if (!entry || typeof entry !== "object" || Array.isArray(entry)) {
    problems.push(`${field} must be an object`);
    return;
  }

  if (!isNonEmptyString(entry.datasetId)) problems.push(`${field}.datasetId is required`);
  if (!isNonEmptyString(entry.version)) problems.push(`${field}.version is required`);
  if (!DATASET_STATUSES.includes(entry.status)) {
    problems.push(`${field}.status must be one of ${DATASET_STATUSES.join(", ")}`);
  }
  if (!isSafeRelativePath(entry.manifest) || !entry.manifest.endsWith(".json")) {
    problems.push(`${field}.manifest must be a safe relative path to a manifest.json file`);
  } else if (!normalizePath(entry.manifest).startsWith(`${context.datasetRoot}/`)) {
    problems.push(`${field}.manifest must be inside ${context.datasetRoot}/`);
  }

  const digest = entry.digest;
  if (!digest || typeof digest !== "object" || Array.isArray(digest)) {
    problems.push(`${field}.digest is required`);
  } else {
    if (!SHA256_PATTERN.test(digest.sha256 ?? "")) {
      problems.push(`${field}.digest.sha256 must be a lowercase SHA-256`);
    }
    if (!Number.isInteger(digest.size) || digest.size < 0) {
      problems.push(`${field}.digest.size must be a non-negative integer`);
    }
    if (!Number.isInteger(digest.files) || digest.files < 0) {
      problems.push(`${field}.digest.files must be a non-negative integer`);
    }
  }
}

/**
 * Validates the repository dataset registry end to end:
 * - index schema, active-version uniqueness and duplicate detection
 * - every manifest listed in the index exists, passes manifest validation and matches the
 *   indexed digest (content change under an existing version is rejected)
 * - every manifest on disk is listed in the index (no unregistered datasets)
 * - index metadata (kind/classification/containsPatientData/releaseEligible/toleranceStatus)
 *   agrees with the manifest
 */
export function validateClinicalDatasetRepository(options = {}) {
  const root = resolve(options.root ?? process.cwd());
  const datasetRoot = options.datasetRoot ?? DEFAULT_DATASET_ROOT;
  const indexFile = options.indexFile ?? DEFAULT_DATASET_INDEX;
  const indexPath = join(root, indexFile);
  const problems = [];

  if (!existsSync(indexPath)) {
    throw new Error(`Clinical dataset validation failed: dataset index not found: ${indexFile}`);
  }

  let index;
  try {
    index = JSON.parse(readFileSync(indexPath, "utf8"));
  } catch (error) {
    throw new Error(`Clinical dataset validation failed: unable to parse ${indexFile}: ${error.message}`);
  }

  if (!index || typeof index !== "object" || Array.isArray(index)) {
    throw new Error(`Clinical dataset validation failed: ${indexFile} must be a JSON object`);
  }
  if (index.schemaVersion !== DATASET_SCHEMA_VERSION) {
    problems.push(
      `index schemaVersion must be ${DATASET_SCHEMA_VERSION} (got ${JSON.stringify(index.schemaVersion)})`,
    );
  }
  if (!Array.isArray(index.datasets)) {
    problems.push("index datasets must be an array");
  }

  const entries = Array.isArray(index.datasets) ? index.datasets : [];
  const seenVersions = new Set();
  const activeVersionsByDataset = new Map();
  const listedManifests = new Set();
  const descriptors = [];

  for (const [position, entry] of entries.entries()) {
    validateIndexEntry(entry, position, problems, { datasetRoot });
    if (!entry || typeof entry !== "object") continue;

    const manifestRelativePath = isNonEmptyString(entry.manifest) ? normalizePath(entry.manifest) : "";
    const versionKey = `${entry.datasetId}@${entry.version}`;
    if (isNonEmptyString(entry.datasetId) && isNonEmptyString(entry.version)) {
      if (seenVersions.has(versionKey)) {
        problems.push(`duplicate dataset version in index: ${versionKey}`);
      }
      seenVersions.add(versionKey);
    }

    if (entry.status === "active" && isNonEmptyString(entry.datasetId)) {
      const activeVersions = activeVersionsByDataset.get(entry.datasetId) ?? [];
      activeVersions.push(entry.version);
      activeVersionsByDataset.set(entry.datasetId, activeVersions);
    }

    if (!manifestRelativePath) continue;
    listedManifests.add(manifestRelativePath);

    const manifestFullPath = join(root, manifestRelativePath);
    if (!existsSync(manifestFullPath)) {
      problems.push(`datasets[${position}].manifest does not exist: ${manifestRelativePath}`);
      continue;
    }

    let manifest;
    try {
      manifest = JSON.parse(readFileSync(manifestFullPath, "utf8"));
    } catch (error) {
      problems.push(`datasets[${position}].manifest is not valid JSON (${manifestRelativePath}): ${error.message}`);
      continue;
    }

    const result = collectManifestProblems(manifest, {
      root,
      manifestPath: manifestRelativePath,
      datasetRoot,
    });
    if (result.problems.length > 0) {
      problems.push(`manifest ${manifestRelativePath}: ${result.problems.join("; ")}`);
      continue;
    }

    const descriptor = result.descriptor;
    if (descriptor.datasetId !== entry.datasetId) {
      problems.push(
        `datasets[${position}] datasetId mismatch: index says ${entry.datasetId}, manifest says ${descriptor.datasetId}`,
      );
    }
    if (descriptor.version !== entry.version) {
      problems.push(
        `datasets[${position}] version mismatch: index says ${entry.version}, manifest says ${descriptor.version}`,
      );
    }

    for (const field of ["kind", "classification", "containsPatientData", "releaseEligible", "toleranceStatus"]) {
      if (entry[field] !== undefined && entry[field] !== descriptor[field]) {
        problems.push(
          `datasets[${position}] ${field} mismatch for ${descriptor.datasetId}@${descriptor.version}: index says ${JSON.stringify(entry[field])}, manifest computes ${JSON.stringify(descriptor[field])}`,
        );
      }
    }

    if (!sameDigest(entry.digest, descriptor.digest)) {
      problems.push(
        `dataset ${descriptor.datasetId}@${descriptor.version} content digest mismatch: index expects ${describeDigest(entry.digest)}, computed ${describeDigest(descriptor.digest)}; content changes require a new dataset version`,
      );
    }

    descriptors.push({
      datasetId: descriptor.datasetId,
      version: descriptor.version,
      kind: descriptor.kind,
      classification: descriptor.classification,
      containsPatientData: descriptor.containsPatientData,
      manifest: descriptor.manifest,
      digest: descriptor.digest,
      status: entry.status,
      toleranceStatus: descriptor.toleranceStatus,
      releaseEligible: descriptor.releaseEligible,
    });
  }

  for (const [datasetId, versions] of activeVersionsByDataset.entries()) {
    if (versions.length > 1) {
      problems.push(
        `dataset ${datasetId} has multiple active versions (${versions.join(", ")}); retire the previous version before activating another`,
      );
    }
  }

  for (const discovered of findManifestFiles(root, datasetRoot, problems)) {
    if (!listedManifests.has(discovered)) {
      problems.push(`manifest ${discovered} is not listed in the dataset index`);
    }
  }

  if (problems.length > 0) {
    throw new Error(`Clinical dataset validation failed: ${problems.join("; ")}`);
  }

  descriptors.sort((left, right) => {
    if (left.datasetId !== right.datasetId) return left.datasetId < right.datasetId ? -1 : 1;
    return left.version < right.version ? -1 : left.version > right.version ? 1 : 0;
  });

  return { datasetCount: descriptors.length, datasets: descriptors };
}

export function buildDatasetReferences({ root = process.cwd(), generatedAt = new Date().toISOString() } = {}) {
  const validation = validateClinicalDatasetRepository({ root });
  return {
    schemaVersion: 1,
    application: "RadPlan Studio",
    generatedAt: new Date(generatedAt).toISOString(),
    datasets: validation.datasets,
  };
}

export function writeJsonAtomically(filePath, data) {
  const directory = dirname(filePath);
  mkdirSync(directory, { recursive: true });
  const temporaryPath = `${filePath}.${process.pid}.tmp`;
  writeFileSync(temporaryPath, `${JSON.stringify(data, null, 2)}\n`, "utf8");
  renameSync(temporaryPath, filePath);
}

function parseCliArguments(argv) {
  const command = argv[0];
  if (command !== "validate" && command !== "references") {
    throw new Error(
      "Usage: datasets.mjs <validate|references> [--root <dir>] [--output <file>] [--generated-at <iso>]",
    );
  }

  const options = { command };
  for (let index = 1; index < argv.length; index += 1) {
    const flag = argv[index];
    const value = argv[index + 1];
    if (value === undefined || value.startsWith("--")) throw new Error(`Missing value for ${flag}`);
    index += 1;
    if (flag === "--root") options.root = value;
    else if (flag === "--output") options.output = value;
    else if (flag === "--generated-at") options.generatedAt = value;
    else throw new Error(`Unknown argument: ${flag}`);
  }

  return options;
}

const invokedDirectly = process.argv[1] !== undefined && import.meta.url === pathToFileURL(process.argv[1]).href;
if (invokedDirectly) {
  try {
    const options = parseCliArguments(process.argv.slice(2));
    const root = resolve(options.root ?? process.cwd());
    if (options.command === "validate") {
      const result = validateClinicalDatasetRepository({ root });
      console.log(JSON.stringify(result, null, 2));
    } else {
      if (!options.output) throw new Error("--output is required for references");
      const references = buildDatasetReferences({ root, generatedAt: options.generatedAt });
      writeJsonAtomically(resolve(options.output), references);
      console.log(`Dataset references written (${references.datasets.length} dataset(s)): ${options.output}`);
    }
  } catch (error) {
    console.error(`datasets: ${error.message}`);
    process.exitCode = 1;
  }
}
