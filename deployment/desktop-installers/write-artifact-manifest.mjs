import { createHash } from "node:crypto";
import { readFileSync, statSync, writeFileSync } from "node:fs";
import { basename, resolve } from "node:path";

function argumentsOf(argv) {
  const values = {};
  for (let index = 0; index < argv.length; index += 2) {
    const key = argv[index];
    if (!key?.startsWith("--") || !argv[index + 1]) throw new Error("Arguments must be --name value pairs");
    values[key.slice(2)] = argv[index + 1];
  }
  return values;
}

export function createManifest({ version, platform, artifact, signatureStatus, generatedAt }) {
  if (!["windows-x64", "macos-arm64", "macos-x64"].includes(platform)) throw new Error(`Unsupported platform: ${platform}`);
  const expectedSignature = platform === "windows-x64" ? "verified" : "notarized";
  if (signatureStatus !== expectedSignature) throw new Error(`${platform} requires signature status '${expectedSignature}'`);
  const bytes = readFileSync(artifact);
  return {
    schemaVersion: 1,
    application: "RadPlan Studio",
    version,
    platform,
    generatedAt,
    artifact: {
      fileName: basename(artifact),
      bytes: statSync(artifact).size,
      sha256: createHash("sha256").update(bytes).digest("hex"),
    },
    signature: { status: signatureStatus },
    prerequisites: {
      developerSdkRequired: false,
      localDatabaseRequired: false,
      webView2: platform === "windows-x64" ? "bundled-offline-installer" : "system-wkwebview",
    },
  };
}

function main() {
  const args = argumentsOf(process.argv.slice(2));
  for (const required of ["version", "platform", "artifact", "signature-status", "output"]) {
    if (!args[required]) throw new Error(`Missing --${required}`);
  }
  const manifest = createManifest({
    version: args.version,
    platform: args.platform,
    artifact: resolve(args.artifact),
    signatureStatus: args["signature-status"],
    generatedAt: new Date().toISOString(),
  });
  writeFileSync(args.output, `${JSON.stringify(manifest, null, 2)}\n`, { flag: "wx" });
  console.log(`Verified ${manifest.platform} artifact manifest: ${args.output}`);
}

if (import.meta.url === `file://${process.argv[1]}`) main();
