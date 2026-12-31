import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";

const root = new URL("../", import.meta.url);
const read = (path) => readFileSync(new URL(path, root), "utf8");
const config = JSON.parse(read("src-tauri/tauri.conf.json"));
const capabilities = JSON.parse(read("src-tauri/capabilities/default.json"));

test("desktop loads exactly the shared web production bundle", () => {
  assert.equal(config.build.frontendDist, "../../web/dist");
  assert.equal(config.build.beforeBuildCommand, "pnpm --dir ../web build");
  assert.equal(config.build.devUrl, "http://localhost:5173");
});

test("release host does not load a remote application origin", () => {
  assert.ok(config.build.frontendDist.startsWith("../../"));
  assert.ok(config.app.security.csp.includes("default-src 'self'"));
  assert.ok(config.app.security.csp.includes("object-src 'none'"));
  assert.ok(config.app.security.csp.includes("frame-ancestors 'none'"));
});

test("host identity and version are stable across package boundaries", () => {
  const web = JSON.parse(read("../web/package.json"));
  const desktop = JSON.parse(read("package.json"));
  assert.equal(config.identifier, "com.radplan.studio");
  assert.equal(config.version, web.version);
  assert.equal(config.version, desktop.version);
});

test("webview permissions exclude filesystem, shell and plugins", () => {
  assert.deepEqual(capabilities.permissions, ["core:default"]);
  assert.deepEqual(capabilities.windows, ["main"]);
});

test("IPC exposes only versioned non-clinical host information", () => {
  const rust = read("src-tauri/src/main.rs");
  assert.match(rust, /contract_version:\s*1/);
  assert.match(rust, /local_backend:\s*"not-installed"/);
  assert.doesNotMatch(rust, /patient_name|patient_id|access_token|password/i);
  assert.match(rust, /generate_handler!\[get_host_info\]/);
});
