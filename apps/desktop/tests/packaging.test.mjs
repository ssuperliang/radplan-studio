import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { mkdtempSync, readFileSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import { createManifest } from "../../../deployment/desktop-installers/write-artifact-manifest.mjs";

const root = new URL("../../../", import.meta.url);
const config = JSON.parse(readFileSync(new URL("apps/desktop/src-tauri/tauri.conf.json", root), "utf8"));

test("connected Windows install bundles WebView2 offline and needs no database", () => {
  assert.equal(config.bundle.windows.webviewInstallMode.type, "offlineInstaller");
  assert.equal(config.bundle.windows.webviewInstallMode.silent, true);
  assert.equal(config.bundle.windows.nsis.installMode, "currentUser");
});

test("macOS package has a supported baseline and no entitlement exceptions", () => {
  assert.equal(config.bundle.macOS.minimumSystemVersion, "14.0");
  const entitlements = readFileSync(new URL("apps/desktop/src-tauri/entitlements.plist", root), "utf8");
  const active = entitlements.replace(/<!--[\s\S]*?-->/g, "");
  assert.match(active, /<dict\s*\/>/);
  assert.doesNotMatch(active, /<key>/);
});

test("release scripts require signing and verify the produced artifact", () => {
  const windows = readFileSync(new URL("deployment/desktop-installers/package-windows.ps1", root), "utf8");
  const mac = readFileSync(new URL("deployment/desktop-installers/package-macos.sh", root), "utf8");
  assert.match(windows, /RADPLAN_WINDOWS_CERT_THUMBPRINT is required/);
  assert.match(windows, /Get-AuthenticodeSignature/);
  assert.match(windows, /SignerCertificate\.Thumbprint/);
  assert.match(mac, /APPLE_SIGNING_IDENTITY is required/);
  assert.match(mac, /notarytool submit/);
  assert.match(mac, /stapler validate/);
  assert.match(mac, /spctl -a/);
});

test("manifest binds hash, size, signature evidence and prerequisites", () => {
  const directory = mkdtempSync(join(tmpdir(), "radplan-manifest-"));
  const artifact = join(directory, "RadPlanStudio-setup.exe");
  writeFileSync(artifact, "synthetic unsigned test fixture — not a release artifact");
  const manifest = createManifest({
    version: "0.1.0",
    platform: "windows-x64",
    artifact,
    signatureStatus: "verified",
    generatedAt: "2026-12-31T00:00:00.000Z",
  });
  assert.equal(manifest.prerequisites.developerSdkRequired, false);
  assert.equal(manifest.prerequisites.localDatabaseRequired, false);
  assert.equal(manifest.prerequisites.webView2, "bundled-offline-installer");
  assert.equal(manifest.artifact.sha256.length, 64);
  const manifestPath = join(directory, "setup.manifest.json");
  writeFileSync(manifestPath, JSON.stringify(manifest));
  const output = execFileSync(process.execPath, [new URL("deployment/desktop-installers/verify-artifact-manifest.mjs", root).pathname, manifestPath], { encoding: "utf8" });
  assert.match(output, /prerequisites verified/);
});

test("manifest rejects unsigned packages and artifact tampering", () => {
  const directory = mkdtempSync(join(tmpdir(), "radplan-manifest-negative-"));
  const artifact = join(directory, "RadPlanStudio-setup.exe");
  writeFileSync(artifact, "original");
  assert.throws(() => createManifest({ version: "0.1.0", platform: "windows-x64", artifact, signatureStatus: "unsigned", generatedAt: "now" }), /requires signature status/);
  const manifest = createManifest({ version: "0.1.0", platform: "windows-x64", artifact, signatureStatus: "verified", generatedAt: "now" });
  const manifestPath = join(directory, "setup.manifest.json");
  writeFileSync(manifestPath, JSON.stringify(manifest));
  writeFileSync(artifact, "tampered");
  assert.throws(() => execFileSync(process.execPath, [new URL("deployment/desktop-installers/verify-artifact-manifest.mjs", root).pathname, manifestPath]), /SHA-256 mismatch/);
});
