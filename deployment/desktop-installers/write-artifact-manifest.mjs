import { readFileSync, statSync, writeFileSync } from "node:fs";
import { basename, resolve } from "node:path";
import { sha256FileStreaming, signManifest } from "../../apps/desktop/updater/manifest-signing.mjs";

function argumentsOf(argv) {
  const values = {};
  for (let index = 0; index < argv.length; index += 2) {
    const key = argv[index];
    if (!key?.startsWith("--") || !argv[index + 1]) throw new Error("Arguments must be --name value pairs");
    values[key.slice(2)] = argv[index + 1];
  }
  return values;
}

/**
 * Builds a release artifact manifest. A manifest without an embedded Ed25519 release signature is
 * rejected by every updater, so signing inputs are mandatory here — an unsigned manifest is never
 * produced, which keeps the update path fail-closed end to end.
 */
export function createManifest({ version, platform, artifact, signatureStatus, generatedAt, signingKey, publicKeyId }) {
  if (!["windows-x64", "macos-arm64", "macos-x64"].includes(platform)) throw new Error(`Unsupported platform: ${platform}`);
  const expectedSignature = platform === "windows-x64" ? "verified" : "notarized";
  if (signatureStatus !== expectedSignature) throw new Error(`${platform} requires signature status '${expectedSignature}'`);
  if (!signingKey || !publicKeyId) throw new Error("A release manifest must be signed; provide the release Ed25519 private key (--signing-key) and its public key id (--public-key-id).");
  const unsigned = {
    schemaVersion: 1,
    application: "RadPlan Studio",
    version,
    platform,
    generatedAt,
    artifact: {
      fileName: basename(artifact),
      bytes: statSync(artifact).size,
      // Streamed in bounded chunks: release installers can be hundreds of MB.
      sha256: sha256FileStreaming(artifact),
    },
    signature: { status: signatureStatus },
    prerequisites: {
      developerSdkRequired: false,
      localDatabaseRequired: false,
      webView2: platform === "windows-x64" ? "bundled-offline-installer" : "system-wkwebview",
    },
  };
  return signManifest(unsigned, signingKey, publicKeyId);
}

function main() {
  const args = argumentsOf(process.argv.slice(2));
  for (const required of ["version", "platform", "artifact", "signature-status", "signing-key", "public-key-id", "output"]) {
    if (!args[required]) throw new Error(`Missing --${required}`);
  }
  const manifest = createManifest({
    version: args.version,
    platform: args.platform,
    artifact: resolve(args.artifact),
    signatureStatus: args["signature-status"],
    generatedAt: new Date().toISOString(),
    signingKey: readFileSync(args["signing-key"], "utf8"),
    publicKeyId: args["public-key-id"],
  });
  writeFileSync(args.output, `${JSON.stringify(manifest, null, 2)}\n`, { flag: "wx" });
  console.log(`Signed ${manifest.platform} artifact manifest (key ${manifest.signature.publicKeyId}): ${args.output}`);
}

if (import.meta.url === `file://${process.argv[1]}`) main();
