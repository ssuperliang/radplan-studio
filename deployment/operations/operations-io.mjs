import { mkdirSync, openSync, readFileSync, renameSync, unlinkSync, writeSync, closeSync } from "node:fs";
import { dirname } from "node:path";

/** Uniform failure for the operations CLIs: actionable error; the CLI entry maps it to exit 1. */
export function fail(message) {
  throw new OperationsError(message);
}

/** CLI entry wrapper: prints actionable failures and sets a non-zero exit code. */
export function runCliAsMain(run, argv) {
  try {
    const status = run(argv);
    if (typeof status === "number" && status !== 0) {
      process.exitCode = status;
    }
  } catch (error) {
    if (error instanceof OperationsError) {
      process.stderr.write(`Backup/restore operation failed: ${error.message}\n`);
      process.exitCode = 1;
      return;
    }
    throw error;
  }
}

export class OperationsError extends Error {}

export function isSha256(value) {
  return typeof value === "string" && /^[0-9a-f]{64}$/.test(value);
}

export function readMemberFile(path, label) {
  try {
    return readFileSync(path, "utf8");
  } catch (error) {
    fail(`${label} cannot be read at '${path}': ${error.code ?? error.message}`);
  }
}

/**
 * Atomic JSON write: temp file in the target directory + rename, so an interrupted run leaves
 * either the previous output or no output — never a partial verdict/manifest.
 */
export function writeJsonAtomically(filePath, data, { writeFile, makeDirectory, rename, remove } = {}) {
  const writeFileOp = writeFile ?? defaultWriteFile;
  const makeDirectoryOp = makeDirectory ?? ((dir) => mkdirSync(dir, { recursive: true }));
  const renameOp = rename ?? renameSync;
  const removeOp = remove ?? ((path) => {
    try {
      unlinkSync(path);
    } catch {
      // Best-effort temp cleanup.
    }
  });

  makeDirectoryOp(dirname(filePath));
  const tempPath = `${filePath}.staging-${process.pid}`;
  try {
    writeFileOp(tempPath, `${JSON.stringify(data, null, 2)}\n`);
    renameOp(tempPath, filePath);
  } catch (error) {
    removeOp(tempPath);
    throw error;
  }
}

function defaultWriteFile(filePath, content) {
  const fd = openSync(filePath, "w");
  try {
    writeSync(fd, content);
  } finally {
    closeSync(fd);
  }
}
