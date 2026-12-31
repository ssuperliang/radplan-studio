import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";

const root = fileURLToPath(new URL("../../../", import.meta.url));
const read = (path) => readFileSync(join(root, path), "utf8");
const deployPath = join(root, "deployment/testenv/deploy.sh");
const composePath = join(root, "deployment/testenv/docker-compose.yml");

const workflow = read(".github/workflows/deploy-testenv.yml");
const compose = read("deployment/testenv/docker-compose.yml");
const deployScript = read("deployment/testenv/deploy.sh");
const envExample = read("deployment/testenv/.env.example");
const readme = read("deployment/testenv/README.md");

function composeServiceBlock(service) {
  const lines = compose.split("\n");
  const start = lines.findIndex((line) => line === `  ${service}:`);
  assert.ok(start >= 0, `service ${service} exists in docker-compose.yml`);
  let end = lines.length;
  for (let i = start + 1; i < lines.length; i += 1) {
    if (/^  \w+:/.test(lines[i])) {
      end = i;
      break;
    }
  }
  return lines.slice(start, end).join("\n");
}

function dockerComposeAvailable() {
  try {
    execFileSync("docker", ["compose", "version"], { stdio: "ignore" });
    return true;
  } catch {
    return false;
  }
}

function runBash(script) {
  return execFileSync("bash", ["-c", script], { encoding: "utf8" });
}

// Behavioural harness: source deploy.sh with stubbed compose/health functions against a
// temporary state directory. Returns { calls, rc, currentState, previousState }.
function runDeployScenario({ stubHealth, seed, invoke }) {
  const stateDir = mkdtempSync(join(tmpdir(), "radplan-testenv-state-"));
  try {
    const sourceLines = [
      `source ${JSON.stringify(deployPath)}`,
      // deploy.sh enables `set -euo pipefail`; disable errexit again so failure-path
      // scenarios can capture exit codes instead of aborting the harness shell.
      "set +e",
      `STATE_DIR=${JSON.stringify(stateDir)}`,
      "compose_up() { printf '%s\\n' \"$1\" >> \"" + stateDir + '/calls.log"; }',
      `wait_healthy() { ${stubHealth}; }`,
      ...(seed ?? []),
      invoke,
      'printf "rc=%s\\n" "$rc"',
      'printf "calls=%s\\n" "$(tr "\\n" "," < "' + stateDir + '/calls.log" 2>/dev/null || true)"',
      `printf "current=%s\\n" "$(state_read current-tag 2>/dev/null || echo none)"`,
      `printf "previous=%s\\n" "$(state_read previous-tag 2>/dev/null || echo none)"`,
    ].join("\n");
    const output = runBash(sourceLines);
    const parsed = Object.fromEntries(
      output
        .trim()
        .split("\n")
        .map((line) => {
          const index = line.indexOf("=");
          return [line.slice(0, index), line.slice(index + 1)];
        }),
    );
    return parsed;
  } finally {
    rmSync(stateDir, { recursive: true, force: true });
  }
}

test("deploy workflow is internal-test-environment-only and never a clinical channel", () => {
  assert.match(workflow, /^name: Deploy test environment$/m);
  assert.match(workflow, /INTERNAL TEST ENVIRONMENT ONLY — NOT A CLINICAL RELEASE CHANNEL/);
  assert.match(workflow, /docs\/security\/threat-model\.md \(T-20\)/);
  // Never invokes the controlled promotion state machine or a registry push; references
  // to promotion tooling are allowed only inside the boundary comment.
  const promoteLines = workflow.split("\n").filter((line) => line.includes("promote.mjs"));
  assert.ok(promoteLines.length > 0, "workflow records the promotion boundary in its header");
  assert.ok(promoteLines.every((line) => line.trimStart().startsWith("#")), "promote.mjs may only appear in comments");
  assert.doesNotMatch(workflow, /docker push/);
  assert.match(workflow, /permissions:\n  contents: read/);
});

test("deploy workflow triggers after CI success on main or manual dispatch, never on push", () => {
  assert.match(workflow, /workflow_run:\n    workflows: \[CI\]\n    branches: \[main\]\n    types: \[completed\]/);
  assert.match(workflow, /workflow_dispatch:/);
  assert.doesNotMatch(workflow, /^  push:/m);
  // Deploys only when the triggering CI run succeeded.
  assert.match(workflow, /deployable == 'true'/);
  assert.match(workflow, /github\.event\.workflow_run\.head_sha/);
  assert.match(workflow, /group: deploy-testenv\n  cancel-in-progress: false/);
});

test("deploy workflow skips green when the test host secrets are not configured", () => {
  assert.match(workflow, /^  guard:$/m);
  assert.match(workflow, /deployable=false/);
  assert.match(workflow, /Missing secrets: \$\{missing\[\*\]\}/);
  assert.match(workflow, /Required repository secrets are not configured yet/);
  // The secrets context is evaluated in a step (not a job-level if), then gated via needs.
  assert.match(workflow, /TESTENV_HOST: \$\{\{ secrets\.TESTENV_HOST \}\}/);
  assert.match(workflow, /TESTENV_USER: \$\{\{ secrets\.TESTENV_USER \}\}/);
  assert.match(workflow, /TESTENV_SSH_KEY: \$\{\{ secrets\.TESTENV_SSH_KEY \}\}/);
  assert.match(workflow, /if: needs\.guard\.outputs\.deployable == 'true'/);
});

test("deploy workflow hardens SSH and bounds every remote operation", () => {
  assert.match(workflow, /-o StrictHostKeyChecking=yes/);
  assert.match(workflow, /-o BatchMode=yes/);
  assert.match(workflow, /-o ConnectTimeout=15/);
  assert.match(workflow, /umask 077/);
  assert.match(workflow, /timeout 30 ssh-keyscan/);
  assert.match(workflow, /timeout 900 scp -P "\$TESTENV_PORT"/);
  assert.match(workflow, /timeout 900 ssh -p "\$TESTENV_PORT"/);
  assert.match(workflow, /timeout 120 ssh -p "\$TESTENV_PORT"/);
  // Trust-on-first-use fallback is explicit and logged.
  assert.match(workflow, /WARNING: TESTENV_KNOWN_HOSTS is not set/);
});

test("deploy workflow builds the CI-gated image, transfers it and runs the deploy script", () => {
  assert.match(workflow, /docker build \\\n\s+--file deployment\/containers\/server\/Dockerfile/);
  assert.match(workflow, /radplan-server:latest-testenv/);
  assert.match(workflow, /docker save "\$IMAGE_TAGGED" \| gzip/);
  assert.match(workflow, /deployment\/testenv\/docker-compose\.yml/);
  assert.match(workflow, /deployment\/testenv\/deploy\.sh/);
  assert.match(workflow, /\.\/deploy\.sh --tar \.\/radplan-server\.tar\.gz/);
  assert.match(workflow, /Write deployment summary/);
  assert.match(workflow, /## Internal test environment deployment failed/);
  assert.match(workflow, /deploy\.sh --rollback/);
});

test("testenv compose stack fails closed on missing configuration and isolates PostgreSQL", () => {
  assert.match(compose, /name: radplan-testenv/);
  assert.match(compose, /\$\{RADPLAN_SERVER_IMAGE:\?RADPLAN_SERVER_IMAGE is set by deploy\.sh or in \.env\}/);
  assert.match(compose, /\$\{RADPLAN_DB_PASSWORD:\?/);
  assert.match(compose, /\$\{RADPLAN_AUTH_SIGNING_KEY:\?/);
  assert.match(compose, /\$\{RADPLAN_ARTIFACT_ACCESS_KEY:\?/);

  const postgres = composeServiceBlock("postgres");
  assert.match(postgres, /image: postgres:16-alpine/);
  assert.match(postgres, /healthcheck:/);
  assert.doesNotMatch(postgres, /^ {4}ports:/m);

  const server = composeServiceBlock("server");
  assert.match(server, /ASPNETCORE_ENVIRONMENT: Development/);
  assert.match(server, /Authentication__Mode: Development/);
  assert.match(server, /Persistence__ApplyMigrationsOnStartup: "true"/);
  assert.match(server, /Pooling=false/);
  assert.match(server, /127\.0\.0\.1/);
});

test("testenv compose stack parses with the documented variables", { skip: dockerComposeAvailable() ? false : "docker compose plugin is not available" }, () => {
  const env = {
    ...process.env,
    RADPLAN_SERVER_IMAGE: "radplan-server:test",
    RADPLAN_DB_PASSWORD: "synthetic-password",
    RADPLAN_AUTH_SIGNING_KEY: "0123456789abcdef0123456789abcdef",
    RADPLAN_ARTIFACT_ACCESS_KEY: "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY",
  };
  const output = execFileSync(
    "docker",
    ["compose", "-f", composePath, "--project-directory", join(root, "deployment/testenv"), "config"],
    { env, encoding: "utf8", cwd: root },
  );
  assert.match(output, /image: radplan-server:test/);
  assert.match(output, /image: postgres:16-alpine/);
  assert.match(output, /PublishMode|published/);
});

test("testenv compose stack refuses to start without required variables", { skip: dockerComposeAvailable() ? false : "docker compose plugin is not available" }, () => {
  const env = { ...process.env };
  for (const name of ["RADPLAN_SERVER_IMAGE", "RADPLAN_DB_PASSWORD", "RADPLAN_AUTH_SIGNING_KEY", "RADPLAN_ARTIFACT_ACCESS_KEY"]) {
    delete env[name];
  }
  let stderr = "";
  try {
    execFileSync(
      "docker",
      ["compose", "-f", composePath, "--project-directory", join(root, "deployment/testenv"), "config"],
      { env, encoding: "utf8", cwd: root, stdio: ["ignore", "pipe", "pipe"] },
    );
    assert.fail("docker compose config must fail without required variables");
  } catch (error) {
    stderr = String(error.stderr || "");
    assert.notEqual(error.status, 0);
  }
  // Compose reports whichever required variable it interpolates first, so accept
  // any of the deleted variables in the failure message.
  assert.match(
    stderr,
    /required variable RADPLAN_(?:SERVER_IMAGE|DB_PASSWORD|AUTH_SIGNING_KEY|ARTIFACT_ACCESS_KEY) is missing/,
  );
});

test("deploy script gates deployments on the readiness endpoint and records tags atomically", () => {
  assert.match(deployScript, /^set -euo pipefail$/m);
  assert.match(deployScript, /health\/ready/);
  assert.match(deployScript, /"status":"Healthy"/);
  assert.match(deployScript, /state_write\(\) \{[\s\S]*?tmp="\$target\.tmp\.\$\$"[\s\S]*?mv -f "\$tmp" "\$target"/);
  // The script only runs its main flow when executed, so tests can source it.
  assert.match(deployScript, /if \[\[ "\$\{BASH_SOURCE\[0\]\}" == "\$0" \]\]; then/);
  assert.match(deployScript, /rollback_to_previous\(\)/);
  assert.match(deployScript, /run_deploy\(\)/);
  assert.match(deployScript, /INTERNAL TEST ENVIRONMENT ONLY/);
  assert.match(deployScript, /Exit codes: 0 success; 1 deployment or health-check failure/);
});

test("deploy script refuses to run without the on-host .env", () => {
  assert.ok(!existsSync(join(root, "deployment/testenv/.env")), "a populated .env must not be committed");
  let code = 0;
  let stderr = "";
  try {
    execFileSync("bash", [deployPath, "--tag", "radplan-server:x"], { encoding: "utf8", cwd: root, stdio: ["ignore", "pipe", "pipe"] });
  } catch (error) {
    code = error.status;
    stderr = error.stderr;
  }
  assert.equal(code, 3);
  assert.match(stderr, /\.env not found/);
});

test("failed health check rolls back to the previous recorded tag", () => {
  const result = runDeployScenario({
    stubHealth: "return 1",
    seed: [
      `state_write current-tag "radplan-server:previous-good"`,
      `state_write previous-tag "radplan-server:older-good"`,
    ],
    invoke: `run_deploy "radplan-server:new-bad"; rc=$?`,
  });
  assert.equal(result.rc, "2", "rollback itself failed the stubbed health check");
  assert.equal(result.calls, "radplan-server:new-bad,radplan-server:older-good,");
  assert.equal(result.current, "radplan-server:previous-good", "current tag must stay untouched when health fails");
  assert.equal(result.previous, "radplan-server:older-good");
});

test("failed health check with no previous tag reports manual recovery", () => {
  const result = runDeployScenario({
    stubHealth: "return 1",
    invoke: `run_deploy "radplan-server:new-bad"; rc=$?`,
  });
  assert.equal(result.rc, "2");
  assert.equal(result.calls, "radplan-server:new-bad,");
  assert.equal(result.current, "none");
});

test("successful deployment records current and previous tags", () => {
  const result = runDeployScenario({
    stubHealth: "return 0",
    seed: [`state_write current-tag "radplan-server:previous-good"`],
    invoke: `run_deploy "radplan-server:new-good"; rc=$?`,
  });
  assert.equal(result.rc, "0");
  assert.equal(result.calls, "radplan-server:new-good,");
  assert.equal(result.current, "radplan-server:new-good");
  assert.equal(result.previous, "radplan-server:previous-good");
});

test("manual rollback restores and re-records the previous tag", () => {
  const result = runDeployScenario({
    stubHealth: "return 0",
    seed: [
      `state_write current-tag "radplan-server:bad-new"`,
      `state_write previous-tag "radplan-server:good-old"`,
    ],
    invoke: `rollback_to_previous; rc=$?`,
  });
  assert.equal(result.rc, "0");
  assert.equal(result.calls, "radplan-server:good-old,");
  assert.equal(result.current, "radplan-server:good-old");
  assert.equal(result.previous, "radplan-server:bad-new");
});

test("state writes are atomic and leave no staging residue", () => {
  const stateDir = mkdtempSync(join(tmpdir(), "radplan-testenv-state-"));
  try {
    const output = runBash(
      [
        "set +e",
        `source ${JSON.stringify(deployPath)}`,
        `STATE_DIR=${JSON.stringify(stateDir)}`,
        `state_write current-tag "radplan-server:tag-1"`,
        `state_write previous-tag "radplan-server:tag-0"`,
        `state_write current-tag "radplan-server:tag-2"`,
        `printf "current=%s\\n" "$(state_read current-tag)"`,
        `printf "previous=%s\\n" "$(state_read previous-tag)"`,
        `printf "residue=%s\\n" "$(find ${JSON.stringify(stateDir)} -name '*.tmp.*' | wc -l)"`,
        // A partially written record (extra trailing junk) must not be mistaken for a tag.
        `printf 'radplan-server:corrupted\\nextra-line\\n' > ${JSON.stringify(stateDir)}/current-tag`,
        `printf "safe-read=%s\\n" "$(state_read current-tag)"`,
      ].join("\n"),
    );
    const parsed = Object.fromEntries(
      output
        .trim()
        .split("\n")
        .map((line) => {
          const index = line.indexOf("=");
          return [line.slice(0, index), line.slice(index + 1)];
        }),
    );
    assert.equal(parsed.current, "radplan-server:tag-2");
    assert.equal(parsed.previous, "radplan-server:tag-0");
    assert.equal(parsed.residue, "0", "state writes must clean up staging files via atomic rename");
    assert.equal(parsed["safe-read"], "radplan-server:corrupted", "state_read must return the first line only");
  } finally {
    rmSync(stateDir, { recursive: true, force: true });
  }
});

test("testenv README documents initialization, secrets and the synthetic-data boundary", () => {
  for (const secret of ["TESTENV_HOST", "TESTENV_PORT", "TESTENV_USER", "TESTENV_SSH_KEY", "TESTENV_KNOWN_HOSTS", "TESTENV_COMPOSE_DIR"]) {
    assert.match(readme, new RegExp(secret), `README documents ${secret}`);
  }
  assert.match(readme, /INTERNAL TEST ENVIRONMENT ONLY/);
  assert.match(readme, /must never contain PHI/);
  assert.match(readme, /exemption from the\ncontrolled clinical release pipeline/);
  assert.match(readme, /synthetic or de-identified data/);
  assert.match(readme, /generate-clinical-fixtures\.mjs/);
  assert.match(readme, /datasets\.mjs/);
  assert.match(readme, /One-time target host initialization/);
  assert.match(readme, /GitHub Secrets and variables/);
  assert.match(readme, /deploy\.sh --rollback/);
  assert.match(readme, /Known limitations/);
});

test(".env.example covers every compose-required variable without real secrets", () => {
  assert.match(envExample, /RADPLAN_SERVER_IMAGE=/);
  assert.match(envExample, /RADPLAN_DB_PASSWORD=/);
  assert.match(envExample, /RADPLAN_AUTH_SIGNING_KEY=/);
  assert.match(envExample, /RADPLAN_ARTIFACT_ACCESS_KEY=/);
  assert.match(envExample, /RADPLAN_SERVER_PORT=/);
  assert.match(envExample, /RADPLAN_SERVER_BIND=/);
  assert.doesNotMatch(envExample, /MDEy|sk-[A-Za-z0-9]{20}/);
});
