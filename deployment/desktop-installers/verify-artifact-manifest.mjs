import { createHash } from "node:crypto";
import { readFileSync, statSync } from "node:fs";
import { dirname, join } from "node:path";

const [manifestPath] = process.argv.slice(2);
if (!manifestPath) throw new Error("Usage: node verify-artifact-manifest.mjs <manifest.json>");
const manifest = JSON.parse(readFileSync(manifestPath, "utf8"));
if (manifest.schemaVersion !== 1 || manifest.application !== "RadPlan Studio") throw new Error("Unsupported artifact manifest");
const expectedSignature = manifest.platform === "windows-x64" ? "verified" : "notarized";
if (manifest.signature?.status !== expectedSignature) throw new Error("Artifact signature evidence is not release-qualified");
const artifactPath = join(dirname(manifestPath), manifest.artifact.fileName);
const bytes = readFileSync(artifactPath);
const actualHash = createHash("sha256").update(bytes).digest("hex");
if (actualHash !== manifest.artifact.sha256) throw new Error(`SHA-256 mismatch for ${artifactPath}`);
if (statSync(artifactPath).size !== manifest.artifact.bytes) throw new Error(`Size mismatch for ${artifactPath}`);
if (manifest.prerequisites.developerSdkRequired || manifest.prerequisites.localDatabaseRequired) throw new Error("Connected client must not require SDKs or a local database");
console.log(`${manifest.application} ${manifest.version} ${manifest.platform}: hash, size, signature evidence and prerequisites verified.`);
