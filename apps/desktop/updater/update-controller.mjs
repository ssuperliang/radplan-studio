import { randomUUID } from "node:crypto";
import {
  copyFileSync,
  existsSync,
  mkdirSync,
  readFileSync,
  renameSync,
  rmSync,
  statSync,
  writeFileSync,
} from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { sha256FileStreaming, verifyManifestSignature } from "./manifest-signing.mjs";

const supportedPlatforms = new Set(["windows-x64", "macos-arm64", "macos-x64"]);
const versionPattern = /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/;

// Trusted release signing keys: explicit calls override the module configuration, which overrides
// the environment, which overrides the key store shipped next to this updater. An empty store is
// valid but fail-closed: nothing installs until a release public key is pinned.
const shippedTrustedKeysDir = join(dirname(fileURLToPath(import.meta.url)), "trusted-keys");
let configuredTrustedKeysDir;

/** Pins the trusted manifest signing key store for this process (used by hosts and tests). */
export function setTrustedKeysDirectory(directory) {
  configuredTrustedKeysDirectoryCheck(directory);
  configuredTrustedKeysDir = directory;
}

function configuredTrustedKeysDirectoryCheck(directory) {
  if (directory !== undefined && (typeof directory !== "string" || directory.length === 0)) {
    throw new UpdateError("invalid_trusted_keys", "The trusted key store must be a non-empty directory path.", "Point the trusted key store at a directory containing '<keyId>.pub' PEM files.");
  }
}

function trustedKeysDir(explicit) {
  if (explicit !== undefined) {
    configuredTrustedKeysDirectoryCheck(explicit);
    return explicit;
  }
  if (configuredTrustedKeysDir !== undefined) return configuredTrustedKeysDir;
  if (process.env.RADPLAN_UPDATE_TRUSTED_KEYS) return process.env.RADPLAN_UPDATE_TRUSTED_KEYS;
  return shippedTrustedKeysDir;
}

export class UpdateError extends Error {
  constructor(code, message, remediation, options = {}) {
    super(message, { cause: options.cause });
    this.name = "UpdateError";
    this.code = code;
    this.remediation = remediation;
    this.rolledBack = options.rolledBack ?? false;
  }
}

function assertRoot(root) {
  if (!root || typeof root !== "string") throw new UpdateError("invalid_root", "An explicit install root is required.", "Pass a managed installation directory.");
}
function assertVersion(version) {
  if (!versionPattern.test(version)) {
    throw new UpdateError("invalid_version", `Version '${version}' is not a three-part numeric version.`, "Use a version like 0.1.0; no paths or pre-release labels are accepted by the updater.");
  }
}
function compareVersions(left, right) {
  const a = left.split(".").map(Number);
  const b = right.split(".").map(Number);
  for (let index = 0; index < 3; index += 1) {
    if (a[index] !== b[index]) return a[index] - b[index];
  }
  return 0;
}
function paths(root) {
  return {
    stateDir: join(root, "state"),
    state: join(root, "state", "current.json"),
    journal: join(root, "state", "journal.json"),
    versions: join(root, "versions"),
    data: join(root, "data"),
  };
}
function writeJsonAtomic(file, value) {
  const temporary = `${file}.tmp-${randomUUID()}`;
  writeFileSync(temporary, `${JSON.stringify(value, null, 2)}\n`);
  renameSync(temporary, file);
  // Rename is atomic on the same filesystem; the temporary file is never observed as state.
}
function readJson(file) {
  return JSON.parse(readFileSync(file, "utf8"));
}

function verifyManifest(manifest, artifactPath, platform, keysDirectory) {
  if (!manifest || manifest.schemaVersion !== 1 || manifest.application !== "RadPlan Studio") {
    throw new UpdateError("invalid_manifest", "The update manifest is not a RadPlan Studio v1 artifact manifest.", "Rebuild the release manifest with deployment/desktop-installers.");
  }
  assertVersion(manifest.version);
  if (!supportedPlatforms.has(manifest.platform) || manifest.platform !== platform) {
    throw new UpdateError("platform_mismatch", `Package platform ${manifest.platform} does not match this target (${platform}).`, "Download the installer for the exact OS and architecture.");
  }
  // Trust anchor: the manifest must carry an Ed25519 signature made by a pinned release key.
  // `signature.status` below is OS signing evidence recorded at packaging time, not a trust anchor.
  try {
    verifyManifestSignature(manifest, keysDirectory);
  } catch (error) {
    throw new UpdateError(
      "untrusted_manifest",
      `The update manifest failed release-signature verification: ${error instanceof Error ? error.message : String(error)}`,
      "Install only packages signed by the approved release key; verify the trusted key store and rebuild the manifest with deployment/desktop-installers.",
      { cause: error instanceof Error ? error : undefined },
    );
  }
  const expected = manifest.platform === "windows-x64" ? "verified" : "notarized";
  if (manifest.signature?.status !== expected) {
    throw new UpdateError("unsigned_package", "The update package lacks target-OS signature evidence.", "Only install packages whose manifest records a verified Authenticode signature or completed notarization.");
  }
  if (!manifest.prerequisites || manifest.prerequisites.developerSdkRequired !== false || manifest.prerequisites.localDatabaseRequired !== false) {
    throw new UpdateError("invalid_prerequisites", "Connected-client package incorrectly requires a developer SDK or local database.", "Use a connected-client release package; do not add local database prerequisites.");
  }
  if (typeof manifest.artifact?.bytes !== "number" || typeof manifest.artifact?.sha256 !== "string") {
    throw new UpdateError("invalid_manifest", "The manifest is missing the artifact hash and size binding.", "Rebuild the release manifest with deployment/desktop-installers.");
  }
  // Stream the artifact through SHA-256 in bounded chunks: installers can be hundreds of MB
  // and must never be read into memory as a single buffer.
  const { size } = statSync(artifactPath);
  const actualHash = sha256FileStreaming(artifactPath);
  if (size !== manifest.artifact.bytes || actualHash !== manifest.artifact.sha256) {
    throw new UpdateError("hash_mismatch", "The update package does not match its signed manifest hash/size.", "Download the package again from the approved release; do not install a modified artifact.");
  }
}

function stagedPaths(root, version) {
  assertVersion(version);
  const directory = join(paths(root).versions, version);
  return { directory, package: join(directory, "package.bin"), manifest: join(directory, "manifest.json") };
}

function verifyStaged(root, version, platform) {
  const staged = stagedPaths(root, version);
  if (!existsSync(staged.package) || !existsSync(staged.manifest)) {
    throw new UpdateError("not_staged", `Version ${version} has not been completely staged.`, "Stage a verified update package before activating it.");
  }
  const manifest = readJson(staged.manifest);
  if (manifest.version !== version) {
    throw new UpdateError("manifest_mismatch", "The staged manifest belongs to another version.", "Restage the intended version; never mix version directories.");
  }
  verifyManifest(manifest, staged.package, platform ?? manifest.platform, trustedKeysDir());
  return manifest;
}

function readState(root) {
  const file = paths(root).state;
  return existsSync(file) ? readJson(file) : null;
}

function writeState(root, state) {
  mkdirSync(paths(root).stateDir, { recursive: true });
  writeJsonAtomic(paths(root).state, state);
}

function writeJournal(root, journal) {
  mkdirSync(paths(root).stateDir, { recursive: true });
  writeJsonAtomic(paths(root).journal, journal);
}

function clearJournal(root) {
  rmSync(paths(root).journal, { force: true });
}

/** Copies a verified package into versions/<version>; never changes the active version or data/. */
export function stageUpdate(root, { version, artifactPath, manifestPath, platform, trustedKeysDirectory, now = new Date().toISOString() }) {
  assertRoot(root);
  assertVersion(version);
  if (!supportedPlatforms.has(platform)) {
    throw new UpdateError("unsupported_platform", `Platform ${platform} is not qualified for updates.`, "Use a supported Windows x64 or macOS release package (see ADR-023).");
  }
  const manifest = readJson(manifestPath);
  if (manifest.version !== version) {
    throw new UpdateError("manifest_mismatch", "The requested version does not match the manifest.", "Select the version recorded in the release manifest.");
  }
  verifyManifest(manifest, artifactPath, platform, trustedKeysDir(trustedKeysDirectory));

  const staged = stagedPaths(root, version);
  mkdirSync(staged.directory, { recursive: true });
  mkdirSync(paths(root).data, { recursive: true });
  const temporary = `${staged.package}.tmp-${randomUUID()}`;
  try {
    copyFileSync(artifactPath, temporary);
    if (sha256FileStreaming(temporary) !== manifest.artifact.sha256) {
      throw new UpdateError("hash_mismatch", "The copied package failed verification.", "Retry staging; check free disk space and storage integrity.");
    }
    renameSync(temporary, staged.package);
    // stagedAt is installer-local bookkeeping; the embedded release signature excludes it, so the
    // signed manifest can be re-verified verbatim after staging.
    writeJsonAtomic(staged.manifest, { ...manifest, stagedAt: now });
  } finally {
    rmSync(temporary, { force: true });
  }
  return { status: "staged", version, platform };
}

/** Switches the active pointer to a previously staged version with rollback on any failure. */
export function activateUpdate(root, version, hooks = {}, platform, now = new Date().toISOString()) {
  assertRoot(root);
  assertVersion(version);
  verifyStaged(root, version);
  const state = readState(root);
  const from = state?.currentVersion ?? null;
  if (from === version) return { status: "already-active", version };
  if (from && compareVersions(version, from) < 0) {
    throw new UpdateError("downgrade_not_allowed", `Cannot activate ${version} over ${from} as an upgrade.`, "Use the explicit rollback operation to return to a known-good version.");
  }

  const nextState = {
    schemaVersion: 1,
    currentVersion: version,
    previousVersion: from,
    lastGoodVersion: version,
    activatedAt: now,
  };
  const journal = { schemaVersion: 1, status: "activating", fromVersion: from, toVersion: version, startedAt: now };
  writeJournal(root, journal);
  try {
    hooks.stopService?.();
    writeState(root, nextState);
    hooks.activate?.(version);
    hooks.startService?.();
    writeJournal(root, { ...journal, status: "complete", completedAt: new Date().toISOString() });
  } catch (error) {
    let restored = false;
    try {
      if (from) writeState(root, state);
      else rmSync(paths(root).state, { force: true });
      restored = true;
    } catch {
      restored = false;
    }
    if (restored && from) {
      try {
        hooks.startService?.();
      } catch {
        // The pointer is restored; a failed service restart keeps the case actionable but does not corrupt state.
      }
    }
    writeJournal(root, {
      ...journal,
      status: "failed",
      failedAt: new Date().toISOString(),
      message: error instanceof Error ? error.message : String(error),
      restored,
    });
    throw new UpdateError(
      "activation_failed",
      `Update ${from ?? "(none)"} -> ${version} failed while ${error instanceof Error ? error.message : "activating"}.`,
      restored
        ? "The previous version was restored and data was not modified. Inspect the journal, then retry or repair."
        : "Automatic restoration did not complete. Run recover or repair before starting the workspace; data was not modified.",
      { rolledBack: restored },
    );
  }
  return { status: "activated", fromVersion: from, toVersion: version };
}

/** Explicitly returns to the previous version; restores the original pointer if rollback fails. */
export function rollbackUpdate(root, hooks = {}, now = new Date().toISOString()) {
  assertRoot(root);
  const state = readState(root);
  const target = state?.previousVersion;
  if (!state || !target) {
    throw new UpdateError("no_previous_version", "There is no recorded previous version to roll back to.", "Install a signed package or use repair to validate the current installation.");
  }
  verifyStaged(root, target);
  const journal = { schemaVersion: 1, status: "rolling_back", fromVersion: state.currentVersion, toVersion: target, startedAt: now };
  writeJournal(root, journal);
  try {
    hooks.stopService?.();
    writeState(root, {
      schemaVersion: 1,
      currentVersion: target,
      previousVersion: state.currentVersion,
      lastGoodVersion: target,
      rolledBackAt: now,
    });
    hooks.activate?.(target);
    hooks.startService?.();
    writeJournal(root, { ...journal, status: "complete", completedAt: new Date().toISOString() });
  } catch (error) {
    let restored = false;
    try {
      writeState(root, state);
      restored = true;
      hooks.startService?.();
    } catch {
      restored = false;
    }
    writeJournal(root, {
      ...journal,
      status: "failed",
      failedAt: new Date().toISOString(),
      message: error instanceof Error ? error.message : String(error),
      restored,
    });
    throw new UpdateError(
      "rollback_failed",
      `Rollback to ${target} failed; ${restored ? "the previous active version was restored." : "the active version could not be restored automatically."}`,
      restored ? "Inspect the journal and retry rollback or run repair." : "Run recover before starting the workspace; user data was not modified.",
      { rolledBack: restored },
    );
  }
  return { status: "rolled_back", fromVersion: state.currentVersion, toVersion: target };
}

/** Restores state after a process interruption during activation or rollback. */
export function recoverInterrupted(root) {
  assertRoot(root);
  const journalFile = paths(root).journal;
  if (!existsSync(journalFile)) return { status: "nothing_to_recover" };
  const journal = readJson(journalFile);
  if (journal.status !== "activating" && journal.status !== "rolling_back") {
    clearJournal(root);
    return { status: "nothing_to_recover" };
  }
  const from = journal.fromVersion;
  if (from) {
    try {
      verifyStaged(root, from);
    } catch {
      throw new UpdateError(
        "recovery_failed",
        `Interrupted ${journal.status} from ${from} cannot be restored because that version is missing or corrupt.`,
        "Run repair or reinstall the signed package into this install root. Data under data/ is untouched.",
      );
    }
    writeState(root, {
      schemaVersion: 1,
      currentVersion: from,
      previousVersion: journal.toVersion,
      lastGoodVersion: from,
      recoveredAt: new Date().toISOString(),
    });
  } else {
    rmSync(paths(root).state, { force: true });
  }
  writeJournal(root, { ...journal, status: "recovered", recoveredAt: new Date().toISOString() });
  return { status: "recovered", restoredVersion: from };
}

/**
 * Verifies the active package. If corrupt, recovers an interrupted journal or falls back to the
 * verified previous version; otherwise fails with reinstall guidance and leaves data/ untouched.
 */
export function repairInstallation(root, hooks = {}) {
  assertRoot(root);
  const recovered = recoverInterrupted(root);
  const state = readState(root);
  if (!state?.currentVersion) {
    return { ...recovered, status: recovered.status === "nothing_to_recover" ? "no_active_installation" : recovered.status };
  }
  let activeProblem = null;
  try {
    verifyStaged(root, state.currentVersion);
  } catch (error) {
    activeProblem = error;
  }
  if (!activeProblem) return { ...recovered, status: recovered.status === "recovered" ? "recovered" : "healthy", version: state.currentVersion };

  if (state.previousVersion) {
    try {
      verifyStaged(root, state.previousVersion);
      const result = rollbackUpdate(root, hooks);
      return { ...recovered, ...result, status: "repaired", corruptedVersion: state.currentVersion };
    } catch (error) {
      throw new UpdateError(
        "repair_failed",
        `Active version ${state.currentVersion} is invalid and rollback to ${state.previousVersion} failed: ${error instanceof Error ? error.message : "unknown error"}`,
        "Reinstall the signed package into this install root. User data and settings under data/ are preserved.",
      );
    }
  }
  throw new UpdateError(
    "repair_failed",
    `Active version ${state.currentVersion} failed integrity verification and no previous version is available.`,
    "Reinstall the signed package into this install root. User data and settings under data/ are preserved.",
  );
}

export function readInstallationStatus(root) {
  assertRoot(root);
  const state = readState(root);
  const journalFile = paths(root).journal;
  let activeValid = false;
  if (state?.currentVersion) {
    try {
      verifyStaged(root, state.currentVersion);
      activeValid = true;
    } catch {
      activeValid = false;
    }
  }
  return {
    state,
    activeValid,
    pendingJournal: existsSync(journalFile) ? readJson(journalFile) : null,
  };
}
