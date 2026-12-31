import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { createHash } from "node:crypto";
import { mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import {
  UpdateError,
  activateUpdate,
  readInstallationStatus,
  recoverInterrupted,
  repairInstallation,
  rollbackUpdate,
  stageUpdate,
} from "../updater/update-controller.mjs";

function fixture(root, version) {
  const bytes = Buffer.from(`synthetic RadPlan package ${version}`);
  const artifactPath = join(root, `package-${version}.bin`);
  writeFileSync(artifactPath, bytes);
  const manifest = {
    schemaVersion: 1,
    application: "RadPlan Studio",
    version,
    platform: "windows-x64",
    generatedAt: "2026-12-31T00:00:00.000Z",
    artifact: { fileName: `RadPlanStudio-${version}.exe`, bytes: bytes.length, sha256: createHash("sha256").update(bytes).digest("hex") },
    signature: { status: "verified" },
    prerequisites: { developerSdkRequired: false, localDatabaseRequired: false, webView2: "bundled-offline-installer" },
  };
  const manifestPath = join(root, `package-${version}.manifest.json`);
  writeFileSync(manifestPath, JSON.stringify(manifest));
  return { artifactPath, manifestPath };
}

function newInstall() {
  const root = mkdtempSync(join(tmpdir(), "radplan-update-"));
  mkdirSync(join(root, "data"), { recursive: true });
  writeFileSync(join(root, "data", "settings.json"), '{"language":"en","machine":"Linac A"}\n');
  writeFileSync(join(root, "data", "connection.json"), '{"name":"Site server"}\n');
  return root;
}

function dataSnapshot(root) {
  return {
    settings: readFileSync(join(root, "data", "settings.json"), "utf8"),
    connection: readFileSync(join(root, "data", "connection.json"), "utf8"),
  };
}

test("upgrade stages then activates while preserving settings and previous version", () => {
  const root = newInstall();
  const before = dataSnapshot(root);
  const first = fixture(root, "0.1.0");
  stageUpdate(root, { ...first, version: "0.1.0", platform: "windows-x64" });
  activateUpdate(root, "0.1.0", {}, "windows-x64");
  const second = fixture(root, "0.2.0");
  stageUpdate(root, { ...second, version: "0.2.0", platform: "windows-x64" });
  const result = activateUpdate(root, "0.2.0", {}, "windows-x64");
  assert.equal(result.status, "activated");
  assert.deepEqual(readInstallationStatus(root).state, {
    schemaVersion: 1,
    currentVersion: "0.2.0",
    previousVersion: "0.1.0",
    lastGoodVersion: "0.2.0",
    activatedAt: readInstallationStatus(root).state.activatedAt,
  });
  assert.equal(readInstallationStatus(root).activeValid, true);
  assert.deepEqual(dataSnapshot(root), before);
});

test("rollback returns to previous verified version and preserves data", () => {
  const root = newInstall();
  const before = dataSnapshot(root);
  stageUpdate(root, { ...fixture(root, "0.1.0"), version: "0.1.0", platform: "windows-x64" });
  activateUpdate(root, "0.1.0", {}, "windows-x64");
  stageUpdate(root, { ...fixture(root, "0.2.0"), version: "0.2.0", platform: "windows-x64" });
  activateUpdate(root, "0.2.0", {}, "windows-x64");
  const result = rollbackUpdate(root);
  assert.deepEqual({ from: result.fromVersion, to: result.toVersion }, { from: "0.2.0", to: "0.1.0" });
  assert.equal(readInstallationStatus(root).state.currentVersion, "0.1.0");
  assert.equal(readInstallationStatus(root).state.lastGoodVersion, "0.1.0");
  assert.deepEqual(dataSnapshot(root), before);
});

test("failed activation restores the previous pointer and reports recovery guidance", () => {
  const root = newInstall();
  const before = dataSnapshot(root);
  stageUpdate(root, { ...fixture(root, "0.1.0"), version: "0.1.0", platform: "windows-x64" });
  activateUpdate(root, "0.1.0", {}, "windows-x64");
  stageUpdate(root, { ...fixture(root, "0.2.0"), version: "0.2.0", platform: "windows-x64" });
  assert.throws(
    () => activateUpdate(root, "0.2.0", { startService: () => { throw new Error("service did not start"); } }, "windows-x64"),
    (error) => error instanceof UpdateError && error.code === "activation_failed" && error.rolledBack === true && error.remediation.includes("previous version was restored"),
  );
  assert.equal(readInstallationStatus(root).state.currentVersion, "0.1.0");
  assert.equal(JSON.parse(readFileSync(join(root, "state", "journal.json"), "utf8")).status, "failed");
  assert.deepEqual(dataSnapshot(root), before);
});

test("failed rollback restores original active pointer", () => {
  const root = newInstall();
  stageUpdate(root, { ...fixture(root, "0.1.0"), version: "0.1.0", platform: "windows-x64" });
  activateUpdate(root, "0.1.0", {}, "windows-x64");
  stageUpdate(root, { ...fixture(root, "0.2.0"), version: "0.2.0", platform: "windows-x64" });
  activateUpdate(root, "0.2.0", {}, "windows-x64");
  assert.throws(
    () => rollbackUpdate(root, { activate: () => { throw new Error("disk adapter failed"); } }),
    (error) => error instanceof UpdateError && error.code === "rollback_failed" && error.rolledBack === true,
  );
  assert.equal(readInstallationStatus(root).state.currentVersion, "0.2.0");
});

test("repair falls back to verified previous version when active package is corrupt", () => {
  const root = newInstall();
  const before = dataSnapshot(root);
  stageUpdate(root, { ...fixture(root, "0.1.0"), version: "0.1.0", platform: "windows-x64" });
  activateUpdate(root, "0.1.0", {}, "windows-x64");
  stageUpdate(root, { ...fixture(root, "0.2.0"), version: "0.2.0", platform: "windows-x64" });
  activateUpdate(root, "0.2.0", {}, "windows-x64");
  writeFileSync(join(root, "versions", "0.2.0", "package.bin"), "corrupted");
  assert.equal(readInstallationStatus(root).activeValid, false);
  const result = repairInstallation(root);
  assert.equal(result.status, "repaired");
  assert.equal(result.corruptedVersion, "0.2.0");
  assert.equal(readInstallationStatus(root).state.currentVersion, "0.1.0");
  assert.deepEqual(dataSnapshot(root), before);
});

test("repair fails closed with reinstall guidance when no valid version remains", () => {
  const root = newInstall();
  const before = dataSnapshot(root);
  stageUpdate(root, { ...fixture(root, "0.1.0"), version: "0.1.0", platform: "windows-x64" });
  activateUpdate(root, "0.1.0", {}, "windows-x64");
  writeFileSync(join(root, "versions", "0.1.0", "package.bin"), "corrupted");
  assert.throws(
    () => repairInstallation(root),
    (error) => error instanceof UpdateError && error.code === "repair_failed" && error.remediation.includes("data/ are preserved"),
  );
  assert.deepEqual(dataSnapshot(root), before);
});

test("recover restores the from-version after an interrupted activation journal", () => {
  const root = newInstall();
  stageUpdate(root, { ...fixture(root, "0.1.0"), version: "0.1.0", platform: "windows-x64" });
  activateUpdate(root, "0.1.0", {}, "windows-x64");
  stageUpdate(root, { ...fixture(root, "0.2.0"), version: "0.2.0", platform: "windows-x64" });
  writeFileSync(join(root, "state", "current.json"), JSON.stringify({ schemaVersion: 1, currentVersion: "0.2.0", previousVersion: "0.1.0", lastGoodVersion: "0.2.0" }));
  writeFileSync(join(root, "state", "journal.json"), JSON.stringify({ schemaVersion: 1, status: "activating", fromVersion: "0.1.0", toVersion: "0.2.0" }));
  const result = recoverInterrupted(root);
  assert.equal(result.status, "recovered");
  assert.equal(result.restoredVersion, "0.1.0");
  assert.equal(readInstallationStatus(root).state.currentVersion, "0.1.0");
});

test("rejects unsigned, tampered, mismatched, downgrade and path-traversal inputs", () => {
  const root = newInstall();
  const first = fixture(root, "0.1.0");
  const badManifest = JSON.parse(readFileSync(first.manifestPath, "utf8"));
  badManifest.signature.status = "unsigned";
  writeFileSync(first.manifestPath, JSON.stringify(badManifest));
  assert.throws(() => stageUpdate(root, { ...first, version: "0.1.0", platform: "windows-x64" }), /signature evidence/);

  const second = fixture(root, "0.2.0");
  writeFileSync(second.artifactPath, "tampered");
  assert.throws(() => stageUpdate(root, { ...second, version: "0.2.0", platform: "windows-x64" }), /hash/);

  const valid = fixture(root, "0.2.0");
  assert.throws(() => stageUpdate(root, { ...valid, version: "0.2.0", platform: "macos-arm64" }), /does not match this target/);
  assert.throws(() => stageUpdate(root, { ...fixture(root, "0.1.0"), version: "../0.1.0", platform: "windows-x64" }), /not a three-part/);

  stageUpdate(root, { ...valid, version: "0.2.0", platform: "windows-x64" });
  activateUpdate(root, "0.2.0", {}, "windows-x64");
  stageUpdate(root, { ...fixture(root, "0.1.0"), version: "0.1.0", platform: "windows-x64" });
  assert.throws(() => activateUpdate(root, "0.1.0", {}, "windows-x64"), /downgrade_not_allowed|Cannot activate/);
});

test("updater CLI exposes status as JSON with explicit root", () => {
  const root = newInstall();
  stageUpdate(root, { ...fixture(root, "0.1.0"), version: "0.1.0", platform: "windows-x64" });
  activateUpdate(root, "0.1.0", {}, "windows-x64");
  const cli = new URL("../scripts/upgrade.mjs", import.meta.url).pathname;
  const output = execFileSync(process.execPath, [cli, "status", "--root", root], { encoding: "utf8" });
  const status = JSON.parse(output);
  assert.equal(status.state.currentVersion, "0.1.0");
  assert.equal(status.activeValid, true);
});
