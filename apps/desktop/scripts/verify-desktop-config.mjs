import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

const root = new URL("../", import.meta.url);
const readJson = (path) => JSON.parse(readFileSync(fileURLToPath(new URL(path, root)), "utf8"));
const config = readJson("src-tauri/tauri.conf.json");
const web = readJson("../web/package.json");
const desktop = readJson("package.json");

const failures = [];
if (config.build.frontendDist !== "../../web/dist") failures.push("frontendDist must point to the shared web dist");
if (config.version !== web.version || config.version !== desktop.version) failures.push("desktop, host and web versions must match");
if (config.identifier !== "com.radplan.studio") failures.push("stable application identifier is required");
if (!config.app?.security?.csp?.includes("object-src 'none'")) failures.push("CSP must disable object content");
if (config.app?.security?.csp?.includes("default-src *")) failures.push("CSP must not allow arbitrary content");
const capabilities = readJson("src-tauri/capabilities/default.json");
if (JSON.stringify(capabilities.permissions) !== JSON.stringify(["core:default"])) failures.push("desktop permissions must remain least-privilege");

if (failures.length > 0) {
  console.error(failures.map((failure) => `- ${failure}`).join("\n"));
  process.exit(1);
}
console.log(`Desktop host ${config.version}: shared bundle, identity, CSP and least-privilege permissions verified.`);
