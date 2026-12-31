#!/usr/bin/env node
// RadPlan restore verification (T1.5.5). Verifies a backup manifest against the staged bundle:
// manifest digest re-computation, per-member existence/size/SHA-256, artifact snapshot file
// coverage (missing AND extra files detected) and the mandatory audit-schema member. Fail closed:
// any mismatch exits non-zero and the reactivation gate cannot be confirmed. Safe reactivation is
// explicit — an operator passes --confirm-safe-reactivation with their identity after read-only
// checks and audit verification, and the recorded gate state becomes part of the verified manifest
// digest. Review fix: the confirmed manifest is written to a NEW file (default
// <manifest>.confirmed.json, or --output) and the original pending manifest is never overwritten,
// so the pre-reactivation digest stays on record as evidence. Never touches a database.

import { existsSync, readFileSync, readdirSync, statSync } from "node:fs";
import { join } from "node:path";
import process from "node:process";
import {
  REQUIRED_MEMBERS,
  SHA256_PATTERN,
  canonicalJson,
  manifestDigest,
  sha256FileStreaming,
  validateBackupManifest,
} from "./backup-manifest-contract.mjs";
import { fail, isSha256, runCliAsMain, writeJsonAtomically } from "./operations-io.mjs";

export function loadManifest(manifestPath) {
  if (!existsSync(manifestPath)) {
    fail(`Backup manifest does not exist: ${manifestPath}`);
  }
  try {
    return JSON.parse(readFileSync(manifestPath, "utf8"));
  } catch (error) {
    return fail(`Backup manifest is not valid JSON at '${manifestPath}': ${error.message}`);
  }
}

export function verifyManifestObject(manifest, bundleDir, { injectedFs = {} } = {}) {
  const fs = {
    existsSync: injectedFs.existsSync ?? existsSync,
    statSync: injectedFs.statSync ?? statSync,
    readdirSync: injectedFs.readdirSync ?? readdirSync,
    sha256File: injectedFs.sha256File ?? sha256FileStreaming,
  };

  const problems = [];

  // 1. Structural validation + recorded digest re-computation (independent canonical JSON).
  const structureProblems = validateBackupManifest(manifest);
  if (structureProblems.length > 0) {
    problems.push(...structureProblems);
    return { verified: false, problems, checklist: [] };
  }
  const recomputedDigest = manifestDigest(manifest);
  if (recomputedDigest !== manifest.manifestDigest) {
    problems.push(
      `Manifest digest mismatch: recorded ${manifest.manifestDigest}, recomputed ${recomputedDigest}; ` +
        "the manifest was modified after it was built.",
    );
    return { verified: false, problems, checklist: [] };
  }

  const resolveMember = (memberPath) => join(bundleDir, memberPath);

  // 2. Per-member verification (file members; the artifact snapshot is verified file-by-file below).
  for (const name of REQUIRED_MEMBERS) {
    const member = manifest.members[name];
    if (name === "artifactStore") {
      if (!fs.existsSync(resolveMember(member.path))) {
        problems.push(`Member 'artifactStore' directory is missing from the bundle: ${member.path}`);
      }
      continue;
    }
    const memberPath = resolveMember(member.path);
    if (!fs.existsSync(memberPath)) {
      problems.push(`Member '${name}' is missing from the bundle: ${member.path}`);
      continue;
    }
    const stats = fs.statSync(memberPath);
    if (stats.size !== member.size) {
      problems.push(`Member '${name}' size mismatch: manifest ${member.size}, bundle ${stats.size}.`);
    }
    const digest = fs.sha256File(memberPath);
    if (digest !== member.sha256) {
      problems.push(`Member '${name}' SHA-256 mismatch: manifest ${member.sha256}, bundle ${digest}.`);
    }
  }

  // 3. Artifact snapshot coverage: every manifest file present and matching, no extra files.
  const artifactMember = manifest.members.artifactStore;
  const artifactRoot = resolveMember(artifactMember.path);
  if (fs.existsSync(artifactRoot)) {
    const listed = new Map(artifactMember.files.map((file) => [file.path, file]));
    const present = new Set();
    for (const file of artifactMember.files) {
      const filePath = join(artifactRoot, file.path);
      present.add(file.path);
      if (!fs.existsSync(filePath)) {
        problems.push(`Artifact file missing: ${file.path}`);
        continue;
      }
      const stats = fs.statSync(filePath);
      if (stats.size !== file.size) {
        problems.push(`Artifact file '${file.path}' size mismatch: manifest ${file.size}, bundle ${stats.size}.`);
      }
      const digest = fs.sha256File(filePath);
      if (digest !== file.sha256) {
        problems.push(
          `Artifact file '${file.path}' SHA-256 mismatch: manifest ${file.sha256}, bundle ${digest}; ` +
            "the stored artifact bytes differ from the snapshot.",
        );
      }
    }

    const walk = (directory) => {
      for (const name of fs.readdirSync(directory)) {
        const fullPath = join(directory, name);
        const stats = fs.statSync(fullPath);
        if (stats.isDirectory()) {
          walk(fullPath);
        } else {
          const relativePath = fullPath.slice(artifactRoot.length + 1).replaceAll("\\", "/");
          if (!listed.has(relativePath)) {
            problems.push(`Extra artifact file not covered by the manifest: ${relativePath}`);
          }
        }
      }
    };
    walk(artifactRoot);
  }

  // 4. Audit coverage sanity: chain head must be a digest; the member is already mandatory above.
  if (!isSha256(manifest.members.auditSchema?.chainHeadDigest ?? "")) {
    problems.push("Audit chain head digest is missing or malformed; audit coverage is mandatory (T1.5.5).");
  }

  return {
    verified: problems.length === 0,
    problems,
    manifestDigest: manifest.manifestDigest,
    reactivationGate: manifest.reactivationGate,
    auditChainHeadDigest: manifest.members.auditSchema?.chainHeadDigest ?? null,
  };
}

export function buildChecklist(verification) {
  const checklist = [
    "Restore the application database dump and the audit schema dump into a recovery instance (runbook §4).",
    "Restore the artifact snapshot to the artifact store root; verify the artifact service reports every file as published.",
    "Run GET /health/ready and GET /api/v1/system/schema on the recovery host and confirm every ready-tagged check is healthy.",
    `Confirm the restored audit chain: GET /api/v1/audit/verify must report verified=true (chain head at backup time: ${verification.auditChainHeadDigest ?? "n/a"}).`,
    "Confirm application read-only/maintenance mode is lifted only after the checks above pass; never allow plan creation/release in degraded mode (TPS-FR-188).",
    "Record the drill: operators, start/end time, issues and evidence links (runbook §6 drill template).",
  ];
  return checklist;
}

export function confirmSafeReactivation(manifest, operator, confirmedAt) {
  if (!operator || typeof operator !== "string") {
    fail("--confirm-safe-reactivation requires --operator <identity>.");
  }
  if (manifest.reactivationGate.state === "confirmed") {
    fail(
      `Reactivation gate is already confirmed by '${manifest.reactivationGate.confirmedBy}' at ` +
        `'${manifest.reactivationGate.confirmedAt}'; refusing to re-confirm.`,
    );
  }
  const confirmed = structuredClone(manifest);
  confirmed.reactivationGate = {
    state: "confirmed",
    confirmedBy: operator,
    confirmedAt,
  };
  confirmed.manifestDigest = manifestDigest(confirmed);
  return confirmed;
}

export function runCli(argv) {
  const values = {};
  for (let index = 0; index < argv.length; index++) {
    const arg = argv[index];
    if (!arg.startsWith("--")) {
      fail(`Unexpected positional argument '${arg}'.`);
    }
    const key = arg.slice(2);
    if (key === "confirm-safe-reactivation") {
      values.confirm = true;
      continue;
    }
    const value = argv[index + 1];
    if (value === undefined || value.startsWith("--")) {
      fail(`Option --${key} requires a value.`);
    }
    index++;
    values[key] = value;
  }

  if (values.manifest === undefined || values["bundle-dir"] === undefined) {
    fail("Missing required options --manifest <path> --bundle-dir <dir>.");
  }

  const manifest = loadManifest(values.manifest);
  const verification = verifyManifestObject(manifest, values["bundle-dir"]);

  const report = {
    manifest: values.manifest,
    bundleDir: values["bundle-dir"],
    verified: verification.verified,
    problems: verification.problems,
    manifestDigest: verification.manifestDigest ?? null,
    auditChainHeadDigest: verification.auditChainHeadDigest,
    reactivationGate: manifest.reactivationGate,
    checklist: buildChecklist(verification),
  };

  if (!verification.verified) {
    writeReport(report, values);
    process.stderr.write(
      `Restore verification FAILED with ${report.problems.length} problem(s); the reactivation gate ` +
        `remains '${manifest.reactivationGate.state}' and the bundle cannot be marked clinical-ready.\n` +
        report.problems.map((problem) => ` - ${problem}`).join("\n") +
        "\n",
    );
    process.exitCode = 1;
    return 1;
  }

  if (values.confirm) {
    const confirmedAt = values["confirmed-at"] ?? new Date().toISOString();
    if (Number.isNaN(Date.parse(confirmedAt))) {
      fail(`--confirmed-at must be an ISO-8601 timestamp, got '${confirmedAt}'.`);
    }
    // Review fix: never overwrite the pending manifest in place. The pending manifest is the
    // only record of the pre-reactivation digest (and therefore of what was verified before the
    // gate was opened), so confirmation writes a new file — default <manifest>.confirmed.json —
    // and refuses an explicit --output that targets the pending manifest path.
    const outputPath = values.output ?? `${values.manifest}.confirmed.json`;
    if (outputPath === values.manifest) {
      fail(
        "Refusing to overwrite the pending manifest in place; the pre-reactivation digest must stay on " +
          "record. Pass --output <path> to write the confirmed manifest to a new file (default: " +
          `${values.manifest}.confirmed.json).`,
      );
    }
    const confirmed = confirmSafeReactivation(manifest, values.operator, confirmedAt);
    writeJsonAtomically(outputPath, confirmed);
    report.reactivationGate = confirmed.reactivationGate;
    report.manifestDigest = confirmed.manifestDigest;
    writeReport(report, values);
    process.stdout.write(
      `Restore verification passed; safe-reactivation gate CONFIRMED by '${confirmed.reactivationGate.confirmedBy}' ` +
        `at '${confirmed.reactivationGate.confirmedAt}'. Manifest: ${outputPath} (digest ${confirmed.manifestDigest}).\n`,
    );
    return 0;
  }

  writeReport(report, values);
  process.stdout.write(
    `Restore verification passed; reactivation gate is '${report.reactivationGate.state}'. ` +
      "Run --confirm-safe-reactivation --operator <identity> after the checklist is completed to mark the restore clinical-ready.\n",
  );
  for (const step of report.checklist) {
    process.stdout.write(` - ${step}\n`);
  }
  return 0;
}

function writeReport(report, values) {
  if (values.report !== undefined) {
    // The verdict is written only when the verification pass has fully completed (atomic write).
    writeJsonAtomically(values.report, report);
  }
}

const isDirectRun =
  process.argv[1] && import.meta.url === new URL(`file://${process.argv[1]}`).href;
if (isDirectRun) {
  runCliAsMain(runCli, process.argv.slice(2));
}
