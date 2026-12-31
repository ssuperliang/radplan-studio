import { spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import { existsSync, mkdirSync, readFileSync, renameSync, rmSync, writeFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { validateClinicalDatasetRepository } from "./datasets.mjs";

/**
 * Required gate catalog. Gate ids are stable machine-readable names; suite names map to gates
 * through tests/test-impact-map.json. Unavailable suites stay registered as explicit
 * `not_available` gates so a required unavailable suite fails loudly instead of passing silently.
 */
export const GATE_CATALOG = [
  {
    id: "workspace-install",
    suite: "workspace",
    description: "Install workspace dependencies frozen to pnpm-lock.yaml",
    available: true,
  },
  {
    id: "dotnet-build",
    suite: "dotnet",
    description: "Build the .NET solution in Release with warnings as errors",
    available: true,
  },
  {
    id: "dotnet-tests",
    suite: "dotnet",
    description: "Run .NET unit, integration and contract tests (PostgreSQL when configured)",
    available: true,
    dependsOn: ["dotnet-build"],
  },
  {
    id: "openapi-drift",
    suite: "contracts",
    description: "Verify the OpenAPI snapshot and generated TypeScript client match the server contract",
    available: true,
    dependsOn: ["dotnet-build"],
  },
  {
    id: "workspace-build",
    suite: "workspace",
    description: "Build all workspace packages",
    available: true,
    dependsOn: ["workspace-install"],
  },
  {
    id: "workspace-typecheck",
    suite: "workspace",
    description: "Typecheck all workspace packages",
    available: true,
    dependsOn: ["workspace-install"],
  },
  {
    id: "workspace-tests",
    suite: "workspace",
    description: "Run all workspace test suites",
    available: true,
    dependsOn: ["workspace-install"],
  },
  {
    id: "vulnerability-scan",
    suite: "security",
    description: "Scan NuGet and npm dependencies; fail on high/critical findings or scanner failure",
    available: true,
  },
  {
    id: "dataset-governance",
    suite: "datasets",
    description: "Validate clinical dataset manifests, index immutability, checksums and synthetic PHI-free fixtures",
    available: true,
  },
  {
    id: "skip-guard",
    suite: "quality",
    description: "Fail when tests are skipped in an environment expected to execute them",
    available: true,
    derived: true,
  },
  {
    id: "clinical-regression",
    suite: "clinical-regression",
    description: "Clinical numerical and DICOM reference regression suite",
    available: false,
    reason: "Clinical engines and approved golden datasets arrive with F2/F4; no clinical regression suite exists yet",
  },
  {
    id: "performance-tests",
    suite: "performance",
    description: "Performance budget suite",
    available: false,
    reason: "Performance budgets and compute workloads arrive with F4/F5; no performance suite exists yet",
  },
  {
    id: "ui-e2e",
    suite: "ui-e2e",
    description: "Cross-browser and desktop end-to-end suite",
    available: false,
    reason: "End-to-end UI/desktop automation arrives with F3/F5; no end-to-end suite exists yet",
  },
];

const GATE_BY_ID = new Map(GATE_CATALOG.map((gate) => [gate.id, gate]));
const GATE_STATUSES = new Set(["passed", "failed", "skipped", "not_available"]);

export const DEFAULT_IMPACT_MAP_PATH = "tests/test-impact-map.json";
const OPENAPI_SCHEMA_PATH = "src/Contracts/RadPlan.Contracts.Client/src/schema.d.ts";

function requireString(value, field) {
  if (typeof value !== "string" || value.trim().length === 0) {
    throw new Error(`${field} is required`);
  }

  return value;
}

function patternToRegExp(pattern) {
  const normalized = pattern.replace(/\\/g, "/");
  let source = "^";

  for (let index = 0; index < normalized.length; index += 1) {
    const character = normalized[index];
    if (character === "*") {
      if (normalized[index + 1] === "*") {
        index += 1;
        if (normalized[index + 1] === "/") {
          index += 1;
          source += "(?:.*/)?";
        } else {
          source += ".*";
        }
      } else {
        source += "[^/]*";
      }
    } else if (character === "?") {
      source += "[^/]";
    } else {
      source += character.replace(/[.+^${}()|[\]\\]/g, "\\$&");
    }
  }

  return new RegExp(`${source}$`);
}

export function normalizeChangedPath(path) {
  return String(path)
    .trim()
    .replace(/\\/g, "/")
    .replace(/^\.\//, "")
    .replace(/\/+/g, "/");
}

/**
 * Loads and validates the change-impact map (TPS-FR-186). Any malformed map fails closed so a
 * broken selector can never silently narrow the required gates.
 */
export function loadImpactMap(root, mapPath = DEFAULT_IMPACT_MAP_PATH) {
  const absolute = resolve(root, mapPath);
  let parsed;
  try {
    parsed = JSON.parse(readFileSync(absolute, "utf8"));
  } catch (error) {
    throw new Error(`Unable to load impact map ${mapPath}: ${error.message}`);
  }

  if (!parsed || typeof parsed !== "object" || parsed.schemaVersion !== 1) {
    throw new Error("Impact map schemaVersion must be 1");
  }

  const suites = parsed.suites;
  if (!suites || typeof suites !== "object" || Array.isArray(suites) || Object.keys(suites).length === 0) {
    throw new Error("Impact map suites must be a non-empty object");
  }

  for (const [suiteName, gateIds] of Object.entries(suites)) {
    if (!Array.isArray(gateIds) || gateIds.length === 0) {
      throw new Error(`Impact map suite '${suiteName}' must list at least one gate`);
    }

    for (const gateId of gateIds) {
      const gate = GATE_BY_ID.get(gateId);
      if (!gate) throw new Error(`Impact map suite '${suiteName}' references unknown gate '${gateId}'`);
      if (gate.suite !== suiteName) {
        throw new Error(`Gate '${gateId}' belongs to suite '${gate.suite}', not '${suiteName}'`);
      }
    }
  }

  for (const field of ["alwaysSuites", "fullSuites"]) {
    if (!Array.isArray(parsed[field])) throw new Error(`Impact map ${field} must be an array`);
    for (const suiteName of parsed[field]) {
      if (!(suiteName in suites)) throw new Error(`Impact map ${field} references unknown suite '${suiteName}'`);
    }
  }

  if (!Array.isArray(parsed.rules)) throw new Error("Impact map rules must be an array");
  const ruleIds = new Set();
  const rules = parsed.rules.map((rule, index) => {
    if (!rule || typeof rule !== "object") throw new Error(`Impact map rules[${index}] must be an object`);
    const id = requireString(rule.id, `rules[${index}].id`);
    if (ruleIds.has(id)) throw new Error(`Impact map rule id '${id}' is duplicated`);
    ruleIds.add(id);
    if (!Array.isArray(rule.patterns) || rule.patterns.length === 0) {
      throw new Error(`Impact map rule '${id}' requires at least one pattern`);
    }

    const patterns = rule.patterns.map((pattern, patternIndex) =>
      requireString(pattern, `rules[${index}].patterns[${patternIndex}]`),
    );
    if (!Array.isArray(rule.suites)) throw new Error(`Impact map rule '${id}' suites must be an array`);
    for (const suiteName of rule.suites) {
      if (!(suiteName in suites)) throw new Error(`Impact map rule '${id}' references unknown suite '${suiteName}'`);
    }

    return { id, patterns, suites: [...rule.suites], matchers: patterns.map(patternToRegExp) };
  });

  return {
    schemaVersion: 1,
    alwaysSuites: [...parsed.alwaysSuites],
    fullSuites: [...parsed.fullSuites],
    suites,
    suiteOrder: Object.keys(suites),
    rules,
  };
}

/**
 * Selects required suites and gates from changed files. Unknown or absent changed files fall
 * back to the complete set of currently available required suites (never to a narrower subset).
 */
export function selectGates({ changedFiles = [], all = false, impactMap }) {
  if (!impactMap) throw new Error("impactMap is required");
  const normalizedFiles = [...new Set(changedFiles.map(normalizeChangedPath).filter((path) => path.length > 0))];
  const selectedSuites = new Set(impactMap.alwaysSuites);
  const unmatchedFiles = [];
  const matchedRules = [];
  let mode;
  let reason;

  if (all) {
    mode = "all";
    reason = "Explicit full gate run (--all)";
    for (const suiteName of impactMap.fullSuites) selectedSuites.add(suiteName);
  } else if (normalizedFiles.length === 0) {
    mode = "all";
    reason = "No changed-file list was provided; selecting the full required gate set (fail-safe)";
    for (const suiteName of impactMap.fullSuites) selectedSuites.add(suiteName);
  } else {
    for (const path of normalizedFiles) {
      let matched = false;
      for (const rule of impactMap.rules) {
        if (rule.matchers.some((matcher) => matcher.test(path))) {
          matched = true;
          matchedRules.push(rule.id);
          for (const suiteName of rule.suites) selectedSuites.add(suiteName);
        }
      }

      if (!matched) unmatchedFiles.push(path);
    }

    if (unmatchedFiles.length > 0) {
      mode = "unknown-path-fallback";
      reason = `Changed paths not covered by the impact map (${unmatchedFiles.join(", ")}); selecting the full required gate set`;
      for (const suiteName of impactMap.fullSuites) selectedSuites.add(suiteName);
    } else {
      mode = "changed-files";
      reason = "Suites selected by tests/test-impact-map.json";
    }
  }

  const selectedGateIds = new Set(["skip-guard"]);

  for (const suiteName of impactMap.suiteOrder) {
    if (!selectedSuites.has(suiteName)) continue;
    for (const gateId of impactMap.suites[suiteName]) selectedGateIds.add(gateId);
  }

  // Dependencies are pulled in even when only an indirect gate was selected (for example a
  // contracts-only change runs openapi-drift and therefore dotnet-build).
  const queue = [...selectedGateIds];
  while (queue.length > 0) {
    const gateId = queue.pop();
    const gate = GATE_BY_ID.get(gateId);
    for (const dependency of gate?.dependsOn ?? []) {
      if (!selectedGateIds.has(dependency)) {
        selectedGateIds.add(dependency);
        queue.push(dependency);
      }
    }
  }

  const selectedGates = GATE_CATALOG.filter((gate) => selectedGateIds.has(gate.id)).map((gate) => gate.id);
  const selectedUnavailableGates = selectedGates.filter((gateId) => !GATE_BY_ID.get(gateId).available);

  return {
    mode,
    reason,
    changedFiles: normalizedFiles,
    matchedRules: [...new Set(matchedRules)],
    unmatchedFiles,
    selectedSuites: impactMap.suiteOrder.filter((suiteName) => selectedSuites.has(suiteName)),
    selectedGates,
    selectedUnavailableGates,
  };
}

export function parseDotnetTestOutput(output) {
  const totals = { total: 0, passed: 0, failed: 0, skipped: 0 };
  let summaries = 0;
  const pattern = /(?:Passed|Failed)!?\s+- Failed:\s*(\d+),\s*Passed:\s*(\d+),\s*Skipped:\s*(\d+),\s*Total:\s*(\d+)/g;
  for (const match of String(output).matchAll(pattern)) {
    summaries += 1;
    totals.failed += Number(match[1]);
    totals.passed += Number(match[2]);
    totals.skipped += Number(match[3]);
    totals.total += Number(match[4]);
  }

  return summaries > 0 ? totals : null;
}

export function parseWorkspaceTestOutput(output) {
  const totals = { total: 0, passed: 0, failed: 0, skipped: 0 };
  let summaries = 0;
  const lines = String(output).split(/\r?\n/);

  for (const line of lines) {
    // node:test summary rows may carry pnpm recursive prefixes such as "tools/ci test: # tests 12".
    const nodeTests = line.match(/# tests\s+(\d+)\s*$/);
    if (nodeTests) {
      summaries += 1;
      totals.total += Number(nodeTests[1]);
    }

    const nodePass = line.match(/# pass\s+(\d+)\s*$/);
    if (nodePass) totals.passed += Number(nodePass[1]);

    const nodeFail = line.match(/# fail\s+(\d+)\s*$/);
    if (nodeFail) totals.failed += Number(nodeFail[1]);

    const nodeSkipped = line.match(/# skipped\s+(\d+)\s*$/);
    if (nodeSkipped) totals.skipped += Number(nodeSkipped[1]);

    // vitest summary rows: "Tests  38 passed (38)" / "Tests  1 failed | 2 passed (3)".
    const vitestSummary = line.match(/\bTests\s+(.+)$/);
    if (vitestSummary && !line.includes("#")) {
      const counts = [...vitestSummary[1].matchAll(/(\d+)\s+(passed|failed|skipped|todo)/g)];
      if (counts.length > 0) {
        summaries += 1;
        let lineTotal = 0;
        for (const count of counts) {
          const value = Number(count[1]);
          const kind = count[2];
          if (kind === "passed") totals.passed += value;
          else if (kind === "failed") totals.failed += value;
          else totals.skipped += value;
          lineTotal += value;
        }
        totals.total += lineTotal;
      }
    }
  }

  return summaries > 0 && totals.total > 0 ? totals : null;
}

export function parseDotnetVulnerabilityOutput(output) {
  const text = String(output);
  if (!text.includes("The given project")) {
    throw new Error("Unexpected dotnet vulnerability scan output: no project sections found");
  }

  const findings = [];
  let currentProject = null;
  let currentFinding = null;
  let vulnerableProjects = 0;

  for (const line of text.split(/\r?\n/)) {
    const vulnerableHeader = line.match(/The given project `([^`]+)` has the following vulnerable packages/);
    if (vulnerableHeader) {
      currentProject = vulnerableHeader[1];
      currentFinding = null;
      vulnerableProjects += 1;
      continue;
    }

    const cleanHeader = line.match(/The given project `([^`]+)` has no vulnerable packages/);
    if (cleanHeader) {
      currentProject = null;
      currentFinding = null;
      continue;
    }

    const packageLine = line.match(/^\s*>\s+(\S+)\s+\(([^)]+)\)/);
    if (packageLine) {
      currentFinding = {
        project: currentProject ?? "unknown",
        package: packageLine[1],
        version: packageLine[2].replace(/^v/i, ""),
        severity: "Unknown",
      };
      findings.push(currentFinding);
      continue;
    }

    const severityLine = line.match(/Severity:\s*([A-Za-z]+)/i);
    if (severityLine && currentFinding) {
      const severity = severityLine[1].toLowerCase();
      currentFinding.severity = severity.charAt(0).toUpperCase() + severity.slice(1);
    }
  }

  if (vulnerableProjects > 0 && findings.length === 0) {
    throw new Error("dotnet vulnerability scan reported vulnerable projects without parseable package rows");
  }

  return findings;
}

export function blockingDotnetVulnerabilities(findings) {
  return findings.filter((finding) => ["critical", "high", "unknown"].includes(finding.severity.toLowerCase()));
}

export function parsePnpmAuditOutput(text) {
  let parsed;
  try {
    parsed = JSON.parse(String(text));
  } catch (error) {
    throw new Error(`Invalid pnpm audit JSON: ${error.message}`);
  }

  const vulnerabilities = parsed?.metadata?.vulnerabilities;
  if (
    !vulnerabilities ||
    typeof vulnerabilities !== "object" ||
    !["low", "moderate", "high", "critical"].every((key) => Number.isInteger(vulnerabilities[key]))
  ) {
    throw new Error("pnpm audit JSON is missing metadata.vulnerabilities counts");
  }

  return {
    info: Number(vulnerabilities.info ?? 0),
    low: vulnerabilities.low,
    moderate: vulnerabilities.moderate,
    high: vulnerabilities.high,
    critical: vulnerabilities.critical,
  };
}

function defaultExecuteCommand(command, args, options) {
  const result = spawnSync(command, args, {
    cwd: options.cwd,
    env: options.env,
    encoding: "utf8",
    maxBuffer: 64 * 1024 * 1024,
    timeout: options.timeoutMs,
    shell: process.platform === "win32",
  });

  return {
    status: result.status,
    signal: result.signal ?? null,
    stdout: result.stdout ?? "",
    stderr: result.stderr ?? "",
    error: result.error ? result.error.message : null,
    timedOut: result.error?.code === "ETIMEDOUT",
  };
}

function describeInputFile(root, relativePath) {
  const fullPath = join(root, relativePath);
  if (!existsSync(fullPath)) return { path: relativePath, present: false };
  const content = readFileSync(fullPath);
  return {
    path: relativePath,
    present: true,
    size: content.length,
    sha256: createHash("sha256").update(content).digest("hex"),
  };
}

function outputTail(...chunks) {
  const combined = chunks.filter(Boolean).join("\n").trim();
  return combined.length <= 4000 ? combined : `…${combined.slice(-4000)}`;
}

function failedResult(extra, reason) {
  return { status: "failed", reason, ...extra };
}

async function runCommand(context, command, args, options = {}) {
  const commandLine = [command, ...args].join(" ");
  let result;
  try {
    result = await context.execute(command, args, {
      cwd: context.root,
      env: context.env,
      timeoutMs: options.timeoutMs ?? 20 * 60 * 1000,
    });
  } catch (error) {
    result = {
      status: null,
      stdout: "",
      stderr: "",
      error: error.message,
      timedOut: false,
    };
  }

  if (context.log) {
    context.log(`\n$ ${commandLine}\n`);
    if (result.stdout) context.log(result.stdout);
    if (result.stderr) context.log(result.stderr);
    if (result.error) context.log(`[command error] ${result.error}\n`);
  }

  return {
    command: commandLine,
    status: result.status,
    signal: result.signal ?? null,
    stdout: result.stdout ?? "",
    stderr: result.stderr ?? "",
    error: result.error ?? null,
    timedOut: Boolean(result.timedOut),
  };
}

function commandFailureReason(run, label) {
  if (run.error) return `${label} could not run: ${run.error}`;
  if (run.timedOut) return `${label} timed out`;
  return `${label} exited with status ${run.status}`;
}

async function runGate(gateId, context) {
  switch (gateId) {
    case "workspace-install": {
      const run = await runCommand(context, "pnpm", ["install", "--frozen-lockfile"]);
      return run.status === 0
        ? { status: "passed", command: run.command }
        : failedResult({ command: run.command, exitCode: run.status, details: { outputTail: outputTail(run.stdout, run.stderr) } }, commandFailureReason(run, "Workspace install"));
    }

    case "dotnet-build": {
      const run = await runCommand(context, "dotnet", ["build", "RadPlanStudio.slnx", "-c", "Release", "-warnaserror", "--nologo"]);
      return run.status === 0
        ? { status: "passed", command: run.command }
        : failedResult({ command: run.command, exitCode: run.status, details: { outputTail: outputTail(run.stdout, run.stderr) } }, commandFailureReason(run, ".NET build"));
    }

    case "dotnet-tests": {
      const run = await runCommand(context, "dotnet", ["test", "RadPlanStudio.slnx", "-c", "Release", "--no-build", "--nologo", "-v", "minimal"]);
      const tests = parseDotnetTestOutput(`${run.stdout}\n${run.stderr}`);
      const extra = {
        command: run.command,
        exitCode: run.status,
        ...(tests ? { tests } : {}),
        details: { outputTail: outputTail(run.stdout, run.stderr) },
      };
      if (run.status !== 0) return failedResult(extra, commandFailureReason(run, ".NET tests"));
      if (!tests) return failedResult(extra, "Could not parse a .NET test summary from the output");
      if (tests.failed > 0) return failedResult(extra, `.NET tests reported ${tests.failed} failure(s)`);
      return { status: "passed", ...extra };
    }

    case "openapi-drift": {
      const schemaPath = join(context.root, OPENAPI_SCHEMA_PATH);
      let originalSchema;
      try {
        originalSchema = readFileSync(schemaPath, "utf8");
      } catch (error) {
        return failedResult({}, `Unable to read generated TypeScript schema ${OPENAPI_SCHEMA_PATH}: ${error.message}`);
      }

      const snapshotRun = await runCommand(context, "dotnet", [
        "test",
        "tests/contract/RadPlan.Server.ContractTests/RadPlan.Server.ContractTests.csproj",
        "-c",
        "Release",
        "--no-build",
        "--nologo",
        "--filter",
        "FullyQualifiedName~OpenApi_document_matches_committed_v1_snapshot",
      ]);
      if (snapshotRun.status !== 0) {
        return failedResult(
          {
            command: snapshotRun.command,
            exitCode: snapshotRun.status,
            details: { outputTail: outputTail(snapshotRun.stdout, snapshotRun.stderr) },
          },
          "OpenAPI snapshot drift: server-generated OpenAPI differs from src/Contracts/openapi/radplan-api-v1.json; regenerate with RADPLAN_UPDATE_OPENAPI_SNAPSHOT=1",
        );
      }

      let generateRun;
      let generatedSchema;
      try {
        generateRun = await runCommand(context, "pnpm", ["--filter", "@radplan/contracts-client", "generate"]);
        if (generateRun.status !== 0) {
          return failedResult(
            {
              command: `${snapshotRun.command} && ${generateRun.command}`,
              exitCode: generateRun.status,
              details: { outputTail: outputTail(generateRun.stdout, generateRun.stderr) },
            },
            commandFailureReason(generateRun, "OpenAPI TypeScript generation"),
          );
        }

        generatedSchema = readFileSync(schemaPath, "utf8");
      } finally {
        // The drift check must never leave a rewritten generated client in the working tree.
        writeFileSync(schemaPath, originalSchema, "utf8");
      }

      if (generatedSchema !== originalSchema) {
        return failedResult(
          {
            command: `${snapshotRun.command} && ${generateRun.command}`,
            details: { schemaChanged: true },
          },
          `Generated TypeScript schema differs from committed ${OPENAPI_SCHEMA_PATH}; run "pnpm --filter @radplan/contracts-client generate" and commit the result`,
        );
      }

      return {
        status: "passed",
        command: `${snapshotRun.command} && ${generateRun.command}`,
        details: { schemaRestored: true },
      };
    }

    case "workspace-build": {
      const run = await runCommand(context, "pnpm", ["build"]);
      return run.status === 0
        ? { status: "passed", command: run.command }
        : failedResult({ command: run.command, exitCode: run.status, details: { outputTail: outputTail(run.stdout, run.stderr) } }, commandFailureReason(run, "Workspace build"));
    }

    case "workspace-typecheck": {
      const run = await runCommand(context, "pnpm", ["typecheck"]);
      return run.status === 0
        ? { status: "passed", command: run.command }
        : failedResult({ command: run.command, exitCode: run.status, details: { outputTail: outputTail(run.stdout, run.stderr) } }, commandFailureReason(run, "Workspace typecheck"));
    }

    case "workspace-tests": {
      const run = await runCommand(context, "pnpm", ["test"]);
      const tests = parseWorkspaceTestOutput(`${run.stdout}\n${run.stderr}`);
      const extra = {
        command: run.command,
        exitCode: run.status,
        ...(tests ? { tests } : {}),
        details: { outputTail: outputTail(run.stdout, run.stderr) },
      };
      if (run.status !== 0) return failedResult(extra, commandFailureReason(run, "Workspace tests"));
      if (!tests) return failedResult(extra, "Could not parse workspace test summaries from the output");
      if (tests.failed > 0) return failedResult(extra, `Workspace tests reported ${tests.failed} failure(s)`);
      return { status: "passed", ...extra };
    }

    case "vulnerability-scan": {
      const dotnetRun = await runCommand(context, "dotnet", ["list", "RadPlanStudio.slnx", "package", "--vulnerable", "--include-transitive"]);
      const commands = [dotnetRun.command];
      if (dotnetRun.status !== 0) {
        return failedResult(
          {
            command: dotnetRun.command,
            exitCode: dotnetRun.status,
            details: { outputTail: outputTail(dotnetRun.stdout, dotnetRun.stderr) },
          },
          commandFailureReason(dotnetRun, "NuGet vulnerability scan"),
        );
      }

      let dotnetFindings;
      try {
        dotnetFindings = parseDotnetVulnerabilityOutput(dotnetRun.stdout);
      } catch (error) {
        return failedResult({ command: dotnetRun.command, details: { outputTail: outputTail(dotnetRun.stdout, dotnetRun.stderr) } }, error.message);
      }

      const blockingDotnet = blockingDotnetVulnerabilities(dotnetFindings);

      const npmRun = await runCommand(context, "pnpm", ["audit", "--json"], { timeoutMs: 3 * 60 * 1000 });
      commands.push(npmRun.command);
      let npmCounts;
      try {
        npmCounts = parsePnpmAuditOutput(npmRun.stdout);
      } catch (error) {
        return failedResult(
          {
            commands,
            command: commands.join(" && "),
            exitCode: npmRun.status,
            details: { outputTail: outputTail(npmRun.stdout, npmRun.stderr) },
          },
          `npm vulnerability scan failed: ${error.message}`,
        );
      }

      const npmBlocking = npmCounts.high + npmCounts.critical;
      const findings = {
        dotnet: { total: dotnetFindings.length, blocking: blockingDotnet },
        npm: npmCounts,
      };
      const extra = { command: commands.join(" && "), commands, findings };

      if (blockingDotnet.length > 0 || npmBlocking > 0) {
        return failedResult(
          extra,
          `Blocking vulnerabilities found: NuGet ${blockingDotnet.length} high/critical/unknown finding(s), npm ${npmCounts.high} high and ${npmCounts.critical} critical`,
        );
      }

      return { status: "passed", ...extra };
    }

    case "dataset-governance": {
      try {
        const result = validateClinicalDatasetRepository({ root: context.root });
        return {
          status: "passed",
          command: "dataset governance validation",
          details: {
            datasetCount: result.datasetCount,
            datasets: result.datasets.map((dataset) => ({
              datasetId: dataset.datasetId,
              version: dataset.version,
              digest: dataset.digest,
              toleranceStatus: dataset.toleranceStatus,
              releaseEligible: dataset.releaseEligible,
            })),
          },
        };
      } catch (error) {
        return failedResult(
          { command: "dataset governance validation", details: { outputTail: outputTail(error.message) } },
          error.message,
        );
      }
    }

    default:
      return failedResult({}, `No implementation registered for gate '${gateId}'`);
  }
}

function writeJsonAtomically(path, data) {
  const absolute = resolve(path);
  mkdirSync(dirname(absolute), { recursive: true });
  const temporary = `${absolute}.tmp-${process.pid}`;
  try {
    writeFileSync(temporary, `${JSON.stringify(data, null, 2)}\n`, "utf8");
    renameSync(temporary, absolute);
  } catch (error) {
    rmSync(temporary, { force: true });
    throw error;
  }
}

export function validateGateSummary(summary) {
  const problems = [];
  if (!summary || typeof summary !== "object" || Array.isArray(summary)) {
    throw new Error("Gate summary must be an object");
  }

  if (summary.schemaVersion !== 1) problems.push("schemaVersion must be 1");
  if (summary.application !== "RadPlan Studio") problems.push("application must be 'RadPlan Studio'");
  if (typeof summary.generatedAt !== "string" || Number.isNaN(Date.parse(summary.generatedAt))) {
    problems.push("generatedAt must be a valid ISO-8601 timestamp");
  }

  if (summary.overall !== "passed" && summary.overall !== "failed") {
    problems.push("overall must be passed or failed");
  }

  if (!summary.selection || typeof summary.selection !== "object") {
    problems.push("selection is required");
  }

  if (!Array.isArray(summary.inputs) || summary.inputs.length === 0) {
    problems.push("inputs must be a non-empty array");
  } else {
    for (const [index, input] of summary.inputs.entries()) {
      if (!input || typeof input !== "object") {
        problems.push(`inputs[${index}] must be an object`);
        continue;
      }
      if (typeof input.path !== "string" || input.path.trim().length === 0) {
        problems.push(`inputs[${index}].path is required`);
      }
      if (typeof input.present !== "boolean") {
        problems.push(`inputs[${index}].present must be boolean`);
      }
      if (input.present) {
        if (!/^[0-9a-f]{64}$/.test(input.sha256 ?? "")) problems.push(`inputs[${index}].sha256 must be a lowercase SHA-256`);
        if (!Number.isInteger(input.size) || input.size < 0) problems.push(`inputs[${index}].size must be a non-negative integer`);
      }
    }
  }

  if (!Array.isArray(summary.gates) || summary.gates.length === 0) {
    problems.push("gates must be a non-empty array");
  } else {
    const ids = new Set();
    for (const [index, gate] of summary.gates.entries()) {
      if (!gate || typeof gate !== "object") {
        problems.push(`gates[${index}] must be an object`);
        continue;
      }

      if (!GATE_BY_ID.has(gate.id)) problems.push(`gates[${index}].id is unknown: ${gate.id}`);
      if (ids.has(gate.id)) problems.push(`gates[${index}].id is duplicated: ${gate.id}`);
      ids.add(gate.id);
      if (!GATE_STATUSES.has(gate.status)) problems.push(`gates[${index}].status is invalid: ${gate.status}`);
      if (typeof gate.selected !== "boolean") problems.push(`gates[${index}].selected must be boolean`);
      if (gate.selected && (gate.status === "failed" || gate.status === "not_available") && summary.overall === "passed") {
        problems.push(`gates[${index}] is selected and ${gate.status} but overall is passed`);
      }
    }
  }

  if (problems.length > 0) throw new Error(`Invalid gate summary: ${problems.join("; ")}`);
  return true;
}

/**
 * Executes the selected gates in catalog order, evaluates the derived skip guard and returns a
 * validated summary. `executeCommand` and `log` are injectable for tests.
 */
export async function runGates(options = {}) {
  const root = resolve(options.root ?? process.cwd());
  const impactMapPath = options.impactMapPath ?? DEFAULT_IMPACT_MAP_PATH;
  const impactMap = options.impactMap ?? loadImpactMap(root, impactMapPath);
  const inputs = [...new Set([impactMapPath, "global.json", "pnpm-lock.yaml"])].map((relativePath) =>
    describeInputFile(root, relativePath),
  );
  const selection = selectGates({
    changedFiles: options.changedFiles ?? [],
    all: Boolean(options.all),
    impactMap,
  });
  const env = options.env ?? process.env;
  const requireNoSkips = options.requireNoSkips ?? Boolean(env.CI || env.RADPLAN_TEST_POSTGRES);
  const context = {
    root,
    env,
    execute: options.executeCommand ?? defaultExecuteCommand,
    log: options.log ?? ((chunk) => process.stdout.write(chunk)),
  };
  const selected = new Set(selection.selectedGates);
  const results = new Map();

  for (const gate of GATE_CATALOG) {
    if (!gate.available) {
      results.set(gate.id, {
        id: gate.id,
        suite: gate.suite,
        description: gate.description,
        selected: selected.has(gate.id),
        status: "not_available",
        reason: gate.reason,
        ...(selected.has(gate.id)
          ? { failureReason: `Selected required suite '${gate.id}' is unavailable: ${gate.reason}` }
          : {}),
      });
      continue;
    }

    if (gate.derived) continue;

    if (!selected.has(gate.id)) {
      results.set(gate.id, {
        id: gate.id,
        suite: gate.suite,
        description: gate.description,
        selected: false,
        status: "skipped",
        reason: "Not selected by the change-impact map for this change set",
      });
      continue;
    }

    const startedAt = Date.now();
    let gateResult;
    try {
      gateResult = await runGate(gate.id, context);
    } catch (error) {
      gateResult = failedResult({}, `Gate threw an unexpected error: ${error.message}`);
    }

    results.set(gate.id, {
      id: gate.id,
      suite: gate.suite,
      description: gate.description,
      selected: true,
      ...gateResult,
      durationMs: Date.now() - startedAt,
    });
  }

  const testGateIds = ["dotnet-tests", "workspace-tests"].filter((gateId) => selected.has(gateId));
  const testResults = testGateIds.map((gateId) => results.get(gateId));
  const parsedTestResults = testResults.filter((gate) => gate?.tests);
  const totalSkipped = parsedTestResults.reduce((sum, gate) => sum + gate.tests.skipped, 0);
  const parseFailures = testGateIds.filter((gateId) => !results.get(gateId)?.tests);
  let skipGuard;
  if (testGateIds.length === 0) {
    skipGuard = {
      status: "passed",
      reason: "No test gates were selected for this change set",
      details: { skippedTests: 0, enforced: requireNoSkips, evaluatedTestGates: [] },
    };
  } else if (requireNoSkips && parseFailures.length > 0) {
    skipGuard = failedResult(
      { details: { skippedTests: totalSkipped, enforced: true, evaluatedTestGates: parsedTestResults.map((gate) => gate.id) } },
      `Skip guard could not evaluate test results for: ${parseFailures.join(", ")}`,
    );
  } else if (requireNoSkips && totalSkipped > 0) {
    skipGuard = failedResult(
      { details: { skippedTests: totalSkipped, enforced: true, evaluatedTestGates: parsedTestResults.map((gate) => gate.id) } },
      `Skip guard failed: ${totalSkipped} test(s) were skipped in an environment expected to execute them (CI or RADPLAN_TEST_POSTGRES is set)`,
    );
  } else {
    skipGuard = {
      status: "passed",
      ...(requireNoSkips ? {} : { reason: "Skipped tests are allowed locally when CI/RADPLAN_TEST_POSTGRES is not set" }),
      details: {
        skippedTests: totalSkipped,
        enforced: requireNoSkips,
        evaluatedTestGates: parsedTestResults.map((gate) => gate.id),
      },
    };
  }

  const skipDescriptor = GATE_BY_ID.get("skip-guard");
  results.set("skip-guard", {
    id: skipDescriptor.id,
    suite: skipDescriptor.suite,
    description: skipDescriptor.description,
    selected: true,
    ...skipGuard,
  });

  const gates = GATE_CATALOG.map((gate) => results.get(gate.id)).filter(Boolean);
  const failureReasons = [];
  for (const gate of gates) {
    if (!gate.selected) continue;
    if (gate.status === "failed") failureReasons.push(`${gate.id}: ${gate.failureReason ?? gate.reason ?? "failed"}`);
    else if (gate.status === "not_available") failureReasons.push(gate.failureReason ?? `${gate.id} is unavailable`);
  }

  const summary = {
    schemaVersion: 1,
    application: "RadPlan Studio",
    generatedAt: new Date(options.generatedAt ?? Date.now()).toISOString(),
    inputs,
    selection,
    overall: failureReasons.length === 0 ? "passed" : "failed",
    failureReasons,
    gates,
  };

  validateGateSummary(summary);

  if (options.output) {
    writeJsonAtomically(options.output, summary);
  }

  return {
    summary,
    exitCode: summary.overall === "passed" ? 0 : 1,
  };
}

function parseCliArguments(argv) {
  const command = argv[0];
  if (command !== "run" && command !== "select") {
    throw new Error("Usage: gates.mjs <run|select> [--all] [--changed-files <file>] [--output <file>] [--root <dir>] [--generated-at <iso>]");
  }

  const options = { command, all: false };
  for (let index = 1; index < argv.length; index += 1) {
    const flag = argv[index];
    if (flag === "--all") {
      options.all = true;
      continue;
    }

    const value = argv[index + 1];
    if (value === undefined || value.startsWith("--")) throw new Error(`Missing value for ${flag}`);
    index += 1;
    if (flag === "--changed-files") options.changedFilesFile = value;
    else if (flag === "--output") options.output = value;
    else if (flag === "--root") options.root = value;
    else if (flag === "--generated-at") options.generatedAt = value;
    else throw new Error(`Unknown argument: ${flag}`);
  }

  return options;
}

function readChangedFiles(file) {
  if (!file) return [];
  if (!existsSync(file)) return [];
  return readFileSync(file, "utf8")
    .split(/\r?\n/)
    .map((line) => line.trim())
    .filter((line) => line.length > 0);
}

const invokedDirectly = process.argv[1] !== undefined && import.meta.url === pathToFileURL(process.argv[1]).href;
if (invokedDirectly) {
  (async () => {
    const options = parseCliArguments(process.argv.slice(2));
    const root = resolve(options.root ?? process.cwd());
    const changedFiles = readChangedFiles(options.changedFilesFile);

    if (options.command === "select") {
      const impactMap = loadImpactMap(root);
      const selection = selectGates({ changedFiles, all: options.all, impactMap });
      console.log(JSON.stringify(selection, null, 2));
      return;
    }

    const output = options.output ?? join("artifacts", "gate-summary.json");
    const result = await runGates({
      root,
      changedFiles,
      all: options.all,
      output,
      generatedAt: options.generatedAt,
    });

    console.log(`\nGate summary (${result.summary.overall}): ${output}`);
    if (result.summary.failureReasons.length > 0) {
      for (const reason of result.summary.failureReasons) console.log(`  - ${reason}`);
    }

    process.exitCode = result.exitCode;
  })().catch((error) => {
    console.error(`gates: ${error.message}`);
    process.exitCode = 1;
  });
}
