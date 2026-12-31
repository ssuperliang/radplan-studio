import { createHash } from "node:crypto";
import { createReadStream } from "node:fs";
import { mkdir, readdir, stat, writeFile } from "node:fs/promises";
import { dirname, join, relative, resolve, sep } from "node:path";
import { pathToFileURL } from "node:url";

/**
 * Computes the SHA-256 digest of a file using a bounded streaming reader so large
 * release artifacts do not need to be buffered in memory.
 */
export async function sha256File(path) {
  return await new Promise((resolvePromise, rejectPromise) => {
    const hash = createHash("sha256");
    const stream = createReadStream(path);
    stream.on("error", rejectPromise);
    stream.on("data", (chunk) => hash.update(chunk));
    stream.on("end", () => resolvePromise(hash.digest("hex")));
  });
}

async function collectFiles(root) {
  const files = [];

  async function walk(directory) {
    const entries = await readdir(directory, { withFileTypes: true });
    for (const entry of entries) {
      const absolute = join(directory, entry.name);
      if (entry.isSymbolicLink()) {
        throw new Error(`Symbolic links are not supported in artifacts: ${absolute}`);
      }

      if (entry.isDirectory()) {
        await walk(absolute);
      } else if (entry.isFile()) {
        files.push(relative(root, absolute).split(sep).join("/"));
      } else {
        throw new Error(`Unsupported filesystem entry: ${absolute}`);
      }
    }
  }

  await walk(root);
  // Byte-wise ordering keeps the digest independent of filesystem/readdir order and locale.
  files.sort((left, right) => (left < right ? -1 : left > right ? 1 : 0));
  return files;
}

/**
 * Digest of a directory tree: SHA-256 over sorted `relative/path\0size\0sha256\n` rows.
 * The definition is deterministic across machines, creation order and absolute paths.
 */
export async function sha256Tree(root) {
  const rootStat = await stat(root);
  if (!rootStat.isDirectory()) {
    throw new Error(`Not a directory: ${root}`);
  }

  const files = await collectFiles(root);
  const hash = createHash("sha256");
  let totalSize = 0;

  for (const relativePath of files) {
    const absolute = join(root, ...relativePath.split("/"));
    const fileStat = await stat(absolute);
    const fileHash = await sha256File(absolute);
    hash.update(`${relativePath}\0${fileStat.size}\0${fileHash}\n`);
    totalSize += fileStat.size;
  }

  return { sha256: hash.digest("hex"), size: totalSize, files: files.length };
}

/**
 * Describes a file or directory artifact with its type, size and SHA-256 digest.
 * Missing paths fail with a clear message instead of producing empty evidence.
 */
export async function describeArtifact(path) {
  let pathStat;
  try {
    pathStat = await stat(path);
  } catch (error) {
    if (error?.code === "ENOENT") {
      throw new Error(`Artifact path does not exist: ${path}`);
    }

    throw error;
  }

  if (pathStat.isFile()) {
    return {
      type: "file",
      size: pathStat.size,
      sha256: await sha256File(path),
      files: 1,
    };
  }

  if (pathStat.isDirectory()) {
    const tree = await sha256Tree(path);
    return {
      type: "directory",
      size: tree.size,
      sha256: tree.sha256,
      files: tree.files,
    };
  }

  throw new Error(`Artifact path is neither a file nor a directory: ${path}`);
}

const SHA256_PATTERN = /^[0-9a-f]{64}$/;
const COMMIT_PATTERN = /^[0-9a-f]{7,40}$/i;
const JOB_STATUSES = new Set(["executed", "not_available", "failed"]);
const ARTIFACT_TYPES = new Set(["file", "directory"]);

function requireNonEmptyString(value, field) {
  if (typeof value !== "string" || value.trim().length === 0) {
    throw new Error(`${field} is required`);
  }

  return value.trim();
}

function normalizeJobs(jobs) {
  if (!Array.isArray(jobs)) {
    throw new Error("jobs must be an array");
  }

  const byName = new Map();
  for (const [index, job] of jobs.entries()) {
    if (!job || typeof job !== "object") {
      throw new Error(`jobs[${index}] must be an object`);
    }

    const name = requireNonEmptyString(job.name, `jobs[${index}].name`);
    if (byName.has(name)) {
      throw new Error(`Duplicate job name: ${name}`);
    }

    if (!JOB_STATUSES.has(job.status)) {
      throw new Error(`jobs[${index}].status must be one of executed, not_available, failed`);
    }

    const reason = typeof job.reason === "string" && job.reason.trim().length > 0 ? job.reason.trim() : undefined;
    if (job.status !== "executed" && !reason) {
      throw new Error(`jobs[${index}] (${name}) requires a reason when status is ${job.status}`);
    }

    byName.set(name, { name, status: job.status, ...(reason ? { reason } : {}) });
  }

  return [...byName.values()].sort((left, right) => (left.name < right.name ? -1 : left.name > right.name ? 1 : 0));
}

/**
 * Creates validated build metadata for a release candidate. The metadata records the
 * source commit, workflow run, pinned toolchain versions, lockfile digests, artifact
 * checksums and the explicit status of every pipeline job (including not-available
 * placeholders so absent toolchains can never masquerade as successful builds).
 */
export async function createBuildMetadata(input) {
  if (!input || typeof input !== "object") {
    throw new Error("Input is required");
  }

  const root = resolve(input.root ?? process.cwd());
  const commit = requireNonEmptyString(input.commit, "commit");
  if (!COMMIT_PATTERN.test(commit)) {
    throw new Error("commit must be a 7-40 character hexadecimal SHA");
  }

  const ref = requireNonEmptyString(input.ref, "ref");
  const workflow = requireNonEmptyString(input.workflow, "workflow");
  const generatedAt = input.generatedAt ?? new Date().toISOString();
  if (Number.isNaN(Date.parse(generatedAt))) {
    throw new Error("generatedAt must be a valid ISO-8601 timestamp");
  }

  const toolchain = {};
  if (input.toolchain !== undefined) {
    if (input.toolchain === null || typeof input.toolchain !== "object" || Array.isArray(input.toolchain)) {
      throw new Error("toolchain must be an object of name -> version");
    }

    for (const [name, version] of Object.entries(input.toolchain)) {
      toolchain[requireNonEmptyString(name, "toolchain name")] = requireNonEmptyString(version, `toolchain.${name}`);
    }
  }

  const lockfileInputs = input.lockfiles ?? ["global.json", "pnpm-lock.yaml"];
  if (!Array.isArray(lockfileInputs) || lockfileInputs.length === 0) {
    throw new Error("At least one lockfile is required");
  }

  const lockfiles = {};
  for (const relativeLockfile of lockfileInputs) {
    const lockfilePath = requireNonEmptyString(relativeLockfile, "lockfile");
    const absolute = resolve(root, lockfilePath);
    const lockfileStat = await stat(absolute).catch((error) => {
      if (error?.code === "ENOENT") {
        throw new Error(`Lockfile not found: ${lockfilePath}`);
      }

      throw error;
    });
    if (!lockfileStat.isFile()) {
      throw new Error(`Lockfile is not a file: ${lockfilePath}`);
    }

    lockfiles[lockfilePath.split(sep).join("/")] = {
      sha256: await sha256File(absolute),
      size: lockfileStat.size,
    };
  }

  const artifactsInput = input.artifacts;
  if (!Array.isArray(artifactsInput) || artifactsInput.length === 0) {
    throw new Error("At least one artifact is required");
  }

  const artifactNames = new Set();
  const artifacts = [];
  for (const [index, artifact] of artifactsInput.entries()) {
    if (!artifact || typeof artifact !== "object") {
      throw new Error(`artifacts[${index}] must be an object`);
    }

    const name = requireNonEmptyString(artifact.name, `artifacts[${index}].name`);
    if (artifactNames.has(name)) {
      throw new Error(`Duplicate artifact name: ${name}`);
    }

    artifactNames.add(name);
    const kind = requireNonEmptyString(artifact.kind, `artifacts[${index}].kind`);
    const artifactPath = resolve(root, requireNonEmptyString(artifact.path, `artifacts[${index}].path`));
    const described = await describeArtifact(artifactPath);
    artifacts.push({ name, kind, ...described });
  }

  artifacts.sort((left, right) => (left.name < right.name ? -1 : left.name > right.name ? 1 : 0));

  const metadata = {
    schemaVersion: 1,
    application: "RadPlan Studio",
    generatedAt: new Date(generatedAt).toISOString(),
    source: {
      commit: commit.toLowerCase(),
      ref,
      tag: typeof input.tag === "string" && input.tag.trim().length > 0 ? input.tag.trim() : null,
    },
    version: typeof input.version === "string" && input.version.trim().length > 0 ? input.version.trim() : null,
    workflow: {
      name: workflow,
      runId: input.runId !== undefined && input.runId !== null ? String(input.runId) : null,
      runAttempt:
        input.runAttempt !== undefined && input.runAttempt !== null
          ? Number.parseInt(String(input.runAttempt), 10)
          : null,
    },
    toolchain,
    lockfiles,
    artifacts,
    jobs: normalizeJobs(input.jobs ?? []),
  };

  validateBuildMetadata(metadata);
  return metadata;
}

/**
 * Validates build metadata produced by `createBuildMetadata` or read from disk.
 * Throws on the first invalid structure with all detected problems listed.
 */
export function validateBuildMetadata(metadata) {
  const problems = [];

  if (!metadata || typeof metadata !== "object" || Array.isArray(metadata)) {
    throw new Error("Build metadata must be an object");
  }

  if (metadata.schemaVersion !== 1) problems.push("schemaVersion must be 1");
  if (metadata.application !== "RadPlan Studio") problems.push("application must be 'RadPlan Studio'");
  if (typeof metadata.generatedAt !== "string" || Number.isNaN(Date.parse(metadata.generatedAt))) {
    problems.push("generatedAt must be a valid ISO-8601 timestamp");
  }

  const source = metadata.source;
  if (!source || typeof source !== "object") {
    problems.push("source is required");
  } else {
    if (typeof source.commit !== "string" || !COMMIT_PATTERN.test(source.commit)) {
      problems.push("source.commit must be a 7-40 character hexadecimal SHA");
    }

    if (typeof source.ref !== "string" || source.ref.trim().length === 0) {
      problems.push("source.ref is required");
    }

    if (source.tag !== null && typeof source.tag !== "string") {
      problems.push("source.tag must be a string or null");
    }
  }

  const workflow = metadata.workflow;
  if (!workflow || typeof workflow !== "object" || typeof workflow.name !== "string" || workflow.name.trim().length === 0) {
    problems.push("workflow.name is required");
  }

  const lockfiles = metadata.lockfiles;
  if (!lockfiles || typeof lockfiles !== "object" || Array.isArray(lockfiles) || Object.keys(lockfiles).length === 0) {
    problems.push("lockfiles must record at least one pinned lockfile");
  } else {
    for (const [name, entry] of Object.entries(lockfiles)) {
      if (!entry || typeof entry !== "object" || !SHA256_PATTERN.test(String(entry.sha256))) {
        problems.push(`lockfiles.${name}.sha256 must be a lowercase SHA-256 hex digest`);
      }

      if (!Number.isInteger(entry?.size) || entry.size < 0) {
        problems.push(`lockfiles.${name}.size must be a non-negative integer`);
      }
    }
  }

  if (!Array.isArray(metadata.artifacts) || metadata.artifacts.length === 0) {
    problems.push("artifacts must contain at least one artifact");
  } else {
    const names = new Set();
    for (const [index, artifact] of metadata.artifacts.entries()) {
      if (!artifact || typeof artifact !== "object") {
        problems.push(`artifacts[${index}] must be an object`);
        continue;
      }

      if (typeof artifact.name !== "string" || artifact.name.trim().length === 0) {
        problems.push(`artifacts[${index}].name is required`);
      } else if (names.has(artifact.name)) {
        problems.push(`artifacts[${index}].name duplicates ${artifact.name}`);
      } else {
        names.add(artifact.name);
      }

      if (typeof artifact.kind !== "string" || artifact.kind.trim().length === 0) {
        problems.push(`artifacts[${index}].kind is required`);
      }

      if (!ARTIFACT_TYPES.has(artifact.type)) {
        problems.push(`artifacts[${index}].type must be file or directory`);
      }

      if (!Number.isInteger(artifact.size) || artifact.size < 0) {
        problems.push(`artifacts[${index}].size must be a non-negative integer`);
      }

      if (!Number.isInteger(artifact.files) || artifact.files < 0) {
        problems.push(`artifacts[${index}].files must be a non-negative integer`);
      }

      if (!SHA256_PATTERN.test(String(artifact.sha256))) {
        problems.push(`artifacts[${index}].sha256 must be a lowercase SHA-256 hex digest`);
      }
    }
  }

  if (!Array.isArray(metadata.jobs)) {
    problems.push("jobs must be an array");
  } else {
    const names = new Set();
    for (const [index, job] of metadata.jobs.entries()) {
      if (!job || typeof job !== "object") {
        problems.push(`jobs[${index}] must be an object`);
        continue;
      }

      if (typeof job.name !== "string" || job.name.trim().length === 0) {
        problems.push(`jobs[${index}].name is required`);
      } else if (names.has(job.name)) {
        problems.push(`jobs[${index}].name duplicates ${job.name}`);
      } else {
        names.add(job.name);
      }

      if (!JOB_STATUSES.has(job.status)) {
        problems.push(`jobs[${index}].status must be one of executed, not_available, failed`);
      }

      if (job.status !== "executed" && (typeof job.reason !== "string" || job.reason.trim().length === 0)) {
        problems.push(`jobs[${index}].reason is required when status is ${job.status}`);
      }
    }
  }

  if (problems.length > 0) {
    throw new Error(`Invalid build metadata: ${problems.join("; ")}`);
  }

  return true;
}

function parseArguments(argv) {
  const options = {
    tools: [],
    lockfiles: [],
    artifacts: [],
    jobs: [],
  };
  const singleFlags = new Map([
    ["--output", "output"],
    ["--commit", "commit"],
    ["--ref", "ref"],
    ["--tag", "tag"],
    ["--version", "version"],
    ["--workflow", "workflow"],
    ["--run-id", "runId"],
    ["--run-attempt", "runAttempt"],
    ["--root", "root"],
    ["--generated-at", "generatedAt"],
  ]);

  for (let index = 0; index < argv.length; index += 1) {
    const flag = argv[index];
    const value = argv[index + 1];
    if (value === undefined || value.startsWith("--")) {
      throw new Error(`Missing value for ${flag}`);
    }

    index += 1;
    if (singleFlags.has(flag)) {
      options[singleFlags.get(flag)] = value;
      continue;
    }

    if (flag === "--tool") {
      const separator = value.indexOf("=");
      if (separator <= 0 || separator === value.length - 1) {
        throw new Error(`--tool must be <name>=<version>: ${value}`);
      }

      options.tools.push([value.slice(0, separator), value.slice(separator + 1)]);
      continue;
    }

    if (flag === "--lockfile") {
      options.lockfiles.push(value);
      continue;
    }

    if (flag === "--artifact") {
      const equals = value.indexOf("=");
      const left = equals > 0 ? value.slice(0, equals) : "";
      const artifactPath = equals > 0 ? value.slice(equals + 1) : "";
      const colon = left.indexOf(":");
      if (colon <= 0 || colon === left.length - 1 || artifactPath.length === 0) {
        throw new Error(`--artifact must be <kind>:<name>=<path>: ${value}`);
      }

      options.artifacts.push({
        kind: left.slice(0, colon),
        name: left.slice(colon + 1),
        path: artifactPath,
      });
      continue;
    }

    if (flag === "--job") {
      const firstEquals = value.indexOf("=");
      if (firstEquals <= 0) {
        throw new Error(`--job must be <name>=<status>[=<reason>]: ${value}`);
      }

      const name = value.slice(0, firstEquals);
      const rest = value.slice(firstEquals + 1);
      const secondEquals = rest.indexOf("=");
      const status = secondEquals >= 0 ? rest.slice(0, secondEquals) : rest;
      const reason = secondEquals >= 0 ? rest.slice(secondEquals + 1) : undefined;
      options.jobs.push({ name, status, reason });
      continue;
    }

    throw new Error(`Unknown argument: ${flag}`);
  }

  return options;
}

export async function runCli(argv) {
  const options = parseArguments(argv);
  for (const required of ["output", "commit", "ref", "workflow"]) {
    if (!options[required]) {
      throw new Error(`Missing --${required}`);
    }
  }

  const toolchain = Object.fromEntries(options.tools);
  const metadata = await createBuildMetadata({
    root: options.root,
    commit: options.commit,
    ref: options.ref,
    tag: options.tag,
    version: options.version,
    workflow: options.workflow,
    runId: options.runId,
    runAttempt: options.runAttempt,
    generatedAt: options.generatedAt,
    toolchain,
    lockfiles: options.lockfiles.length > 0 ? options.lockfiles : undefined,
    artifacts: options.artifacts,
    jobs: options.jobs,
  });

  const outputPath = resolve(options.output);
  await mkdir(dirname(outputPath), { recursive: true });
  await writeFile(outputPath, `${JSON.stringify(metadata, null, 2)}\n`, "utf8");
  return metadata;
}

const invokedDirectly = process.argv[1] !== undefined && import.meta.url === pathToFileURL(process.argv[1]).href;
if (invokedDirectly) {
  runCli(process.argv.slice(2))
    .then((metadata) => {
      console.log(
        `Wrote build metadata (${metadata.artifacts.length} artifacts, ${metadata.jobs.length} jobs)`,
      );
    })
    .catch((error) => {
      console.error(`build-metadata: ${error.message}`);
      process.exitCode = 1;
    });
}
