import { readFileSync, statSync } from "node:fs";
import { dirname, join } from "node:path";
import { sha256FileStreaming, verifyManifestSignature } from "../../apps/desktop/updater/manifest-signing.mjs";

const argv = process.argv.slice(2);
const positional = [];
let trustedKeys;
for (let index = 0; index < argv.length; index += 1) {
  if (argv[index] === "--trusted-keys") {
    trustedKeys = argv[index + 1];
    index += 1;
  } else {
    positional.push(argv[index]);
  }
}
const [manifestPath] = positional;
if (!manifestPath) throw new Error("Usage: node verify-artifact-manifest.mjs <manifest.json> [--trusted-keys <dir>]");
trustedKeys ??= process.env.RADPLAN_UPDATE_TRUSTED_KEYS;
if (!trustedKeys) {
  throw new Error("A trusted key store is required; pass --trusted-keys <dir> or set RADPLAN_UPDATE_TRUSTED_KEYS.");
}
const manifest = JSON.parse(readFileSync(manifestPath, "utf8"));
if (manifest.schemaVersion !== 1 || manifest.application !== "RadPlan Studio") throw new Error("Unsupported artifact manifest");
const keyId = verifyManifestSignature(manifest, trustedKeys);
const expectedSignature = manifest.platform === "windows-x64" ? "verified" : "notarized";
if (manifest.signature?.status !== expectedSignature) throw new Error("Artifact signature evidence is not release-qualified");
const artifactPath = join(dirname(manifestPath), manifest.artifact.fileName);
const actualHash = sha256FileStreaming(artifactPath);
if (actualHash !== manifest.artifact.sha256) throw new Error(`SHA-256 mismatch for ${artifactPath}`);
if (statSync(artifactPath).size !== manifest.artifact.bytes) throw new Error(`Size mismatch for ${artifactPath}`);
if (manifest.prerequisites.developerSdkRequired || manifest.prerequisites.localDatabaseRequired) throw new Error("Connected client must not require SDKs or a local database");
console.log(`${manifest.application} ${manifest.version} ${manifest.platform}: release signature (key ${keyId}), hash, size, signature evidence and prerequisites verified.`);
