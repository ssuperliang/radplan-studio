import { createHash } from "node:crypto";
import {
  cpSync,
  existsSync,
  mkdirSync,
  readFileSync,
  readdirSync,
  renameSync,
  rmSync,
  writeFileSync,
} from "node:fs";
import { dirname, join, relative, resolve, sep } from "node:path";
import { pathToFileURL } from "node:url";
import { describeArtifact, validateBuildMetadata } from "../../tools/ci/build-metadata.mjs";
import { validateGateSummary } from "../../tools/ci/gates.mjs";
import { sha256FileStreaming } from "../../apps/desktop/updater/manifest-signing.mjs";
import { validateContainerEvidence } from "./container-evidence.mjs";
import { SBOM_FILES, validateCycloneDx } from "./generate-sbom.mjs";
import {
  RELEASE_MANIFEST_SCHEMA_VERSION,
  RELEASE_SIGNATURE_ALGORITHM,
  normalizeGeneratedAt,
  validateDatasetReferences,
  validateProvenance,
  validateReleaseManifest,
} from "./release-contracts.mjs";
import {
  resolveSigningKey,
  validatePublicKeyId,
  writeDetachedSignatureFile,
} from "./release-signing.mjs";

/**
 * Assembles the signed release evidence bundle (T1.4.3, ADR-010):
 *
 *   release/
 *     release-manifest.json (+ release-manifest.sig.json when signed)
 *     checksums.sha256 (+ checksums.sha256.sig.json when signed)
 *     build-metadata.json, gate-summary.json, dataset-references.json, provenance.json
 *     sbom/sbom-{nuget,npm,container}.cdx.json
 *     container-evidence.json          # built image digest + smoke test record from the container job
 *     artifacts/<name>/...
 *
 * Fail-closed rules:
 *   - gate summary must be `passed`, build metadata must be valid with no failed job, and every
 *     supplied artifact must match its build-metadata digest/size/type;
 *   - missing/partial signing configuration fails; no signing key yields only an explicitly
 *     unsigned candidate with `releaseReady=false`;
 *   - everything is written into a staging directory and moved into place atomically, so an
 *     interrupted/failed assembly leaves no partial release manifest.
 */
export const MANIFEST_FILE = "release-manifest.json";
export const CHECKSUMS_FILE = "checksums.sha256";
export const PROVENANCE_FILE = "provenance.json";
export const CONTAINER_EVIDENCE_FILE = "container-evidence.json";

const SIGNATURE_FILES = ["release-manifest.sig.json", "checksums.sha256.sig.json"];
const ARTIFACT_KINDS = ["server", "web", "desktop", "container", "other"];

function sha256Bytes(content) {
  return createHash("sha256").update(content).digest("hex");
}

function readJsonFile(filePath, label) {
  if (!existsSync(filePath)) throw new Error(`${label} not found: ${filePath}`);
  try {
    return JSON.parse(readFileSync(filePath, "utf8"));
  } catch (error) {
    throw new Error(`${label} is not valid JSON (${filePath}): ${error.message}`);
  }
}

function platformFor(kind, name) {
  if (kind === "desktop" && name.includes("windows")) return "windows-x64";
  if (kind === "desktop" && name.includes("macos")) return "macos-arm64";
  return "any";
}

function sbomsFor(kind) {
  if (kind === "server") return ["nuget"];
  if (kind === "web") return ["npm"];
  if (kind === "container") return ["container"];
  if (kind === "desktop") return ["nuget", "npm"];
  return [];
}

function listFilesRecursively(directory, root = directory) {
  const files = [];
  for (const entry of readdirSync(directory, { withFileTypes: true })) {
    const fullPath = join(directory, entry.name);
    if (entry.isSymbolicLink()) throw new Error(`Symbolic links are not permitted in the release bundle: ${fullPath}`);
    if (entry.isDirectory()) files.push(...listFilesRecursively(fullPath, root));
    else if (entry.isFile()) files.push(relative(root, fullPath).split(sep).join("/"));
  }
  return files.sort((left, right) => (left < right ? -1 : left > right ? 1 : 0));
}

function writeTextFile(filePath, content) {
  mkdirSync(dirname(filePath), { recursive: true });
  writeFileSync(filePath, content, "utf8");
}

async function writeChecksums(stagingDirectory) {
  const excluded = new Set([MANIFEST_FILE, CHECKSUMS_FILE, ...SIGNATURE_FILES]);
  const files = listFilesRecursively(stagingDirectory).filter((file) => !excluded.has(file));
  const lines = [];
  for (const file of files) {
    const digest = sha256FileStreaming(join(stagingDirectory, file));
    lines.push(`${digest}  ${file}`);
  }
  const content = `${lines.join("\n")}\n`;
  writeTextFile(join(stagingDirectory, CHECKSUMS_FILE), content);
  return { path: CHECKSUMS_FILE, sha256: sha256Bytes(Buffer.from(content, "utf8")), files: files.length };
}

function parseArtifactSpec(spec) {
  const match = /^([a-z0-9-]+):([a-z0-9-]+)=(.+)$/.exec(spec ?? "");
  if (!match) {
    throw new Error(`Invalid artifact specification '${spec}'; expected kind:name=path (for example server:server-publish=downloaded/server-publish)`);
  }
  return { kind: match[1], name: match[2], sourcePath: resolve(match[3]) };
}

function resolveSignatureConfiguration(options, env) {
  const signingKey = resolveSigningKey({
    signingKey: options.signingKey,
    signingKeyFile: options.signingKeyFile,
    env,
  });
  const publicKeyId = options.publicKeyId ?? env.RADPLAN_RELEASE_PUBLIC_KEY_ID;
  if (signingKey && !publicKeyId) {
    throw new Error("Signing key is configured but the public key id is missing (--public-key-id or RADPLAN_RELEASE_PUBLIC_KEY_ID).");
  }
  if (!signingKey && publicKeyId) {
    throw new Error("Public key id is configured without a signing key; failing closed instead of producing an ambiguous signature state.");
  }
  if (publicKeyId) validatePublicKeyId(publicKeyId);
  return { signingKey, publicKeyId };
}

export async function assembleRelease(options = {}) {
  const env = options.env ?? process.env;
  if (!options.outputDirectory) throw new Error("outputDirectory is required");
  if (typeof options.version !== "string" || options.version.trim().length === 0) throw new Error("version is required");
  if (!options.buildMetadataPath) throw new Error("buildMetadataPath is required");
  if (!options.gateSummaryPath) throw new Error("gateSummaryPath is required");
  if (!options.datasetReferencesPath) throw new Error("datasetReferencesPath is required");
  if (!options.sbomDirectory) throw new Error("sbomDirectory is required");
  if (!Array.isArray(options.artifacts) || options.artifacts.length === 0) {
    throw new Error("At least one artifact (kind:name=path) is required");
  }

  const generatedAt = normalizeGeneratedAt(options.generatedAt);
  const builderIdentity = options.builderIdentity ?? env.GITHUB_ACTOR ?? "local-builder";
  const { signingKey, publicKeyId } = resolveSignatureConfiguration(options, env);
  const outputDirectory = resolve(options.outputDirectory);
  if (existsSync(outputDirectory) && !options.overwrite) {
    throw new Error(`Output directory already exists: ${outputDirectory}. Remove it or pass --overwrite to replace it atomically.`);
  }

  const stagingDirectory = `${outputDirectory}.staging-${process.pid}`;
  rmSync(stagingDirectory, { recursive: true, force: true });
  mkdirSync(stagingDirectory, { recursive: true });

  try {
    // 1. Build metadata: source of truth for source/toolchain/artifacts/jobs.
    const buildMetadata = readJsonFile(options.buildMetadataPath, "Build metadata");
    try {
      validateBuildMetadata(buildMetadata);
    } catch (error) {
      throw new Error(`Build metadata is invalid: ${error.message}`);
    }
    if (buildMetadata.version !== options.version) {
      throw new Error(`Version mismatch: requested ${options.version}, build metadata records ${buildMetadata.version}`);
    }
    const failedJobs = buildMetadata.jobs.filter((job) => job.status === "failed");
    if (failedJobs.length > 0) {
      throw new Error(
        `Build metadata records failed job(s): ${failedJobs.map((job) => `${job.name} (${job.reason ?? "failed"})`).join(", ")}; refusing to assemble release evidence`,
      );
    }
    const buildMetadataBytes = readFileSync(options.buildMetadataPath);

    // 1b. Container image binding (T1.4.3): the container job must have executed, and the bundle
    // binds the immutable image digest recorded by that job. The container SBOM is generated from
    // this evidence, never from a mutable image tag.
    const containerJob = buildMetadata.jobs.find((job) => job.name === "container");
    if (!containerJob || containerJob.status !== "executed") {
      throw new Error(
        "Container job is not recorded as executed in build metadata; a release bundle requires the built image digest evidence.",
      );
    }
    if (!options.containerEvidencePath) {
      throw new Error(
        "containerEvidencePath is required: pass --container-evidence <container-evidence.json> recorded by the container job",
      );
    }
    const containerEvidence = readJsonFile(options.containerEvidencePath, "Container image evidence");
    try {
      validateContainerEvidence(containerEvidence);
    } catch (error) {
      throw new Error(`Container image evidence is invalid: ${error.message}`);
    }
    if (containerEvidence.version !== buildMetadata.version) {
      throw new Error(
        `Container image evidence version mismatch: evidence records ${containerEvidence.version}, build metadata records ${buildMetadata.version}`,
      );
    }
    if (containerEvidence.commit !== buildMetadata.source.commit) {
      throw new Error(
        `Container image evidence commit ${containerEvidence.commit} does not match build metadata source commit ${buildMetadata.source.commit}`,
      );
    }
    if (
      buildMetadata.workflow?.runId !== undefined &&
      String(buildMetadata.workflow.runId) !== containerEvidence.workflow.runId
    ) {
      throw new Error(
        `Container image evidence run id ${containerEvidence.workflow.runId} does not match build metadata workflow run id ${buildMetadata.workflow.runId}`,
      );
    }
    const containerEvidenceBytes = readFileSync(options.containerEvidencePath);

    // 2. Gate summary: must be present, valid and passed (T1.4.2 evidence).
    const gateSummary = readJsonFile(options.gateSummaryPath, "Gate summary");
    try {
      validateGateSummary(gateSummary);
    } catch (error) {
      throw new Error(`Gate summary is invalid: ${error.message}`);
    }
    if (gateSummary.overall !== "passed") {
      throw new Error(
        `Gate summary is not passed (${gateSummary.failureReasons.join("; ") || "unknown failure"}); refusing to assemble release evidence`,
      );
    }
    const gateSummaryBytes = readFileSync(options.gateSummaryPath);

    // 3. Dataset references (T1.4.4) must be structurally valid.
    const datasetReferences = readJsonFile(options.datasetReferencesPath, "Dataset references");
    try {
      validateDatasetReferences(datasetReferences);
    } catch (error) {
      throw new Error(`Dataset references are invalid: ${error.message}`);
    }
    const datasetReferencesBytes = readFileSync(options.datasetReferencesPath);

    // 4. SBOMs: all three CycloneDX documents must exist and validate before assembly.
    const sbomBytes = {};
    const sbomEvidence = [];
    for (const name of ["nuget", "npm", "container"]) {
      const sbomPath = join(options.sbomDirectory, SBOM_FILES[name]);
      const sbom = readJsonFile(sbomPath, `${name} SBOM`);
      try {
        validateCycloneDx(sbom);
      } catch (error) {
        throw new Error(`${name} SBOM is invalid (${sbomPath}): ${error.message}`);
      }
      const bytes = readFileSync(sbomPath);
      sbomBytes[name] = bytes;
      sbomEvidence.push({ name, path: `sbom/${SBOM_FILES[name]}`, sha256: sha256Bytes(bytes) });
    }

    // The container SBOM must be bound to the image digest recorded by the container job.
    const containerSbom = JSON.parse(sbomBytes.container.toString("utf8"));
    const expectedContainerPurl = `pkg:oci/radplan-server@${encodeURIComponent(containerEvidence.image.digest)}`;
    if (containerSbom.metadata?.component?.purl !== expectedContainerPurl) {
      throw new Error(
        `Container SBOM root purl '${containerSbom.metadata?.component?.purl}' does not match the recorded image digest (${expectedContainerPurl}); regenerate it from container-evidence.json`,
      );
    }
    const sbomImageDigest = (containerSbom.metadata?.properties ?? []).find(
      (property) => property.name === "radplan:imageDigest",
    )?.value;
    if (sbomImageDigest !== containerEvidence.image.digest) {
      throw new Error(
        `Container SBOM radplan:imageDigest '${sbomImageDigest}' does not match the recorded image digest ${containerEvidence.image.digest}`,
      );
    }

    // 5. Copy evidence files into the bundle.
    writeTextFile(join(stagingDirectory, "build-metadata.json"), buildMetadataBytes);
    writeTextFile(join(stagingDirectory, "gate-summary.json"), gateSummaryBytes);
    writeTextFile(join(stagingDirectory, "dataset-references.json"), datasetReferencesBytes);
    for (const entry of sbomEvidence) {
      writeTextFile(join(stagingDirectory, entry.path), sbomBytes[entry.name]);
    }
    writeTextFile(join(stagingDirectory, CONTAINER_EVIDENCE_FILE), containerEvidenceBytes);
    const containerBinding = {
      image: { reference: containerEvidence.image.reference, digest: containerEvidence.image.digest },
      baseImage: { reference: containerEvidence.baseImage.reference, digest: containerEvidence.baseImage.digest },
      smokeTest: { status: containerEvidence.smokeTest.status, endpoint: containerEvidence.smokeTest.endpoint },
      evidence: { path: CONTAINER_EVIDENCE_FILE, sha256: sha256Bytes(containerEvidenceBytes) },
    };

    // 6. Validate and copy artifacts, cross-checking manifest <-> build metadata traces.
    const manifestArtifacts = [];
    const seenNames = new Set();
    for (const rawSpec of options.artifacts) {
      const spec = typeof rawSpec === "string" ? parseArtifactSpec(rawSpec) : rawSpec;
      if (!ARTIFACT_KINDS.includes(spec.kind)) {
        throw new Error(`Artifact kind '${spec.kind}' is not supported (use ${ARTIFACT_KINDS.join(", ")})`);
      }
      if (!/^[a-z0-9][a-z0-9-]*$/.test(spec.name)) {
        throw new Error(`Artifact name '${spec.name}' must be a lowercase slug`);
      }
      if (seenNames.has(spec.name)) throw new Error(`Artifact name '${spec.name}' is duplicated in the artifact inputs`);
      seenNames.add(spec.name);

      const recorded = buildMetadata.artifacts.find((artifact) => artifact.name === spec.name);
      if (!recorded) {
        throw new Error(
          `Artifact '${spec.name}' is not recorded in build metadata; every release artifact must trace to build metadata`,
        );
      }
      if (recorded.kind !== spec.kind) {
        throw new Error(`Artifact '${spec.name}' kind mismatch: input says ${spec.kind}, build metadata says ${recorded.kind}`);
      }

      const sourcePath = resolve(spec.sourcePath);
      const description = await describeArtifact(sourcePath);
      if (description.type !== recorded.type) {
        throw new Error(`Artifact '${spec.name}' type mismatch: build metadata says ${recorded.type}, actual ${description.type}`);
      }
      if (description.size !== recorded.size) {
        throw new Error(`Artifact '${spec.name}' size mismatch: build metadata says ${recorded.size}, actual ${description.size}`);
      }
      if (description.files !== recorded.files) {
        throw new Error(`Artifact '${spec.name}' file count mismatch: build metadata says ${recorded.files}, actual ${description.files}`);
      }
      if (description.sha256 !== recorded.sha256) {
        throw new Error(
          `Artifact '${spec.name}' SHA-256 mismatch: build metadata expects ${recorded.sha256}, actual ${description.sha256}`,
        );
      }

      const destination = join(stagingDirectory, "artifacts", spec.name);
      mkdirSync(dirname(destination), { recursive: true });
      cpSync(sourcePath, destination, { recursive: true });
      const copied = await describeArtifact(destination);
      if (copied.sha256 !== description.sha256 || copied.size !== description.size || copied.type !== description.type) {
        throw new Error(`Copied artifact '${spec.name}' does not match its source digest; release bundle copy may be corrupted`);
      }

      manifestArtifacts.push({
        name: spec.name,
        kind: spec.kind,
        platform: platformFor(spec.kind, spec.name),
        type: description.type,
        size: description.size,
        sha256: description.sha256,
        files: description.files,
        path: `artifacts/${spec.name}`,
        sboms: sbomsFor(spec.kind),
      });
    }
    manifestArtifacts.sort((left, right) => (left.name < right.name ? -1 : left.name > right.name ? 1 : 0));

    // 7. Provenance record tying source/toolchain/builder/inputs together.
    const provenance = {
      schemaVersion: 1,
      application: "RadPlan Studio",
      version: buildMetadata.version,
      generatedAt,
      builder: {
        identity: builderIdentity,
        workflow: buildMetadata.workflow.name,
        runId: buildMetadata.workflow.runId ?? null,
        runAttempt: buildMetadata.workflow.runAttempt ?? null,
      },
      source: buildMetadata.source,
      toolchain: buildMetadata.toolchain ?? {},
      lockfiles: buildMetadata.lockfiles,
      container: containerBinding,
      inputs: {
        buildMetadata: { path: "build-metadata.json", sha256: sha256Bytes(buildMetadataBytes) },
        gateSummary: { path: "gate-summary.json", sha256: sha256Bytes(gateSummaryBytes) },
        datasetReferences: { path: "dataset-references.json", sha256: sha256Bytes(datasetReferencesBytes) },
      },
      sboms: sbomEvidence,
      artifacts: manifestArtifacts,
      jobStatuses: buildMetadata.jobs,
    };
    validateProvenance(provenance);
    const provenanceContent = `${JSON.stringify(provenance, null, 2)}\n`;
    writeTextFile(join(stagingDirectory, PROVENANCE_FILE), provenanceContent);
    const provenanceSha = sha256Bytes(Buffer.from(provenanceContent, "utf8"));

    // 8. Checksums over every regular bundle file except manifest/signatures.
    const checksums = await writeChecksums(stagingDirectory);

    // 9. Signature state: fail closed on partial config; unsigned stays explicitly non-releasable.
    const signed = Boolean(signingKey);
    const signature = signed
      ? {
          state: "signed",
          algorithm: RELEASE_SIGNATURE_ALGORITHM,
          publicKeyId,
          detachedSignature: "release-manifest.sig.json",
        }
      : {
          state: "unsigned",
          reason: "Release signing key is not configured; candidate is unsigned and not release-ready.",
        };

    const manifest = {
      schemaVersion: RELEASE_MANIFEST_SCHEMA_VERSION,
      application: "RadPlan Studio",
      version: buildMetadata.version,
      generatedAt,
      releaseReady: signed,
      signature,
      source: buildMetadata.source,
      toolchain: buildMetadata.toolchain ?? {},
      lockfiles: buildMetadata.lockfiles,
      artifacts: manifestArtifacts,
      container: containerBinding,
      datasets: datasetReferences.datasets.map((dataset) => ({
        datasetId: dataset.datasetId,
        version: dataset.version,
        kind: dataset.kind,
        classification: dataset.classification,
        containsPatientData: dataset.containsPatientData,
        digest: dataset.digest,
        releaseEligible: dataset.releaseEligible,
      })),
      evidence: {
        buildMetadata: { path: "build-metadata.json", sha256: sha256Bytes(buildMetadataBytes) },
        gateSummary: { path: "gate-summary.json", sha256: sha256Bytes(gateSummaryBytes) },
        datasetReferences: { path: "dataset-references.json", sha256: sha256Bytes(datasetReferencesBytes) },
        provenance: { path: PROVENANCE_FILE, sha256: provenanceSha },
        checksums: { path: CHECKSUMS_FILE, sha256: checksums.sha256 },
        sboms: sbomEvidence,
      },
    };
    validateReleaseManifest(manifest);

    const manifestPath = join(stagingDirectory, MANIFEST_FILE);
    writeTextFile(manifestPath, `${JSON.stringify(manifest, null, 2)}\n`);

    if (signed) {
      writeDetachedSignatureFile(manifestPath, join(stagingDirectory, "release-manifest.sig.json"), {
        signingKey,
        publicKeyId,
      });
      writeDetachedSignatureFile(join(stagingDirectory, CHECKSUMS_FILE), join(stagingDirectory, "checksums.sha256.sig.json"), {
        signingKey,
        publicKeyId,
      });
    }

    // 10. Atomic publish: replace the destination only after the staging bundle is complete.
    if (existsSync(outputDirectory)) {
      const backupDirectory = `${outputDirectory}.old-${process.pid}`;
      rmSync(backupDirectory, { recursive: true, force: true });
      renameSync(outputDirectory, backupDirectory);
      try {
        renameSync(stagingDirectory, outputDirectory);
      } catch (error) {
        renameSync(backupDirectory, outputDirectory);
        throw error;
      }
      rmSync(backupDirectory, { recursive: true, force: true });
    } else {
      mkdirSync(dirname(outputDirectory), { recursive: true });
      renameSync(stagingDirectory, outputDirectory);
    }

    return {
      manifest,
      outputDirectory,
      manifestPath: join(outputDirectory, MANIFEST_FILE),
      signatureState: manifest.signature.state,
      releaseReady: manifest.releaseReady,
    };
  } catch (error) {
    rmSync(stagingDirectory, { recursive: true, force: true });
    throw error;
  }
}

function parseCliArguments(argv) {
  const options = { artifacts: [], overwrite: false };
  for (let index = 0; index < argv.length; index += 1) {
    const flag = argv[index];
    if (flag === "--overwrite") {
      options.overwrite = true;
      continue;
    }
    const value = argv[index + 1];
    if (!flag.startsWith("--") || value === undefined || value.startsWith("--")) {
      throw new Error(`Invalid argument: ${flag}`);
    }
    index += 1;
    if (flag === "--artifact") options.artifacts.push(value);
    else if (flag === "--output") options.outputDirectory = value;
    else if (flag === "--version") options.version = value;
    else if (flag === "--build-metadata") options.buildMetadataPath = value;
    else if (flag === "--gate-summary") options.gateSummaryPath = value;
    else if (flag === "--dataset-references") options.datasetReferencesPath = value;
    else if (flag === "--sbom-dir") options.sbomDirectory = value;
    else if (flag === "--container-evidence") options.containerEvidencePath = value;
    else if (flag === "--generated-at") options.generatedAt = value;
    else if (flag === "--builder") options.builderIdentity = value;
    else if (flag === "--signing-key") options.signingKey = value;
    else if (flag === "--public-key-id") options.publicKeyId = value;
    else throw new Error(`Unknown argument: ${flag}`);
  }
  return options;
}

const invokedDirectly = process.argv[1] !== undefined && import.meta.url === pathToFileURL(process.argv[1]).href;
if (invokedDirectly) {
  try {
    const options = parseCliArguments(process.argv.slice(2));
    for (const required of ["outputDirectory", "version", "buildMetadataPath", "gateSummaryPath", "datasetReferencesPath", "sbomDirectory", "containerEvidencePath"]) {
      if (!options[required]) {
        const flag = {
          outputDirectory: "--output",
          version: "--version",
          buildMetadataPath: "--build-metadata",
          gateSummaryPath: "--gate-summary",
          datasetReferencesPath: "--dataset-references",
          sbomDirectory: "--sbom-dir",
          containerEvidencePath: "--container-evidence",
        }[required];
        throw new Error(`Missing ${flag}`);
      }
    }
    if (options.artifacts.length === 0) throw new Error("Missing --artifact kind:name=path");
    const result = await assembleRelease(options);
    console.log(
      `Release bundle ${result.manifest.version} (${result.signatureState}, releaseReady=${result.releaseReady}) written to ${result.outputDirectory}`,
    );
  } catch (error) {
    console.error(`assemble-release: ${error.message}`);
    process.exitCode = 1;
  }
}
