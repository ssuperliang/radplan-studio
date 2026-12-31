import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { mkdtempSync, readFileSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import { generateReleaseKeyPair, signManifest } from "../../../apps/desktop/updater/manifest-signing.mjs";
import { createManifest } from "../../../deployment/desktop-installers/write-artifact-manifest.mjs";

const root = new URL("../../../", import.meta.url);
const config = JSON.parse(readFileSync(new URL("apps/desktop/src-tauri/tauri.conf.json", root), "utf8"));

const releaseKey = generateReleaseKeyPair();
const trustedDir = mkdtempSync(join(tmpdir(), "radplan-packaging-trust-"));
writeFileSync(join(trustedDir, "release-test.pub"), releaseKey.publicKey.export({ type: "spki", format: "pem" }));
const privateKeyPem = releaseKey.privateKey.export({ type: "pkcs8", format: "pem" });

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

test("release scripts require signing, manifest signing keys and verify the produced artifact", () => {
  const windows = readFileSync(new URL("deployment/desktop-installers/package-windows.ps1", root), "utf8");
  const mac = readFileSync(new URL("deployment/desktop-installers/package-macos.sh", root), "utf8");
  assert.match(windows, /RADPLAN_WINDOWS_CERT_THUMBPRINT is required/);
  assert.match(windows, /Get-AuthenticodeSignature/);
  assert.match(windows, /SignerCertificate\.Thumbprint/);
  assert.match(windows, /RADPLAN_MANIFEST_PRIVATE_KEY must point to the release Ed25519 signing key/);
  assert.match(windows, /RADPLAN_UPDATE_TRUSTED_KEYS must point to the directory/);
  assert.match(mac, /APPLE_SIGNING_IDENTITY is required/);
  assert.match(mac, /notarytool submit/);
  assert.match(mac, /stapler validate/);
  assert.match(mac, /spctl -a/);
  assert.match(mac, /RADPLAN_MANIFEST_PRIVATE_KEY must point to the release Ed25519 signing key/);
  assert.match(mac, /RADPLAN_UPDATE_TRUSTED_KEYS must point to the directory/);
});

test("manifest binds hash, size, release signature and prerequisites", () => {
  const directory = mkdtempSync(join(tmpdir(), "radplan-manifest-"));
  const artifact = join(directory, "RadPlanStudio-setup.exe");
  writeFileSync(artifact, "synthetic unsigned test fixture — not a release artifact");
  const manifest = createManifest({
    version: "0.1.0",
    platform: "windows-x64",
    artifact,
    signatureStatus: "verified",
    generatedAt: "2026-12-31T00:00:00.000Z",
    signingKey: privateKeyPem,
    publicKeyId: "release-test",
  });
  assert.equal(manifest.prerequisites.developerSdkRequired, false);
  assert.equal(manifest.prerequisites.localDatabaseRequired, false);
  assert.equal(manifest.prerequisites.webView2, "bundled-offline-installer");
  assert.equal(manifest.artifact.sha256.length, 64);
  assert.equal(manifest.signature.algorithm, "ed25519");
  assert.equal(manifest.signature.publicKeyId, "release-test");
  const manifestPath = join(directory, "setup.manifest.json");
  writeFileSync(manifestPath, JSON.stringify(manifest));
  const output = execFileSync(
    process.execPath,
    [new URL("deployment/desktop-installers/verify-artifact-manifest.mjs", root).pathname, manifestPath, "--trusted-keys", trustedDir],
    { encoding: "utf8" },
  );
  assert.match(output, /release signature \(key release-test\)/);
  assert.match(output, /prerequisites verified/);
});

test("manifest creation refuses to produce an unsigned release manifest", () => {
  const directory = mkdtempSync(join(tmpdir(), "radplan-manifest-negative-"));
  const artifact = join(directory, "RadPlanStudio-setup.exe");
  writeFileSync(artifact, "original");
  assert.throws(() => createManifest({ version: "0.1.0", platform: "windows-x64", artifact, signatureStatus: "unsigned", generatedAt: "now", signingKey: privateKeyPem, publicKeyId: "release-test" }), /requires signature status/);
  assert.throws(() => createManifest({ version: "0.1.0", platform: "windows-x64", artifact, signatureStatus: "verified", generatedAt: "now" }), /must be signed/);
  assert.throws(() => createManifest({ version: "0.1.0", platform: "windows-x64", artifact, signatureStatus: "verified", generatedAt: "now", signingKey: privateKeyPem }), /must be signed/);
});

test("verification rejects tampered manifest bodies and wrong trusted stores", () => {
  const directory = mkdtempSync(join(tmpdir(), "radplan-manifest-tamper-"));
  const artifact = join(directory, "RadPlanStudio-setup.exe");
  writeFileSync(artifact, "original");
  const manifest = createManifest({ version: "0.1.0", platform: "windows-x64", artifact, signatureStatus: "verified", generatedAt: "now", signingKey: privateKeyPem, publicKeyId: "release-test" });
  const manifestPath = join(directory, "setup.manifest.json");
  writeFileSync(manifestPath, JSON.stringify(manifest));

  // Artifact tampering keeps a valid signature but fails the hash binding.
  writeFileSync(artifact, "tampered");
  assert.throws(
    () => execFileSync(process.execPath, [new URL("deployment/desktop-installers/verify-artifact-manifest.mjs", root).pathname, manifestPath, "--trusted-keys", trustedDir]),
    /SHA-256 mismatch/,
  );

  // Manifest body tampering invalidates the embedded release signature.
  writeFileSync(artifact, "original");
  const resigned = signManifest(JSON.parse(readFileSync(manifestPath, "utf8")), privateKeyPem, "release-test");
  resigned.version = "9.9.9";
  writeFileSync(manifestPath, JSON.stringify(resigned));
  assert.throws(
    () => execFileSync(process.execPath, [new URL("deployment/desktop-installers/verify-artifact-manifest.mjs", root).pathname, manifestPath, "--trusted-keys", trustedDir]),
    /does not match its content/,
  );

  // No trusted store configured: fail closed instead of skipping verification.
  assert.throws(
    () => execFileSync(process.execPath, [new URL("deployment/desktop-installers/verify-artifact-manifest.mjs", root).pathname, manifestPath]),
    /trusted key store is required/,
  );
});
