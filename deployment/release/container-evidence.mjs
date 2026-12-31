import { mkdirSync, renameSync, writeFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { pathToFileURL } from "node:url";

/**
 * Container image build evidence (T1.4.3): records the immutable digest of the image that the
 * release-candidate `container` job actually built and smoke-tested, together with the resolved
 * digest of the base image it was built from. The container SBOM and the release manifest bind
 * to these digests; a mutable tag alone is never accepted as container evidence.
 */
export const CONTAINER_EVIDENCE_SCHEMA_VERSION = 1;
export const CONTAINER_SMOKE_ENDPOINT = "/health/live";
const IMAGE_DIGEST_PATTERN = /^sha256:[0-9a-f]{64}$/;
const COMMIT_PATTERN = /^[0-9a-f]{7,40}$/;

export function validateContainerEvidence(evidence) {
  const problems = [];
  if (!evidence || typeof evidence !== "object" || Array.isArray(evidence)) {
    throw new Error("Container image evidence must be a JSON object");
  }
  if (evidence.schemaVersion !== CONTAINER_EVIDENCE_SCHEMA_VERSION) {
    problems.push(`schemaVersion must be ${CONTAINER_EVIDENCE_SCHEMA_VERSION}`);
  }
  if (typeof evidence.version !== "string" || evidence.version.trim().length === 0) {
    problems.push("version is required");
  }
  if (typeof evidence.commit !== "string" || !COMMIT_PATTERN.test(evidence.commit)) {
    problems.push("commit must be a 7-40 character hexadecimal SHA");
  }
  if (typeof evidence.builtAt !== "string" || Number.isNaN(Date.parse(evidence.builtAt))) {
    problems.push("builtAt must be an ISO-8601 timestamp");
  }
  for (const field of ["image", "baseImage"]) {
    const value = evidence[field];
    if (!value || typeof value !== "object" || Array.isArray(value)) {
      problems.push(`${field} must record reference and digest`);
      continue;
    }
    if (typeof value.reference !== "string" || value.reference.trim().length === 0) {
      problems.push(`${field}.reference is required`);
    }
    if (typeof value.digest !== "string" || !IMAGE_DIGEST_PATTERN.test(value.digest)) {
      problems.push(`${field}.digest must be sha256:<64 lowercase hex>`);
    }
  }
  if (
    !evidence.smokeTest ||
    evidence.smokeTest.status !== "passed" ||
    evidence.smokeTest.endpoint !== CONTAINER_SMOKE_ENDPOINT
  ) {
    problems.push(`smokeTest must record status 'passed' for ${CONTAINER_SMOKE_ENDPOINT}`);
  }
  if (!evidence.workflow || typeof evidence.workflow !== "object" || Array.isArray(evidence.workflow)) {
    problems.push("workflow must record runId and runAttempt");
  } else {
    if (typeof evidence.workflow.runId !== "string" || evidence.workflow.runId.length === 0) {
      problems.push("workflow.runId is required");
    }
    if (!Number.isInteger(evidence.workflow.runAttempt) || evidence.workflow.runAttempt < 1) {
      problems.push("workflow.runAttempt must be a positive integer");
    }
  }
  if (problems.length > 0) throw new Error(`Invalid container image evidence: ${problems.join("; ")}`);
  return true;
}

export function createContainerEvidence({
  version,
  image,
  imageDigest,
  baseImage,
  baseImageDigest,
  commit,
  runId,
  runAttempt,
  builtAt,
  smokeEndpoint = CONTAINER_SMOKE_ENDPOINT,
}) {
  const evidence = {
    schemaVersion: CONTAINER_EVIDENCE_SCHEMA_VERSION,
    version,
    commit,
    builtAt: builtAt ?? new Date().toISOString(),
    image: { reference: image, digest: imageDigest },
    baseImage: { reference: baseImage, digest: baseImageDigest },
    smokeTest: { status: "passed", endpoint: smokeEndpoint },
    workflow: { runId, runAttempt: Number(runAttempt) },
  };
  validateContainerEvidence(evidence);
  return evidence;
}

function parseCliArguments(argv) {
  const options = {};
  for (let index = 0; index < argv.length; index += 1) {
    const flag = argv[index];
    const value = argv[index + 1];
    if (!flag.startsWith("--") || value === undefined || value.startsWith("--")) {
      throw new Error(`Invalid argument: ${flag}`);
    }
    options[flag.slice(2)] = value;
    index += 1;
  }
  return options;
}

const invokedDirectly = process.argv[1] !== undefined && import.meta.url === pathToFileURL(process.argv[1]).href;
if (invokedDirectly) {
  try {
    const options = parseCliArguments(process.argv.slice(2));
    for (const name of [
      "output",
      "version",
      "image",
      "image-digest",
      "base-image",
      "base-image-digest",
      "commit",
      "run-id",
      "run-attempt",
    ]) {
      if (!options[name]) throw new Error(`Missing --${name}`);
    }
    const evidence = createContainerEvidence({
      version: options.version,
      image: options.image,
      imageDigest: options["image-digest"],
      baseImage: options["base-image"],
      baseImageDigest: options["base-image-digest"],
      commit: options.commit,
      runId: options["run-id"],
      runAttempt: options["run-attempt"],
      builtAt: options["built-at"],
    });
    const output = resolve(options.output);
    mkdirSync(dirname(output), { recursive: true });
    const temporary = `${output}.${process.pid}.tmp`;
    writeFileSync(temporary, `${JSON.stringify(evidence, null, 2)}\n`, "utf8");
    renameSync(temporary, output);
    console.log(`Recorded container image evidence: ${evidence.image.reference}@${evidence.image.digest} → ${output}`);
  } catch (error) {
    console.error(`container-evidence: ${error.message}`);
    process.exitCode = 1;
  }
}
