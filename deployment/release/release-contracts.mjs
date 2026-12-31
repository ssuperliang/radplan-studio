import { validateGateSummary } from "../../tools/ci/gates.mjs";
import { validateBuildMetadata } from "../../tools/ci/build-metadata.mjs";
import {
  DATASET_CLASSIFICATIONS,
  DATASET_KINDS,
  DATASET_STATUSES,
  TOLERANCE_STATUSES,
} from "../../tools/ci/datasets.mjs";

/**
 * Versioned release evidence contracts (T1.4.3, ADR-010): release manifest, provenance record
 * and dataset-reference bundle. Both assembly and the verifier use these validators so a
 * manifest that cannot be validated is never written or accepted.
 */
export const RELEASE_MANIFEST_SCHEMA_VERSION = 1;
export const PROVENANCE_SCHEMA_VERSION = 1;
export const DATASET_REFERENCES_SCHEMA_VERSION = 1;
export const RELEASE_SIGNATURE_ALGORITHM = "ed25519";
export const ARTIFACT_TYPES = ["file", "directory"];
export const PLATFORMS = ["any", "linux-x64", "linux-arm64", "windows-x64", "macos-arm64"];
export const ARTIFACT_KINDS = ["server", "web", "desktop", "container", "other"];
export const SBOM_NAMES = ["nuget", "npm", "container"];

const SHA256_PATTERN = /^[0-9a-f]{64}$/;
const IMAGE_DIGEST_PATTERN = /^sha256:[0-9a-f]{64}$/;
const COMMIT_PATTERN = /^[0-9a-f]{7,40}$/;
const SLUG_PATTERN = /^[a-z0-9][a-z0-9-]*$/;
const PUBLIC_KEY_ID_PATTERN = /^[A-Za-z0-9][A-Za-z0-9._-]*$/;

function isNonEmptyString(value) {
  return typeof value === "string" && value.trim().length > 0;
}

function isIsoTimestamp(value) {
  return typeof value === "string" && !Number.isNaN(Date.parse(value));
}

function isSafeRelativePath(value) {
  if (!isNonEmptyString(value) || value.startsWith("/") || value.includes("\\")) return false;
  return value.split("/").every((part) => part.length > 0 && part !== "." && part !== "..");
}

function validateEvidenceFile(entry, field, problems) {
  if (!entry || typeof entry !== "object" || Array.isArray(entry)) {
    problems.push(`${field} must be an object with path and sha256`);
    return;
  }
  if (!isSafeRelativePath(entry.path)) problems.push(`${field}.path must be a safe relative path`);
  if (!SHA256_PATTERN.test(entry.sha256 ?? "")) problems.push(`${field}.sha256 must be a lowercase SHA-256`);
}

function validateDigestObject(digest, field, problems) {
  if (!digest || typeof digest !== "object" || Array.isArray(digest)) {
    problems.push(`${field} is required`);
    return;
  }
  if (!SHA256_PATTERN.test(digest.sha256 ?? "")) problems.push(`${field}.sha256 must be a lowercase SHA-256`);
  if (!Number.isInteger(digest.size) || digest.size < 0) problems.push(`${field}.size must be a non-negative integer`);
  if (!Number.isInteger(digest.files) || digest.files < 0) problems.push(`${field}.files must be a non-negative integer`);
}

function validateSource(source, problems, field = "source") {
  if (!source || typeof source !== "object" || Array.isArray(source)) {
    problems.push(`${field} is required`);
    return;
  }
  if (typeof source.commit !== "string" || !COMMIT_PATTERN.test(source.commit)) {
    problems.push(`${field}.commit must be a 7-40 character hexadecimal SHA`);
  }
  if (!isNonEmptyString(source.ref)) problems.push(`${field}.ref is required`);
  if (source.tag !== null && typeof source.tag !== "string") problems.push(`${field}.tag must be a string or null`);
}

function validateToolchain(toolchain, problems, field = "toolchain") {
  if (!toolchain || typeof toolchain !== "object" || Array.isArray(toolchain)) {
    problems.push(`${field} must be an object`);
    return;
  }
  for (const [name, value] of Object.entries(toolchain)) {
    if (!isNonEmptyString(value)) problems.push(`${field}.${name} must be a non-empty string`);
  }
}

function validateLockfiles(lockfiles, problems, field = "lockfiles") {
  if (!lockfiles || typeof lockfiles !== "object" || Array.isArray(lockfiles) || Object.keys(lockfiles).length === 0) {
    problems.push(`${field} must record at least one pinned lockfile`);
    return;
  }
  for (const [name, entry] of Object.entries(lockfiles)) {
    if (!entry || typeof entry !== "object") {
      problems.push(`${field}.${name} must be an object`);
      continue;
    }
    if (!SHA256_PATTERN.test(entry.sha256 ?? "")) problems.push(`${field}.${name}.sha256 must be a lowercase SHA-256`);
    if (!Number.isInteger(entry.size) || entry.size < 0) problems.push(`${field}.${name}.size must be a non-negative integer`);
  }
}

function validateSbomReferences(sboms, problems, field = "sboms") {
  if (!Array.isArray(sboms) || sboms.length === 0) {
    problems.push(`${field} must be a non-empty array`);
    return;
  }
  const names = new Set();
  for (const [index, entry] of sboms.entries()) {
    if (!entry || typeof entry !== "object") {
      problems.push(`${field}[${index}] must be an object`);
      continue;
    }
    if (!SBOM_NAMES.includes(entry.name)) problems.push(`${field}[${index}].name is invalid: ${entry.name}`);
    else if (names.has(entry.name)) problems.push(`${field}[${index}].name is duplicated: ${entry.name}`);
    else names.add(entry.name);
    validateEvidenceFile(entry, `${field}[${index}]`, problems);
  }
  for (const required of SBOM_NAMES) {
    if (!names.has(required)) problems.push(`${field} is missing the '${required}' SBOM reference`);
  }
}

function validateContainerBinding(container, problems, field = "container") {
  if (!container || typeof container !== "object" || Array.isArray(container)) {
    problems.push(`${field} must bind the built image digest and smoke-test evidence`);
    return;
  }
  for (const key of ["image", "baseImage"]) {
    const value = container[key];
    if (!value || typeof value !== "object" || Array.isArray(value)) {
      problems.push(`${field}.${key} must record reference and digest`);
      continue;
    }
    if (!isNonEmptyString(value.reference)) problems.push(`${field}.${key}.reference is required`);
    if (typeof value.digest !== "string" || !IMAGE_DIGEST_PATTERN.test(value.digest)) {
      problems.push(`${field}.${key}.digest must be sha256:<64 lowercase hex>`);
    }
  }
  if (!container.smokeTest || container.smokeTest.status !== "passed" || container.smokeTest.endpoint !== "/health/live") {
    problems.push(`${field}.smokeTest must record status 'passed' for /health/live`);
  }
  validateEvidenceFile(container.evidence, `${field}.evidence`, problems);
}

function validateArtifacts(artifacts, problems) {
  if (!Array.isArray(artifacts) || artifacts.length === 0) {
    problems.push("artifacts must be a non-empty array");
    return;
  }
  const names = new Set();
  for (const [index, artifact] of artifacts.entries()) {
    const field = `artifacts[${index}]`;
    if (!artifact || typeof artifact !== "object" || Array.isArray(artifact)) {
      problems.push(`${field} must be an object`);
      continue;
    }
    if (typeof artifact.name !== "string" || !SLUG_PATTERN.test(artifact.name)) {
      problems.push(`${field}.name must be a lowercase slug`);
    } else if (names.has(artifact.name)) {
      problems.push(`${field}.name is duplicated: ${artifact.name}`);
    } else names.add(artifact.name);
    if (!ARTIFACT_KINDS.includes(artifact.kind)) problems.push(`${field}.kind must be one of ${ARTIFACT_KINDS.join(", ")}`);
    if (!PLATFORMS.includes(artifact.platform)) problems.push(`${field}.platform must be one of ${PLATFORMS.join(", ")}`);
    if (!ARTIFACT_TYPES.includes(artifact.type)) problems.push(`${field}.type must be file or directory`);
    if (!Number.isInteger(artifact.size) || artifact.size < 0) problems.push(`${field}.size must be a non-negative integer`);
    if (!Number.isInteger(artifact.files) || artifact.files < 0) problems.push(`${field}.files must be a non-negative integer`);
    if (!SHA256_PATTERN.test(artifact.sha256 ?? "")) problems.push(`${field}.sha256 must be a lowercase SHA-256`);
    if (!isSafeRelativePath(artifact.path)) problems.push(`${field}.path must be a safe relative path`);
    if (!Array.isArray(artifact.sboms) || artifact.sboms.some((name) => !SBOM_NAMES.includes(name))) {
      problems.push(`${field}.sboms must be an array of known SBOM names`);
    }
  }
}

export function validateDatasetReferences(references) {
  const problems = [];
  if (!references || typeof references !== "object" || Array.isArray(references)) {
    throw new Error("Dataset references must be a JSON object");
  }
  if (references.schemaVersion !== DATASET_REFERENCES_SCHEMA_VERSION) {
    problems.push(`schemaVersion must be ${DATASET_REFERENCES_SCHEMA_VERSION}`);
  }
  if (references.application !== "RadPlan Studio") problems.push("application must be 'RadPlan Studio'");
  if (!isIsoTimestamp(references.generatedAt)) problems.push("generatedAt must be a valid ISO-8601 timestamp");
  if (!Array.isArray(references.datasets)) {
    problems.push("datasets must be an array");
  } else {
    const seen = new Set();
    for (const [index, dataset] of references.datasets.entries()) {
      const field = `datasets[${index}]`;
      if (!dataset || typeof dataset !== "object" || Array.isArray(dataset)) {
        problems.push(`${field} must be an object`);
        continue;
      }
      if (typeof dataset.datasetId !== "string" || !SLUG_PATTERN.test(dataset.datasetId)) {
        problems.push(`${field}.datasetId must be a lowercase slug`);
      }
      if (!isNonEmptyString(dataset.version)) problems.push(`${field}.version is required`);
      const key = `${dataset.datasetId}@${dataset.version}`;
      if (seen.has(key)) problems.push(`${field} duplicates dataset reference ${key}`);
      seen.add(key);
      if (!DATASET_KINDS.includes(dataset.kind)) problems.push(`${field}.kind is invalid`);
      if (!DATASET_CLASSIFICATIONS.includes(dataset.classification)) problems.push(`${field}.classification is invalid`);
      if (typeof dataset.containsPatientData !== "boolean") problems.push(`${field}.containsPatientData must be boolean`);
      if (!isSafeRelativePath(dataset.manifest)) problems.push(`${field}.manifest must be a safe relative path`);
      validateDigestObject(dataset.digest, `${field}.digest`, problems);
      if (!DATASET_STATUSES.includes(dataset.status)) problems.push(`${field}.status is invalid`);
      if (!TOLERANCE_STATUSES.includes(dataset.toleranceStatus) && dataset.toleranceStatus !== "none") {
        problems.push(`${field}.toleranceStatus is invalid`);
      }
      if (typeof dataset.releaseEligible !== "boolean") problems.push(`${field}.releaseEligible must be boolean`);
    }
  }
  if (problems.length > 0) throw new Error(`Invalid dataset references: ${problems.join("; ")}`);
  return true;
}

export function validateReleaseManifest(manifest) {
  const problems = [];
  if (!manifest || typeof manifest !== "object" || Array.isArray(manifest)) {
    throw new Error("Release manifest must be a JSON object");
  }
  if (manifest.schemaVersion !== RELEASE_MANIFEST_SCHEMA_VERSION) {
    problems.push(`schemaVersion must be ${RELEASE_MANIFEST_SCHEMA_VERSION}`);
  }
  if (manifest.application !== "RadPlan Studio") problems.push("application must be 'RadPlan Studio'");
  if (!isNonEmptyString(manifest.version)) problems.push("version is required");
  if (!isIsoTimestamp(manifest.generatedAt)) problems.push("generatedAt must be a valid ISO-8601 timestamp");
  if (typeof manifest.releaseReady !== "boolean") problems.push("releaseReady must be boolean");

  const signature = manifest.signature;
  if (!signature || typeof signature !== "object" || Array.isArray(signature)) {
    problems.push("signature is required");
  } else if (signature.state === "signed") {
    if (signature.algorithm !== RELEASE_SIGNATURE_ALGORITHM) {
      problems.push(`signature.algorithm must be '${RELEASE_SIGNATURE_ALGORITHM}' when signed`);
    }
    if (typeof signature.publicKeyId !== "string" || !PUBLIC_KEY_ID_PATTERN.test(signature.publicKeyId)) {
      problems.push("signature.publicKeyId is required when signed");
    }
    if (!isSafeRelativePath(signature.detachedSignature)) {
      problems.push("signature.detachedSignature must be a safe relative path when signed");
    }
    if (manifest.releaseReady !== true) problems.push("a signed manifest must declare releaseReady true");
  } else if (signature.state === "unsigned") {
    if (!isNonEmptyString(signature.reason)) problems.push("signature.reason is required when unsigned");
    if (manifest.releaseReady !== false) problems.push("an unsigned manifest must declare releaseReady false");
  } else {
    problems.push("signature.state must be 'signed' or 'unsigned'");
  }

  validateSource(manifest.source, problems);
  validateToolchain(manifest.toolchain, problems);
  validateLockfiles(manifest.lockfiles, problems);
  validateArtifacts(manifest.artifacts, problems);
  validateContainerBinding(manifest.container, problems);

  if (!Array.isArray(manifest.datasets)) {
    problems.push("datasets must be an array");
  } else {
    for (const [index, dataset] of manifest.datasets.entries()) {
      const field = `datasets[${index}]`;
      if (!dataset || typeof dataset !== "object") {
        problems.push(`${field} must be an object`);
        continue;
      }
      if (typeof dataset.datasetId !== "string" || !SLUG_PATTERN.test(dataset.datasetId)) {
        problems.push(`${field}.datasetId must be a lowercase slug`);
      }
      if (!isNonEmptyString(dataset.version)) problems.push(`${field}.version is required`);
      if (!DATASET_KINDS.includes(dataset.kind)) problems.push(`${field}.kind is invalid`);
      if (!DATASET_CLASSIFICATIONS.includes(dataset.classification)) problems.push(`${field}.classification is invalid`);
      if (typeof dataset.containsPatientData !== "boolean") problems.push(`${field}.containsPatientData must be boolean`);
      validateDigestObject(dataset.digest, `${field}.digest`, problems);
      if (typeof dataset.releaseEligible !== "boolean") problems.push(`${field}.releaseEligible must be boolean`);
    }
  }

  const evidence = manifest.evidence;
  if (!evidence || typeof evidence !== "object" || Array.isArray(evidence)) {
    problems.push("evidence is required");
  } else {
    for (const key of ["buildMetadata", "gateSummary", "datasetReferences", "provenance", "checksums"]) {
      validateEvidenceFile(evidence[key], `evidence.${key}`, problems);
    }
    validateSbomReferences(evidence.sboms, problems, "evidence.sboms");
  }

  if (problems.length > 0) throw new Error(`Invalid release manifest: ${problems.join("; ")}`);
  return true;
}

export function validateProvenance(provenance) {
  const problems = [];
  if (!provenance || typeof provenance !== "object" || Array.isArray(provenance)) {
    throw new Error("Provenance record must be a JSON object");
  }
  if (provenance.schemaVersion !== PROVENANCE_SCHEMA_VERSION) {
    problems.push(`schemaVersion must be ${PROVENANCE_SCHEMA_VERSION}`);
  }
  if (provenance.application !== "RadPlan Studio") problems.push("application must be 'RadPlan Studio'");
  if (!isNonEmptyString(provenance.version)) problems.push("version is required");
  if (!isIsoTimestamp(provenance.generatedAt)) problems.push("generatedAt must be a valid ISO-8601 timestamp");

  const builder = provenance.builder;
  if (!builder || typeof builder !== "object" || Array.isArray(builder)) {
    problems.push("builder is required");
  } else {
    if (!isNonEmptyString(builder.identity)) problems.push("builder.identity is required");
    if (!isNonEmptyString(builder.workflow)) problems.push("builder.workflow is required");
  }

  validateSource(provenance.source, problems);
  validateToolchain(provenance.toolchain, problems);
  validateLockfiles(provenance.lockfiles, problems);
  validateArtifacts(provenance.artifacts, problems);
  validateContainerBinding(provenance.container, problems);

  const inputs = provenance.inputs;
  if (!inputs || typeof inputs !== "object" || Array.isArray(inputs)) {
    problems.push("inputs is required");
  } else {
    for (const key of ["buildMetadata", "gateSummary", "datasetReferences"]) {
      validateEvidenceFile(inputs[key], `inputs.${key}`, problems);
    }
  }
  validateSbomReferences(provenance.sboms, problems, "sboms");

  if (!Array.isArray(provenance.jobStatuses)) {
    problems.push("jobStatuses must be an array");
  } else {
    for (const [index, job] of provenance.jobStatuses.entries()) {
      if (!job || typeof job !== "object" || !isNonEmptyString(job.name) || !["executed", "not_available", "failed"].includes(job.status)) {
        problems.push(`jobStatuses[${index}] must have name and status executed|not_available|failed`);
      }
    }
  }

  if (problems.length > 0) throw new Error(`Invalid provenance record: ${problems.join("; ")}`);
  return true;
}

export { validateBuildMetadata, validateGateSummary };

/** Shared time/identity helpers for deterministic assembly in tests and CI. */
export function normalizeGeneratedAt(value) {
  const date = value === undefined ? new Date() : new Date(value);
  if (Number.isNaN(date.getTime())) throw new Error("generatedAt must be a valid ISO-8601 timestamp");
  return date.toISOString();
}
