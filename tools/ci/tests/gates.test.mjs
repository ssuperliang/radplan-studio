import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { cpSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";
import {
  blockingDotnetVulnerabilities,
  GATE_CATALOG,
  loadImpactMap,
  parseDotnetTestOutput,
  parseDotnetVulnerabilityOutput,
  parsePnpmAuditOutput,
  parseWorkspaceTestOutput,
  runGates,
  selectGates,
  validateGateSummary,
} from "../gates.mjs";

const toolDirectory = fileURLToPath(new URL("../", import.meta.url));
const repositoryRoot = join(toolDirectory, "../..");
const schemaRelativePath = "src/Contracts/RadPlan.Contracts.Client/src/schema.d.ts";

function makeTempRoot(schemaContent = "// schema\n") {
  const root = mkdtempSync(join(tmpdir(), "radplan-gates-"));
  const schemaPath = join(root, schemaRelativePath);
  mkdirSync(join(schemaPath, ".."), { recursive: true });
  writeFileSync(schemaPath, schemaContent);
  mkdirSync(join(root, "tests"), { recursive: true });
  writeFileSync(join(root, "tests/test-impact-map.json"), '{"fixture":true}\n');
  writeFileSync(join(root, "global.json"), '{"sdk":{"version":"10.0.100"}}\n');
  writeFileSync(join(root, "pnpm-lock.yaml"), "lockfileVersion: '9.0'\n");
  cpSync(join(repositoryRoot, "tests/clinical-regression"), join(root, "tests/clinical-regression"), { recursive: true });
  return root;
}

function ok(stdout = "", stderr = "") {
  return { status: 0, signal: null, stdout, stderr, error: null, timedOut: false };
}

function failed(status, stdout = "", stderr = "") {
  return { status, signal: null, stdout, stderr, error: null, timedOut: false };
}

function makeExecutor(overrides = []) {
  const calls = [];
  const execute = async (command, args) => {
    const key = [command, ...args].join(" ");
    calls.push(key);
    for (const override of overrides) {
      if (key.includes(override.includes)) {
        return typeof override.response === "function" ? override.response(key) : override.response;
      }
    }

    if (key.startsWith("pnpm install --frozen-lockfile")) return ok();
    if (key.startsWith("dotnet build RadPlanStudio.slnx")) return ok();
    if (key.includes("FullyQualifiedName~OpenApi_document_matches_committed_v1_snapshot")) {
      return ok("Passed!  - Failed:     0, Passed:     1, Skipped:     0, Total:     1, Duration: 10 ms - A.dll\n");
    }
    if (key.startsWith("dotnet test RadPlanStudio.slnx")) {
      return ok(
        "Passed!  - Failed:     0, Passed:    10, Skipped:     0, Total:    10, Duration: 100 ms - A.dll\n" +
          "Passed!  - Failed:     0, Passed:    12, Skipped:     0, Total:    12, Duration: 100 ms - B.dll\n",
      );
    }
    if (key.startsWith("pnpm --filter @radplan/contracts-client generate")) return ok();
    if (key === "pnpm build") return ok("built");
    if (key === "pnpm typecheck") return ok("checked");
    if (key === "pnpm test") {
      return ok(
        "tools/ci test: # tests 12\n" +
          "tools/ci test: # pass 12\n" +
          "tools/ci test: # fail 0\n" +
          "tools/ci test: # skipped 0\n" +
          "apps/web test:       Tests  38 passed (38)\n",
      );
    }
    if (key.startsWith("dotnet list RadPlanStudio.slnx package --vulnerable")) {
      return ok("The given project `A` has no vulnerable packages given the current sources.\n");
    }
    if (key === "pnpm audit --json") {
      return ok(JSON.stringify({ metadata: { vulnerabilities: { info: 0, low: 0, moderate: 0, high: 0, critical: 0 } } }));
    }

    return failed(127, "", `unexpected command: ${key}`);
  };

  return { execute, calls };
}

async function runWithTestRoot({ root, changedFiles = [], all = false, overrides = [], requireNoSkips = true, output = true }) {
  const temp = root ?? makeTempRoot();
  const executor = makeExecutor(overrides);
  const outputPath = join(temp, "out", "gate-summary.json");
  const result = await runGates({
    root: temp,
    impactMap: loadImpactMap(repositoryRoot),
    changedFiles,
    all,
    ...(output ? { output: outputPath } : {}),
    generatedAt: "2026-12-31T00:00:00.000Z",
    requireNoSkips,
    executeCommand: executor.execute,
    log: () => {},
  });
  return { temp, result, executor, outputPath };
}

test("impact map is valid and change-impact selection follows TPS-FR-186", () => {
  const impactMap = loadImpactMap(repositoryRoot);

  const docs = selectGates({ impactMap, changedFiles: ["docs/architecture/release-pipeline.md", "README.md"] });
  assert.equal(docs.mode, "changed-files");
  assert.deepEqual(docs.selectedSuites, ["security", "datasets"]);
  assert.deepEqual(docs.selectedGates, ["vulnerability-scan", "dataset-governance", "skip-guard"]);

  const dotnet = selectGates({ impactMap, changedFiles: ["src/BuildingBlocks/RadPlan.Security/Foo.cs"] });
  assert.deepEqual(dotnet.selectedSuites, ["dotnet", "contracts", "security", "datasets"]);
  assert.ok(dotnet.selectedGates.includes("dotnet-build"));
  assert.ok(dotnet.selectedGates.includes("dotnet-tests"));
  assert.ok(dotnet.selectedGates.includes("openapi-drift"));
  assert.ok(!dotnet.selectedGates.includes("workspace-tests"));

  const contracts = selectGates({ impactMap, changedFiles: ["src/Contracts/openapi/radplan-api-v1.json"] });
  assert.deepEqual(contracts.selectedSuites, ["dotnet", "contracts", "workspace", "security", "datasets"]);
  assert.ok(contracts.selectedGates.includes("workspace-tests"));
  assert.ok(contracts.selectedGates.includes("openapi-drift"));

  const workspace = selectGates({ impactMap, changedFiles: ["apps\\web\\src\\App.tsx"] });
  assert.deepEqual(workspace.changedFiles, ["apps/web/src/App.tsx"]);
  assert.deepEqual(workspace.selectedSuites, ["workspace", "security", "datasets"]);
  assert.ok(workspace.selectedGates.includes("workspace-install"));
  assert.ok(workspace.selectedGates.includes("workspace-build"));
  assert.ok(!workspace.selectedGates.includes("dotnet-build"));

  const unknown = selectGates({ impactMap, changedFiles: ["mystery/unknown.xyz"] });
  assert.equal(unknown.mode, "unknown-path-fallback");
  assert.deepEqual(unknown.unmatchedFiles, ["mystery/unknown.xyz"]);
  assert.deepEqual(unknown.selectedSuites, ["dotnet", "contracts", "workspace", "security", "datasets"]);
  assert.deepEqual(unknown.selectedUnavailableGates, []);

  const full = selectGates({ impactMap, changedFiles: [] });
  assert.equal(full.mode, "all");
  assert.deepEqual(full.selectedSuites, ["dotnet", "contracts", "workspace", "security", "datasets"]);

  const clinical = selectGates({ impactMap, changedFiles: ["native/dose/kernel.cpp"] });
  assert.deepEqual(clinical.selectedSuites, ["dotnet", "security", "datasets", "clinical-regression"]);
  assert.deepEqual(clinical.selectedUnavailableGates, ["clinical-regression"]);

  const union = selectGates({
    impactMap,
    changedFiles: ["apps/web/src/App.tsx", "mystery/unknown.xyz"],
  });
  assert.equal(union.mode, "unknown-path-fallback");
  assert.deepEqual(union.unmatchedFiles, ["mystery/unknown.xyz"]);
  assert.deepEqual(union.selectedSuites, ["dotnet", "contracts", "workspace", "security", "datasets"]);

  const fixtures = selectGates({
    impactMap,
    changedFiles: ["tests/clinical-regression/datasets/synthetic-phantom-grid/1.0.0/manifest.json"],
  });
  assert.deepEqual(fixtures.selectedSuites, ["security", "datasets"]);
  assert.ok(fixtures.selectedGates.includes("dataset-governance"));
  assert.deepEqual(fixtures.selectedUnavailableGates, []);
});

test("invalid impact maps fail closed", () => {
  const root = mkdtempSync(join(tmpdir(), "radplan-map-"));
  try {
    const mapPath = "map.json";
    writeFileSync(
      join(root, mapPath),
      JSON.stringify({
        schemaVersion: 1,
        alwaysSuites: [],
        fullSuites: ["security"],
        suites: { security: ["vulnerability-scan"] },
        rules: [{ id: "bad", patterns: ["**"], suites: ["missing-suite"] }],
      }),
    );
    assert.throws(() => loadImpactMap(root, mapPath), /unknown suite 'missing-suite'/);

    writeFileSync(
      join(root, mapPath),
      JSON.stringify({ schemaVersion: 1, alwaysSuites: [], fullSuites: [], suites: {}, rules: [] }),
    );
    assert.throws(() => loadImpactMap(root, mapPath), /suites must be a non-empty object/);

    writeFileSync(join(root, mapPath), "not json");
    assert.throws(() => loadImpactMap(root, mapPath), /Unable to load impact map/);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test("test output parsers aggregate pass, fail and skip counts across frameworks", () => {
  const dotnet = parseDotnetTestOutput(
    "Passed!  - Failed:     0, Passed:     8, Skipped:     0, Total:     8, Duration: 113 ms - A.dll\n" +
      "Failed!  - Failed:     2, Passed:    10, Skipped:     1, Total:    13, Duration: 200 ms - B.dll\n",
  );
  assert.deepEqual(dotnet, { total: 21, passed: 18, failed: 2, skipped: 1 });
  assert.equal(parseDotnetTestOutput("No test summary here"), null);

  const workspace = parseWorkspaceTestOutput(
    "tools/ci test: # tests 12\n" +
      "tools/ci test: # pass 11\n" +
      "tools/ci test: # fail 1\n" +
      "tools/ci test: # skipped 0\n" +
      "apps/web test:       Tests  1 failed | 37 passed | 2 skipped (40)\n" +
      "src/contracts test:  Tests  19 passed (19)\n",
  );
  assert.deepEqual(workspace, { total: 71, passed: 67, failed: 2, skipped: 2 });
  assert.equal(parseWorkspaceTestOutput("no summaries"), null);
});

test("vulnerability parsers detect findings and reject malformed scanner output", () => {
  const findings = parseDotnetVulnerabilityOutput(
    "The given project `Safe.Project` has no vulnerable packages given the current sources.\n" +
      "The given project `Risk.Project` has the following vulnerable packages\n" +
      "   [net10.0]:\n" +
      "   > Newtonsoft.Json (v12.0.1)\n" +
      "      https://github.com/advisories/GHSA-xxxx\n" +
      "      Severity: High\n" +
      "   > Example.Package (v1.2.3)\n" +
      "      Severity: Moderate\n" +
      "The given project `Unknown.Project` has the following vulnerable packages\n" +
      "   > Mystery.Package (v0.1.0)\n",
  );
  assert.equal(findings.length, 3);
  assert.deepEqual(findings[0], {
    project: "Risk.Project",
    package: "Newtonsoft.Json",
    version: "12.0.1",
    severity: "High",
  });
  assert.equal(findings[1].severity, "Moderate");
  assert.equal(findings[2].severity, "Unknown");
  assert.equal(blockingDotnetVulnerabilities(findings).length, 2);
  assert.deepEqual(parseDotnetVulnerabilityOutput("The given project `Clean` has no vulnerable packages given the current sources.\n"), []);
  assert.throws(() => parseDotnetVulnerabilityOutput("garbage output"), /no project sections/);
  assert.throws(
    () => parseDotnetVulnerabilityOutput("The given project `Broken` has the following vulnerable packages\n   [net10.0]:\n"),
    /without parseable package rows/,
  );

  assert.deepEqual(
    parsePnpmAuditOutput(JSON.stringify({ metadata: { vulnerabilities: { info: 0, low: 1, moderate: 2, high: 3, critical: 4 } } })),
    { info: 0, low: 1, moderate: 2, high: 3, critical: 4 },
  );
  assert.throws(() => parsePnpmAuditOutput("not json"), /Invalid pnpm audit JSON/);
  assert.throws(() => parsePnpmAuditOutput(JSON.stringify({ metadata: {} })), /missing metadata\.vulnerabilities/);
});

test("runGates executes selected gates, writes a validated summary and passes when clean", async () => {
  const { temp, result, executor, outputPath } = await runWithTestRoot({ all: true });
  try {
    assert.equal(result.exitCode, 0, result.summary.failureReasons.join("; "));
    assert.equal(result.summary.overall, "passed");
    const summary = JSON.parse(readFileSync(outputPath, "utf8"));
    assert.equal(validateGateSummary(summary), true);
    assert.equal(summary.generatedAt, "2026-12-31T00:00:00.000Z");
    assert.equal(summary.selection.mode, "all");

    const inputs = Object.fromEntries(summary.inputs.map((input) => [input.path, input]));
    assert.deepEqual(Object.keys(inputs).sort(), ["global.json", "pnpm-lock.yaml", "tests/test-impact-map.json"]);
    assert.equal(inputs["tests/test-impact-map.json"].present, true);
    assert.match(inputs["tests/test-impact-map.json"].sha256, /^[0-9a-f]{64}$/);
    assert.equal(inputs["pnpm-lock.yaml"].size, "lockfileVersion: '9.0'\n".length);
    assert.equal(inputs["global.json"].present, true);

    const gates = Object.fromEntries(summary.gates.map((gate) => [gate.id, gate]));
    for (const id of [
      "workspace-install",
      "dotnet-build",
      "dotnet-tests",
      "openapi-drift",
      "workspace-build",
      "workspace-typecheck",
      "workspace-tests",
      "vulnerability-scan",
      "dataset-governance",
      "skip-guard",
    ]) {
      assert.equal(gates[id].status, "passed", `${id} should pass`);
      assert.equal(gates[id].selected, true);
    }

    assert.deepEqual(gates["dotnet-tests"].tests, { total: 22, passed: 22, failed: 0, skipped: 0 });
    assert.deepEqual(gates["workspace-tests"].tests, { total: 50, passed: 50, failed: 0, skipped: 0 });
    assert.equal(gates["skip-guard"].details.enforced, true);
    assert.equal(gates["skip-guard"].details.skippedTests, 0);
    assert.equal(gates["dataset-governance"].details.datasetCount, 2);
    assert.deepEqual(
      gates["dataset-governance"].details.datasets.map((dataset) => [dataset.datasetId, dataset.releaseEligible]),
      [
        ["synthetic-phantom-grid", false],
        ["synthetic-qa-array", false],
      ],
    );

    for (const id of ["clinical-regression", "performance-tests", "ui-e2e"]) {
      assert.equal(gates[id].status, "not_available");
      assert.equal(gates[id].selected, false);
      assert.match(gates[id].reason, /arrive|exists yet/);
    }

    assert.equal(readFileSync(join(temp, schemaRelativePath), "utf8"), "// schema\n");
    assert.ok(executor.calls.some((call) => call.startsWith("dotnet build RadPlanStudio.slnx -c Release -warnaserror")));
    assert.ok(executor.calls.some((call) => call === "pnpm audit --json"));
  } finally {
    rmSync(temp, { recursive: true, force: true });
  }
});

test("gate summary validation rejects malformed evidence", async () => {
  const { temp, result } = await runWithTestRoot({ all: true });
  try {
    const valid = result.summary;

    const missingInputs = structuredClone(valid);
    delete missingInputs.inputs;
    assert.throws(() => validateGateSummary(missingInputs), /inputs must be a non-empty array/);

    const badInput = structuredClone(valid);
    badInput.inputs = [{ path: "pnpm-lock.yaml", present: true, size: 1, sha256: "not-a-digest" }];
    assert.throws(() => validateGateSummary(badInput), /sha256 must be a lowercase SHA-256/);

    const missingSize = structuredClone(valid);
    missingSize.inputs = [{ path: "pnpm-lock.yaml", present: true, sha256: "a".repeat(64) }];
    assert.throws(() => validateGateSummary(missingSize), /size must be a non-negative integer/);

    const duplicateGate = structuredClone(valid);
    duplicateGate.gates = [...duplicateGate.gates, duplicateGate.gates[0]];
    assert.throws(() => validateGateSummary(duplicateGate), /duplicated/);

    const inconsistent = structuredClone(valid);
    inconsistent.gates = inconsistent.gates.map((gate) =>
      gate.id === "dotnet-build" ? { ...gate, selected: true, status: "failed" } : gate,
    );
    assert.throws(() => validateGateSummary(inconsistent), /overall is passed/);
  } finally {
    rmSync(temp, { recursive: true, force: true });
  }
});

test("dataset-governance gate fails closed when a fixture does not match its manifest", async () => {
  const temp = makeTempRoot();
  try {
    const fixturePath = join(
      temp,
      "tests/clinical-regression/datasets/synthetic-phantom-grid/1.0.0/data/phantom-grid.json",
    );
    writeFileSync(fixturePath, readFileSync(fixturePath, "utf8").replace("SYNTHETIC-NON-CLINICAL-GRID", "TAMPERED"));
    const { result } = await runWithTestRoot({ root: temp, changedFiles: ["docs/architecture/release-pipeline.md"] });
    assert.equal(result.exitCode, 1);
    const gate = result.summary.gates.find((entry) => entry.id === "dataset-governance");
    assert.equal(gate.status, "failed");
    assert.equal(gate.selected, true);
    assert.match(gate.reason, /checksum mismatch/);
    assert.ok(result.summary.failureReasons.some((reason) => reason.startsWith("dataset-governance:")));
  } finally {
    rmSync(temp, { recursive: true, force: true });
  }
});

test("openapi drift gate fails on generated-client drift and restores the committed schema", async () => {
  const temp = makeTempRoot("// committed schema\n");
  try {
    const { result } = await runWithTestRoot({
      root: temp,
      changedFiles: ["src/Contracts/openapi/radplan-api-v1.json"],
      overrides: [
        {
          includes: "@radplan/contracts-client generate",
          response: () => {
            writeFileSync(join(temp, schemaRelativePath), "// regenerated different schema\n");
            return ok();
          },
        },
      ],
    });
    assert.equal(result.exitCode, 1);
    const gate = result.summary.gates.find((entry) => entry.id === "openapi-drift");
    assert.equal(gate.status, "failed");
    assert.match(gate.reason, /Generated TypeScript schema differs/);
    assert.equal(readFileSync(join(temp, schemaRelativePath), "utf8"), "// committed schema\n");
    assert.equal(result.summary.overall, "failed");
  } finally {
    rmSync(temp, { recursive: true, force: true });
  }
});

test("openapi drift gate fails with actionable reason when the snapshot test fails", async () => {
  const temp = makeTempRoot("// schema\n");
  try {
    const { result } = await runWithTestRoot({
      root: temp,
      changedFiles: ["src/Contracts/openapi/radplan-api-v1.json"],
      overrides: [
        { includes: "FullyQualifiedName~OpenApi_document", response: failed(1, "Failed! Snapshot mismatch") },
      ],
    });
    assert.equal(result.exitCode, 1);
    const gate = result.summary.gates.find((entry) => entry.id === "openapi-drift");
    assert.equal(gate.status, "failed");
    assert.match(gate.reason, /OpenAPI snapshot drift/);
    assert.equal(readFileSync(join(temp, schemaRelativePath), "utf8"), "// schema\n");
  } finally {
    rmSync(temp, { recursive: true, force: true });
  }
});

test("skip guard fails on skipped tests when CI/database is expected and allows local skips", async () => {
  const skippedOutput =
    "apps/web test:       Tests  2 skipped | 36 passed (38)\n" +
    "tools/ci test: # tests 12\n" +
    "tools/ci test: # pass 12\n" +
    "tools/ci test: # fail 0\n" +
    "tools/ci test: # skipped 0\n";

  const enforced = await runWithTestRoot({
    changedFiles: ["apps/web/src/App.tsx"],
    requireNoSkips: true,
    overrides: [{ includes: "pnpm test", response: ok(skippedOutput) }],
  });
  try {
    assert.equal(enforced.result.exitCode, 1);
    const skipGuard = enforced.result.summary.gates.find((gate) => gate.id === "skip-guard");
    assert.equal(skipGuard.status, "failed");
    assert.match(skipGuard.reason, /Skip guard failed: 2 test\(s\) were skipped/);
    assert.equal(skipGuard.details.skippedTests, 2);
    assert.equal(skipGuard.details.enforced, true);
  } finally {
    rmSync(enforced.temp, { recursive: true, force: true });
  }

  const local = await runWithTestRoot({
    changedFiles: ["apps/web/src/App.tsx"],
    requireNoSkips: false,
    overrides: [{ includes: "pnpm test", response: ok(skippedOutput) }],
  });
  try {
    assert.equal(local.result.exitCode, 0);
    const skipGuard = local.result.summary.gates.find((gate) => gate.id === "skip-guard");
    assert.equal(skipGuard.status, "passed");
    assert.equal(skipGuard.details.skippedTests, 2);
    assert.equal(skipGuard.details.enforced, false);
    assert.match(skipGuard.reason, /allowed locally/);
  } finally {
    rmSync(local.temp, { recursive: true, force: true });
  }
});

test("unparseable test output fails the test gate and the enforced skip guard", async () => {
  const run = await runWithTestRoot({
    changedFiles: ["apps/web/src/App.tsx"],
    requireNoSkips: true,
    overrides: [{ includes: "pnpm test", response: ok("tests executed but summary missing") }],
  });
  try {
    assert.equal(run.result.exitCode, 1);
    const workspaceTests = run.result.summary.gates.find((gate) => gate.id === "workspace-tests");
    assert.equal(workspaceTests.status, "failed");
    assert.match(workspaceTests.reason, /Could not parse workspace test summaries/);
    const skipGuard = run.result.summary.gates.find((gate) => gate.id === "skip-guard");
    assert.equal(skipGuard.status, "failed");
    assert.match(skipGuard.reason, /could not evaluate test results/);
  } finally {
    rmSync(run.temp, { recursive: true, force: true });
  }
});

test("selecting an unavailable required suite fails closed with an explicit reason", async () => {
  const run = await runWithTestRoot({ changedFiles: ["native/dose/kernel.cpp"] });
  try {
    assert.equal(run.result.exitCode, 1);
    assert.equal(run.result.summary.overall, "failed");
    const gate = run.result.summary.gates.find((entry) => entry.id === "clinical-regression");
    assert.equal(gate.selected, true);
    assert.equal(gate.status, "not_available");
    assert.match(gate.failureReason, /Selected required suite 'clinical-regression' is unavailable/);
    assert.ok(run.result.summary.failureReasons.some((reason) => reason.includes("clinical-regression")));
    assert.ok(!run.executor.calls.some((call) => call.includes("clinical-regression")));
  } finally {
    rmSync(run.temp, { recursive: true, force: true });
  }
});

test("vulnerability scan fails on blocking findings and malformed scanner output", async () => {
  const vulnerable =
    "The given project `Risk.Project` has the following vulnerable packages\n" +
    "   > Newtonsoft.Json (v12.0.1)\n" +
    "      Severity: High\n";

  const blocking = await runWithTestRoot({
    changedFiles: ["docs/README.md"],
    overrides: [{ includes: "dotnet list RadPlanStudio.slnx package --vulnerable", response: ok(vulnerable) }],
  });
  try {
    assert.equal(blocking.result.exitCode, 1);
    const gate = blocking.result.summary.gates.find((entry) => entry.id === "vulnerability-scan");
    assert.equal(gate.status, "failed");
    assert.match(gate.reason, /Blocking vulnerabilities found/);
    assert.equal(gate.findings.dotnet.blocking.length, 1);
    assert.equal(gate.findings.dotnet.blocking[0].severity, "High");
  } finally {
    rmSync(blocking.temp, { recursive: true, force: true });
  }

  const malformed = await runWithTestRoot({
    changedFiles: ["docs/README.md"],
    overrides: [{ includes: "pnpm audit --json", response: ok("not-json") }],
  });
  try {
    assert.equal(malformed.result.exitCode, 1);
    const gate = malformed.result.summary.gates.find((entry) => entry.id === "vulnerability-scan");
    assert.equal(gate.status, "failed");
    assert.match(gate.reason, /npm vulnerability scan failed: Invalid pnpm audit JSON/);
  } finally {
    rmSync(malformed.temp, { recursive: true, force: true });
  }
});

test("dotnet build failure is recorded with actionable diagnostics and summary output", async () => {
  const run = await runWithTestRoot({
    changedFiles: ["src/BuildingBlocks/RadPlan.Contracts/Foo.cs"],
    overrides: [
      {
        includes: "dotnet build RadPlanStudio.slnx",
        response: failed(1, "error CS1002: ; expected"),
      },
    ],
  });
  try {
    assert.equal(run.result.exitCode, 1);
    const summary = JSON.parse(readFileSync(run.outputPath, "utf8"));
    const gate = summary.gates.find((entry) => entry.id === "dotnet-build");
    assert.equal(gate.status, "failed");
    assert.equal(gate.exitCode, 1);
    assert.match(gate.reason, /\.NET build exited with status 1/);
    assert.match(gate.details.outputTail, /CS1002/);
    assert.equal(summary.overall, "failed");
    assert.ok(summary.failureReasons[0].startsWith("dotnet-build:"));
  } finally {
    rmSync(run.temp, { recursive: true, force: true });
  }
});

test("CLI select prints the gate plan without executing gates", () => {
  const result = spawnSync(
    process.execPath,
    [join(toolDirectory, "gates.mjs"), "select", "--root", repositoryRoot, "--all"],
    { encoding: "utf8" },
  );
  assert.equal(result.status, 0, result.stderr);
  const plan = JSON.parse(result.stdout);
  assert.equal(plan.mode, "all");
  assert.ok(plan.selectedGates.includes("dotnet-build"));
  assert.ok(GATE_CATALOG.some((gate) => gate.id === "skip-guard"));
});
