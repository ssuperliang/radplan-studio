#!/usr/bin/env node
// RadPlan backup bundle builder (T1.5.5). Builds a versioned, integrity-verifiable backup
// manifest over a PostgreSQL dump (application schema), the mandatory audit-schema dump, an
// artifact-store snapshot (per-file path/size/SHA-256) and a secret-free configuration snapshot,
// with a pending safe-reactivation gate. Real pg_dump/storage copies run on operations
// infrastructure with credentials injected there; this CLI never touches a database.

import { existsSync, statSync } from "node:fs";
import { relative } from "node:path";
import process from "node:process";
import {
  BACKUP_MANIFEST_SCHEMA_VERSION,
  BACKUP_TOOL_VERSION,
  SECRET_MATERIAL_PATTERN,
  containsSecretMaterial,
  extractAuditChainHeadDigest,
  listArtifactFiles,
  manifestDigest,
  sha256FileStreaming,
} from "./backup-manifest-contract.mjs";
import { fail, isSha256, readMemberFile, runCliAsMain, writeJsonAtomically } from "./operations-io.mjs";

export function buildBackupManifest(options) {
  const {
    bundleDir,
    databaseDumpPath,
    auditDumpPath,
    auditChainHeadDigest: declaredChainHeadDigest,
    artifactRootPath,
    configurationPath,
    sourceSystem,
    timestamp,
    description = "",
  } = options;

  // Review fix (T1.5.5): the chain head must come from the audit dump itself, not only from the
  // caller. The declared --audit-chain-head is cross-checked against the head digest parsed from
  // the dump's audit.audit_chain_state row; when the flag is omitted the head is derived from the
  // dump. A dump without a chain state row (e.g. schema-only export) cannot be cross-checked and
  // fails closed — re-export the audit schema WITH data (see the backup/restore runbook §2).
  const dumpChainHeadDigest = extractAuditChainHeadDigest(auditDumpPath);
  if (!dumpChainHeadDigest) {
    fail(
      "The audit dump does not contain an audit.audit_chain_state row, so the chain head cannot be " +
        "cross-checked. Re-export the audit schema with data (COPY or INSERT statements) and retry.",
    );
  }
  let auditChainHeadDigest;
  if (declaredChainHeadDigest === undefined || declaredChainHeadDigest === null) {
    auditChainHeadDigest = dumpChainHeadDigest;
  } else if (!isSha256(declaredChainHeadDigest)) {
    fail(`--audit-chain-head must be a lowercase hex SHA-256 digest, got '${declaredChainHeadDigest}'.`);
  } else if (declaredChainHeadDigest !== dumpChainHeadDigest) {
    fail(
      `--audit-chain-head '${declaredChainHeadDigest}' does not match the chain head digest recorded in the ` +
        `audit dump '${dumpChainHeadDigest}'. The declared restore point and the audit dump are inconsistent; ` +
        "re-create the audit dump at the same restore point (runbook §2) before building the manifest.",
    );
  } else {
    // Declared and cross-checked against the dump: record the verified digest.
    auditChainHeadDigest = declaredChainHeadDigest;
  }

  if (!sourceSystem || typeof sourceSystem !== "string") {
    fail("--source-system is required (non-identifying system label, e.g. 'radplan-site-primary').");
  }
  if (SECRET_MATERIAL_PATTERN.test(description ?? "")) {
    fail("Backup description must not contain secret-like material.");
  }

  // Members must be bundle-relative; the CLI copies nothing — operators stage the files into the
  // bundle directory first, and this tool records their digests.
  const dumpMember = recordMember(bundleDir, databaseDumpPath, "databaseDump");
  const auditMember = recordMember(bundleDir, auditDumpPath, "auditSchema");
  auditMember.chainHeadDigest = auditChainHeadDigest;

  if (!existsSync(artifactRootPath)) {
    fail(`Artifact snapshot root does not exist: ${artifactRootPath}`);
  }
  if (!statSync(artifactRootPath).isDirectory()) {
    fail(`Artifact snapshot root is not a directory: ${artifactRootPath}`);
  }
  const artifactFiles = listArtifactFiles(artifactRootPath);
  if (artifactFiles.length === 0) {
    fail("Artifact snapshot is empty; a clinical backup must cover the artifact store.");
  }

  const configText = readMemberFile(configurationPath, "configuration snapshot");
  if (containsSecretMaterial(configText)) {
    fail(
      "Configuration snapshot appears to contain secret material (password/secret/token-like keys); " +
        "configuration snapshots must carry secret REFERENCES only. Remove the values and re-run.",
    );
  }

  const manifest = {
    schemaVersion: BACKUP_MANIFEST_SCHEMA_VERSION,
    application: "radplan",
    generatedAt: timestamp,
    toolVersions: { backupBundle: BACKUP_TOOL_VERSION, node: process.version },
    restorePoint: {
      timestamp,
      sourceSystem,
      description,
    },
    members: {
      databaseDump: dumpMember,
      auditSchema: auditMember,
      artifactStore: {
        path: relative(bundleDir, artifactRootPath).replaceAll("\\", "/"),
        files: artifactFiles,
        fileCount: artifactFiles.length,
      },
      configuration: {
        path: relative(bundleDir, configurationPath).replaceAll("\\", "/"),
        size: statSync(configurationPath).size,
        sha256: sha256FileStreaming(configurationPath),
        secretReferencesOnly: true,
      },
    },
    reactivationGate: {
      state: "pending",
      confirmedBy: null,
      confirmedAt: null,
    },
  };
  manifest.manifestDigest = manifestDigest(manifest);
  return manifest;
}

function recordMember(bundleDir, memberPath, name) {
  if (!existsSync(memberPath)) {
    fail(`${name} file does not exist: ${memberPath}`);
  }
  const stats = statSync(memberPath);
  if (!stats.isFile()) {
    fail(`${name} member must be a regular file: ${memberPath}`);
  }
  const relativePath = relative(bundleDir, memberPath).replaceAll("\\", "/");
  if (relativePath.startsWith("..") || relativePath.startsWith("/")) {
    fail(`${name} member must live inside the bundle directory (bundle-relative path).`);
  }
  return {
    path: relativePath,
    size: stats.size,
    sha256: sha256FileStreaming(memberPath),
  };
}

export function runCli(argv) {
  const parsed = parseCli(argv);
  const timestamp = parsed.timestamp ?? new Date().toISOString();
  if (Number.isNaN(Date.parse(timestamp))) {
    fail(`--timestamp must be an ISO-8601 timestamp, got '${timestamp}'.`);
  }

  const manifest = buildBackupManifest({
    bundleDir: parsed.bundleDir,
    databaseDumpPath: parsed.databaseDump,
    auditDumpPath: parsed.auditDump,
    auditChainHeadDigest: parsed.auditChainHead,
    artifactRootPath: parsed.artifactRoot,
    configurationPath: parsed.config,
    sourceSystem: parsed.sourceSystem,
    timestamp,
    description: parsed.description,
  });

  writeJsonAtomically(parsed.output, manifest);
  process.stdout.write(
    `${parsed.output}\nmanifestDigest=${manifest.manifestDigest}\n` +
      `artifactFiles=${manifest.members.artifactStore.fileCount}\nreactivationGate=pending\n`,
  );
  return 0;
}

function parseCli(argv) {
  const values = {};
  const required = ["bundleDir", "databaseDump", "auditDump", "artifactRoot", "config", "sourceSystem", "output"];
  for (let index = 0; index < argv.length; index++) {
    const arg = argv[index];
    if (!arg.startsWith("--")) {
      fail(`Unexpected positional argument '${arg}'.`);
    }
    const key = arg.slice(2);
    const value = argv[index + 1];
    if (value === undefined || value.startsWith("--")) {
      fail(`Option --${key} requires a value.`);
    }
    index++;
    values[key] = value;
  }

  const mapping = {
    "bundle-dir": "bundleDir",
    "database-dump": "databaseDump",
    "audit-dump": "auditDump",
    "audit-chain-head": "auditChainHead",
    "artifact-root": "artifactRoot",
    config: "config",
    "source-system": "sourceSystem",
    timestamp: "timestamp",
    description: "description",
    output: "output",
  };
  const parsed = {};
  for (const [key, value] of Object.entries(values)) {
    const mapped = mapping[key];
    if (mapped === undefined) {
      fail(`Unknown option --${key}.`);
    }
    parsed[mapped] = value;
  }
  for (const flag of required) {
    if (parsed[flag] === undefined) {
      fail(`Missing required option --${flag.replace(/([A-Z])/g, (c) => `-${c.toLowerCase()}`)}.`);
    }
  }
  return parsed;
}

const isDirectRun =
  process.argv[1] && import.meta.url === new URL(`file://${process.argv[1]}`).href;
if (isDirectRun) {
  runCliAsMain(runCli, process.argv.slice(2));
}
