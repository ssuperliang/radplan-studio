import { existsSync, lstatSync, readFileSync, readdirSync } from "node:fs";
import { join, relative, resolve, sep } from "node:path";
import { pathToFileURL } from "node:url";
import { canonicalJson, sha256FileStreaming } from "../../apps/desktop/updater/manifest-signing.mjs";
import { describeArtifact, validateBuildMetadata } from "../../tools/ci/build-metadata.mjs";
import { validateGateSummary } from "../../tools/ci/gates.mjs";
import { validateContainerEvidence } from "./container-evidence.mjs";
import { validateCycloneDx } from "./generate-sbom.mjs";
import {
  validateDatasetReferences,
  validateProvenance,
  validateReleaseManifest,
} from "./release-contracts.mjs";
import {
  validateDetachedSignatureRecord,
  verifyDetachedFileSignature,
} from "./release-signing.mjs";

export const MANIFEST_FILE = "release-manifest.json";
export const CHECKSUMS_FILE = "checksums.sha256";
const MANIFEST_SIGNATURE_FILE = "release-manifest.sig.json";
const CHECKSUMS_SIGNATURE_FILE = "checksums.sha256.sig.json";

function sameJson(left, right) {
  return canonicalJson(left) === canonicalJson(right);
}

function listBundleFiles(root) {
  const files = [];
  const visit = (directory) => {
    for (const entry of readdirSync(directory, { withFileTypes: true })) {
      const fullPath = join(directory, entry.name);
      const relativePath = relative(root, fullPath).split(sep).join("/");
      if (entry.isSymbolicLink()) throw new Error(`Symbolic links are not permitted in the release bundle: ${relativePath}`);
      if (entry.isDirectory()) visit(fullPath);
      else if (entry.isFile()) files.push(relativePath);
    }
  };
  visit(root);
  return files.sort((left, right) => (left < right ? -1 : left > right ? 1 : 0));
}

function parseChecksums(content) {
  const entries = new Map();
  const problems = [];
  for (const [index, line] of content.split(/\r?\n/).entries()) {
    if (line.length === 0) continue;
    const match = /^([0-9a-f]{64})  (.+)$/.exec(line);
    if (!match) {
      problems.push(`checksums line ${index + 1} is malformed: ${line}`);
      continue;
    }
    const [, digest, file] = match;
    if (entries.has(file)) problems.push(`checksums lists ${file} more than once`);
    entries.set(file, digest);
  }
  return { entries, problems };
}

/**
 * Verifies a release bundle (T1.4.3): manifest schema, detached signatures, artifact digests,
 * checksums coverage, provenance/SBOM/gate-summary/dataset-reference consistency. Returns
 * actionable reasons; an unsigned bundle can pass integrity verification but is never
 * `releaseReady` and cannot be activated.
 */
export async function verifyRelease({ releaseDirectory, trustedKeysDirectory, requireReleaseReady = false } = {}) {
  const reasons = [];
  const warnings = [];
  const add = (reason) => {
    if (!reasons.includes(reason)) reasons.push(reason);
  };
  const releaseRoot = resolve(releaseDirectory ?? ".");
  let manifest = null;
  let signatureState = "invalid";
  let signed = false;
  const result = (extra = {}) => ({
    verified: reasons.length === 0,
    releaseReady: reasons.length === 0 && signed && signatureState === "signed",
    signatureState,
    version: manifest?.version ?? null,
    reasons,
    warnings,
    requireReleaseReady,
    ...extra,
  });

  const manifestPath = join(releaseRoot, MANIFEST_FILE);
  if (!existsSync(manifestPath)) {
    add(`Release manifest not found: ${join(releaseRoot, MANIFEST_FILE)}`);
    return result({ signatureState: "missing" });
  }

  let manifestBytes;
  try {
    manifestBytes = readFileSync(manifestPath);
    manifest = JSON.parse(manifestBytes.toString("utf8"));
  } catch (error) {
    add(`Release manifest is not valid JSON: ${error.message}`);
    return result({ signatureState: "invalid" });
  }

  signatureState = manifest?.signature?.state ?? "invalid";
  signed = signatureState === "signed";

  try {
    validateReleaseManifest(manifest);
  } catch (error) {
    add(error.message);
  }

  // Signature evidence -------------------------------------------------------
  if (signatureState === "signed") {
    if (!trustedKeysDirectory) {
      add("A trusted key store is required to verify the signed release manifest (--trusted-keys).");
    } else {
      const signaturePath = join(releaseRoot, manifest.signature.detachedSignature ?? "");
      if (!existsSync(signaturePath)) {
        add(`Detached manifest signature file is missing: ${manifest.signature.detachedSignature}`);
      } else {
        try {
          const record = validateDetachedSignatureRecord(JSON.parse(readFileSync(signaturePath, "utf8")));
          if (record.publicKeyId !== manifest.signature.publicKeyId) {
            add(
              `Detached manifest signature key id '${record.publicKeyId}' does not match manifest signature.publicKeyId '${manifest.signature.publicKeyId}'`,
            );
          }
          verifyDetachedFileSignature(manifestPath, record, resolve(trustedKeysDirectory));
        } catch (error) {
          add(`Manifest signature verification failed: ${error.message}`);
        }
      }

      const checksumsSignaturePath = join(releaseRoot, CHECKSUMS_SIGNATURE_FILE);
      if (!existsSync(checksumsSignaturePath)) {
        add(`Detached checksums signature file is missing: ${CHECKSUMS_SIGNATURE_FILE}`);
      } else {
        try {
          const record = validateDetachedSignatureRecord(JSON.parse(readFileSync(checksumsSignaturePath, "utf8")));
          if (record.publicKeyId !== manifest.signature.publicKeyId) {
            add(
              `Detached checksums signature key id '${record.publicKeyId}' does not match manifest signature.publicKeyId '${manifest.signature.publicKeyId}'`,
            );
          }
          verifyDetachedFileSignature(join(releaseRoot, CHECKSUMS_FILE), record, resolve(trustedKeysDirectory));
        } catch (error) {
          add(`Checksums signature verification failed: ${error.message}`);
        }
      }
    }
  } else if (signatureState === "unsigned") {
    warnings.push("Candidate is unsigned (releaseReady=false); it is integrity-verified only and cannot be activated.");
    if (existsSync(join(releaseRoot, MANIFEST_SIGNATURE_FILE)) || existsSync(join(releaseRoot, CHECKSUMS_SIGNATURE_FILE))) {
      add("Unsigned release manifest must not include detached signature files");
    }
  } else {
    add(`Unsupported release signature state: ${signatureState}`);
  }

  if (typeof manifest.releaseReady === "boolean" && manifest.releaseReady !== (signatureState === "signed")) {
    add(`releaseReady=${manifest.releaseReady} is inconsistent with signature.state=${signatureState}`);
  }

  // Evidence files + checksums ----------------------------------------------
  const evidence = manifest.evidence ?? {};
  const verifyEvidenceFile = (entry, label) => {
    if (!entry || typeof entry.path !== "string") return false;
    if (entry.path.startsWith("/") || entry.path.includes("..") || entry.path.includes("\\")) {
      add(`${label} path is not a safe relative path: ${entry.path}`);
      return false;
    }
    const fullPath = join(releaseRoot, entry.path);
    if (!existsSync(fullPath) || lstatSync(fullPath).isSymbolicLink() || !lstatSync(fullPath).isFile()) {
      add(`${label} file is missing: ${entry.path}`);
      return false;
    }
    const actual = sha256FileStreaming(fullPath);
    if (actual !== entry.sha256) {
      add(`${label} SHA-256 mismatch for ${entry.path}: manifest expects ${entry.sha256}, actual ${actual}`);
      return false;
    }
    return true;
  };

  verifyEvidenceFile(evidence.buildMetadata, "Build metadata");
  verifyEvidenceFile(evidence.gateSummary, "Gate summary");
  verifyEvidenceFile(evidence.datasetReferences, "Dataset references");
  verifyEvidenceFile(evidence.provenance, "Provenance");
  const checksumsValid = verifyEvidenceFile(evidence.checksums, "Checksums file");

  const sbomRecords = new Map();
  if (Array.isArray(evidence.sboms)) {
    for (const entry of evidence.sboms) {
      if (!verifyEvidenceFile(entry, `${entry.name} SBOM`)) continue;
      try {
        const sbom = JSON.parse(readFileSync(join(releaseRoot, entry.path), "utf8"));
        validateCycloneDx(sbom);
        sbomRecords.set(entry.name, {
          path: entry.path,
          sha256: entry.sha256,
          componentCount: sbom.components.length,
          rootComponent: sbom.metadata?.component ?? {},
          properties: Array.isArray(sbom.metadata?.properties) ? sbom.metadata.properties : [],
        });
      } catch (error) {
        add(`${entry.name} SBOM is invalid (${entry.path}): ${error.message}`);
      }
    }
  }

  if (checksumsValid) {
    const checksumsContent = readFileSync(join(releaseRoot, CHECKSUMS_FILE), "utf8");
    const { entries, problems } = parseChecksums(checksumsContent);
    for (const problem of problems) add(problem);
    for (const [file, digest] of entries.entries()) {
      const fullPath = join(releaseRoot, file);
      if (!existsSync(fullPath) || !lstatSync(fullPath).isFile()) {
        add(`File listed in checksums.sha256 is missing: ${file}`);
        continue;
      }
      const actual = sha256FileStreaming(fullPath);
      if (actual !== digest) {
        add(`Checksum mismatch for ${file}: checksums.sha256 says ${digest}, actual ${actual}`);
      }
    }
    const excluded = new Set([MANIFEST_FILE, CHECKSUMS_FILE, MANIFEST_SIGNATURE_FILE, CHECKSUMS_SIGNATURE_FILE]);
    let bundleFiles = [];
    try {
      bundleFiles = listBundleFiles(releaseRoot);
    } catch (error) {
      add(error.message);
    }
    for (const file of bundleFiles) {
      if (excluded.has(file)) continue;
      if (!entries.has(file)) add(`Bundle file is not covered by checksums.sha256: ${file}`);
    }
  }

  // Build metadata cross-checks ---------------------------------------------
  let buildMetadata = null;
  if (typeof evidence.buildMetadata?.path === "string" && existsSync(join(releaseRoot, evidence.buildMetadata.path))) {
    try {
      buildMetadata = JSON.parse(readFileSync(join(releaseRoot, evidence.buildMetadata.path), "utf8"));
      validateBuildMetadata(buildMetadata);
    } catch (error) {
      add(`Build metadata is invalid: ${error.message}`);
      buildMetadata = null;
    }
  }
  if (buildMetadata) {
    if (manifest.version !== buildMetadata.version) {
      add(`Version mismatch: manifest says ${manifest.version}, build metadata says ${buildMetadata.version}`);
    }
    if (!sameJson(manifest.source, buildMetadata.source)) {
      add("Manifest source does not match build metadata source");
    }
    if (!sameJson(manifest.toolchain, buildMetadata.toolchain ?? {})) {
      add("Manifest toolchain does not match build metadata toolchain");
    }
    if (!sameJson(manifest.lockfiles, buildMetadata.lockfiles)) {
      add("Manifest lockfiles do not match build metadata lockfiles");
    }
    for (const job of buildMetadata.jobs) {
      if (job.status === "failed") add(`Build metadata records failed job '${job.name}': ${job.reason ?? "failed"}`);
    }
    if (Array.isArray(manifest.artifacts)) {
      const byName = new Map(buildMetadata.artifacts.map((artifact) => [artifact.name, artifact]));
      if (manifest.artifacts.length !== buildMetadata.artifacts.length) {
        add(`Manifest artifact count (${manifest.artifacts.length}) does not match build metadata (${buildMetadata.artifacts.length})`);
      }
      for (const artifact of manifest.artifacts) {
        const recorded = byName.get(artifact.name);
        if (!recorded) {
          add(`Manifest artifact '${artifact.name}' is not recorded in build metadata`);
          continue;
        }
        for (const field of ["kind", "type", "size", "files", "sha256"]) {
          if (artifact[field] !== recorded[field]) {
            add(`Manifest artifact '${artifact.name}' ${field} does not match build metadata (${recorded[field]} vs ${artifact[field]})`);
          }
        }
      }
    }
  }

  // Container image binding --------------------------------------------------
  const container = manifest.container;
  if (!container) {
    add("Manifest is missing the container image binding (built image digest evidence)");
  } else {
    const containerSbom = sbomRecords.get("container");
    if (containerSbom) {
      const expectedPurl = `pkg:oci/radplan-server@${encodeURIComponent(container.image?.digest ?? "")}`;
      if (containerSbom.rootComponent?.purl !== expectedPurl) {
        add(
          `Container SBOM root purl '${containerSbom.rootComponent?.purl}' does not match the manifest image digest ${container.image?.digest}`,
        );
      }
      const recordedDigest = containerSbom.properties.find((property) => property.name === "radplan:imageDigest")?.value;
      if (recordedDigest !== container.image?.digest) {
        add(`Container SBOM radplan:imageDigest '${recordedDigest}' does not match the manifest image digest ${container.image?.digest}`);
      }
    }
    if (verifyEvidenceFile(container.evidence, "Container image evidence")) {
      try {
        const evidence = JSON.parse(readFileSync(join(releaseRoot, container.evidence.path), "utf8"));
        validateContainerEvidence(evidence);
        if (evidence.version !== manifest.version) {
          add(`Container evidence version ${evidence.version} does not match manifest version ${manifest.version}`);
        }
        if (evidence.commit !== manifest.source?.commit) {
          add(`Container evidence commit ${evidence.commit} does not match manifest source commit ${manifest.source?.commit}`);
        }
        if (
          evidence.image?.reference !== container.image?.reference ||
          evidence.image?.digest !== container.image?.digest
        ) {
          add("Container evidence image does not match the manifest container binding");
        }
        if (
          evidence.baseImage?.reference !== container.baseImage?.reference ||
          evidence.baseImage?.digest !== container.baseImage?.digest
        ) {
          add("Container evidence base image does not match the manifest container binding");
        }
        if (buildMetadata && evidence.workflow?.runId !== String(buildMetadata.workflow?.runId ?? "")) {
          add("Container evidence workflow run id does not match build metadata");
        }
      } catch (error) {
        add(`Container image evidence is invalid: ${error.message}`);
      }
    }
  }

  // Gate summary cross-check -------------------------------------------------
  if (typeof evidence.gateSummary?.path === "string" && existsSync(join(releaseRoot, evidence.gateSummary.path))) {
    try {
      const gateSummary = JSON.parse(readFileSync(join(releaseRoot, evidence.gateSummary.path), "utf8"));
      validateGateSummary(gateSummary);
      if (gateSummary.overall !== "passed") {
        add(`Gate summary is not passed: ${(gateSummary.failureReasons ?? []).join("; ") || gateSummary.overall}`);
      }
    } catch (error) {
      add(`Gate summary is invalid: ${error.message}`);
    }
  }

  // Dataset references cross-check ------------------------------------------
  if (typeof evidence.datasetReferences?.path === "string" && existsSync(join(releaseRoot, evidence.datasetReferences.path))) {
    try {
      const references = JSON.parse(readFileSync(join(releaseRoot, evidence.datasetReferences.path), "utf8"));
      validateDatasetReferences(references);
      const expected = references.datasets.map((dataset) => ({
        datasetId: dataset.datasetId,
        version: dataset.version,
        kind: dataset.kind,
        classification: dataset.classification,
        containsPatientData: dataset.containsPatientData,
        digest: dataset.digest,
        releaseEligible: dataset.releaseEligible,
      }));
      if (!sameJson(manifest.datasets, expected)) {
        add("Manifest dataset references do not match dataset-references.json");
      }
    } catch (error) {
      add(`Dataset references are invalid: ${error.message}`);
    }
  }

  // Provenance cross-check ---------------------------------------------------
  if (typeof evidence.provenance?.path === "string" && existsSync(join(releaseRoot, evidence.provenance.path))) {
    try {
      const provenance = JSON.parse(readFileSync(join(releaseRoot, evidence.provenance.path), "utf8"));
      validateProvenance(provenance);
      if (provenance.version !== manifest.version) add("Provenance version does not match the manifest");
      if (!sameJson(provenance.source, manifest.source)) add("Provenance source does not match the manifest");
      if (!sameJson(provenance.toolchain, manifest.toolchain)) add("Provenance toolchain does not match the manifest");
      if (!sameJson(provenance.lockfiles, manifest.lockfiles)) add("Provenance lockfiles do not match the manifest");
      if (!sameJson(provenance.artifacts, manifest.artifacts)) add("Provenance artifacts do not match the manifest");
      if (!sameJson(provenance.container, manifest.container)) add("Provenance container binding does not match the manifest");
      if (!sameJson(provenance.sboms, evidence.sboms)) add("Provenance SBOM records do not match the manifest evidence");
      if (!sameJson(provenance.jobStatuses, buildMetadata?.jobs ?? provenance.jobStatuses)) {
        add("Provenance job statuses do not match build metadata");
      }
      for (const key of ["buildMetadata", "gateSummary", "datasetReferences"]) {
        if (provenance.inputs?.[key]?.sha256 !== evidence[key]?.sha256) {
          add(`Provenance input '${key}' digest does not match the manifest evidence`);
        }
      }
      if (buildMetadata && provenance.builder?.workflow !== buildMetadata.workflow?.name) {
        add("Provenance builder workflow does not match build metadata workflow");
      }
    } catch (error) {
      add(`Provenance record is invalid: ${error.message}`);
    }
  }

  // Artifacts ---------------------------------------------------------------
  if (Array.isArray(manifest.artifacts)) {
    for (const artifact of manifest.artifacts) {
      if (typeof artifact.path !== "string" || typeof artifact.name !== "string") continue;
      const artifactPath = join(releaseRoot, artifact.path);
      if (!existsSync(artifactPath)) {
        add(`Artifact '${artifact.name}' is missing at ${artifact.path}`);
        continue;
      }
      try {
        const actual = await describeArtifact(artifactPath);
        if (actual.type !== artifact.type) add(`Artifact '${artifact.name}' type mismatch: manifest says ${artifact.type}, actual ${actual.type}`);
        if (actual.size !== artifact.size) add(`Artifact '${artifact.name}' size mismatch: manifest says ${artifact.size}, actual ${actual.size}`);
        if (actual.files !== artifact.files) add(`Artifact '${artifact.name}' file count mismatch: manifest says ${artifact.files}, actual ${actual.files}`);
        if (actual.sha256 !== artifact.sha256) {
          add(`Artifact '${artifact.name}' SHA-256 mismatch: manifest says ${artifact.sha256}, actual ${actual.sha256}`);
        }
      } catch (error) {
        add(`Artifact '${artifact.name}' could not be inspected: ${error.message}`);
      }
      for (const sbomName of artifact.sboms ?? []) {
        if (!sbomRecords.has(sbomName)) add(`Artifact '${artifact.name}' references missing ${sbomName} SBOM`);
      }
    }
  }

  if (requireReleaseReady && reasons.length === 0 && !(signed && signatureState === "signed")) {
    add("--require-release-ready was set but the candidate is unsigned (releaseReady=false)");
  }

  return result();
}

function absoluteForMessage(root, file) {
  return join(root, file);
}

function parseCliArguments(argv) {
  const options = {};
  for (let index = 0; index < argv.length; index += 1) {
    const argument = argv[index];
    if (argument === "--require-release-ready") {
      options.requireReleaseReady = true;
      continue;
    }
    if (argument === "--json") {
      options.json = true;
      continue;
    }
    if (argument === "--trusted-keys") {
      const value = argv[index + 1];
      if (value === undefined || value.startsWith("--")) throw new Error("Missing value for --trusted-keys");
      options.trustedKeysDirectory = value;
      index += 1;
      continue;
    }
    if (argument.startsWith("--")) throw new Error(`Unknown argument: ${argument}`);
    if (!options.releaseDirectory) options.releaseDirectory = argument;
    else throw new Error(`Unexpected argument: ${argument}`);
  }
  if (!options.releaseDirectory) {
    throw new Error("Usage: verify-release.mjs <release-dir> [--trusted-keys <dir>] [--require-release-ready] [--json]");
  }
  if (!options.trustedKeysDirectory && process.env.RADPLAN_RELEASE_TRUSTED_KEYS) {
    options.trustedKeysDirectory = process.env.RADPLAN_RELEASE_TRUSTED_KEYS;
  }
  return options;
}

const invokedDirectly = process.argv[1] !== undefined && import.meta.url === pathToFileURL(process.argv[1]).href;
if (invokedDirectly) {
  (async () => {
    try {
      const options = parseCliArguments(process.argv.slice(2));
      const result = await verifyRelease(options);
      if (options.json) {
        console.log(JSON.stringify(result, null, 2));
      } else {
        console.log(
          `Release ${result.version ?? "(unknown)"} verification: verified=${result.verified} releaseReady=${result.releaseReady} signature=${result.signatureState}`,
        );
        for (const warning of result.warnings) console.log(`  warning: ${warning}`);
        for (const reason of result.reasons) console.log(`  failed: ${reason}`);
      }
      if (!result.verified || (result.requireReleaseReady && !result.releaseReady)) process.exitCode = 1;
    } catch (error) {
      console.error(`verify-release: ${error.message}`);
      process.exitCode = 1;
    }
  })();
}
