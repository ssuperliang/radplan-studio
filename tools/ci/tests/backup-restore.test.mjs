import assert from "node:assert/strict";
import { existsSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { spawnSync } from "node:child_process";
import { after, describe, it } from "node:test";
import {
  BACKUP_MANIFEST_SCHEMA_VERSION,
  canonicalJson,
  manifestDigest,
  sha256Text,
  validateBackupManifest,
} from "../../../deployment/operations/backup-manifest-contract.mjs";
import { buildBackupManifest } from "../../../deployment/operations/backup-bundle.mjs";
import {
  buildChecklist,
  confirmSafeReactivation,
  loadManifest,
  runCli as runVerifyCli,
  verifyManifestObject,
} from "../../../deployment/operations/verify-restore.mjs";
import { OperationsError, writeJsonAtomically } from "../../../deployment/operations/operations-io.mjs";

const repositoryRoot = join(import.meta.dirname, "..", "..", "..");

function makeTempRoot(prefix = "backup-test-") {
  return mkdtempSync(join(tmpdir(), prefix));
}

function sha256Of(content) {
  return sha256Text(content);
}

function writeMember(root, name, content) {
  const path = join(root, name);
  writeFileSync(path, content);
  return path;
}

/** Builds a full synthetic bundle: application dump, audit dump, artifact snapshot, config. */
function createBundleFixture(root, { auditDumpWithChainState = true } = {}) {
  const bundleDir = join(root, "bundle");
  const artifactDir = join(bundleDir, "artifact-store");
  mkdirSync(join(artifactDir, "ab"), { recursive: true });
  const databaseDump = writeMember(bundleDir, "database-dump.sql", "-- pg_dump output\nCREATE TABLE platform.dummy(id int);\n");
  // The audit dump carries the audit.audit_chain_state row (COPY format) so the manifest builder
  // can cross-check the declared chain head against the actual dump contents (review fix).
  const auditDumpWithState = [
    "-- pg_dump audit schema",
    "CREATE TABLE audit.audit_events(sequence bigint);",
    "",
    "COPY audit.audit_chain_state (id, head_digest, event_count, updated_at) FROM stdin;",
    `audit-chain\t${"a".repeat(64)}\t2\t2026-12-31 00:00:00+00`,
    "\\.",
    "",
  ].join("\n");
  const auditDump = writeMember(
    bundleDir,
    "audit-schema-dump.sql",
    auditDumpWithChainState ? auditDumpWithState : "-- pg_dump audit schema\nCREATE TABLE audit.audit_events(sequence bigint);\n",
  );
  const artifactA = writeMember(join(artifactDir, "ab"), "abcd1234", "artifact-bytes-a\n");
  const artifactB = writeMember(artifactDir, "ef010203", "artifact-bytes-b\n");
  const configuration = writeMember(bundleDir, "configuration.json", JSON.stringify({
    Secrets: { EncryptionMasterKeyReference: "file:secrets/encryption.key" },
    Persistence: { ConnectionStringReference: "file:secrets/db.url" },
  }, null, 2));

  const manifest = auditDumpWithChainState
    ? buildBackupManifest({
      bundleDir,
      databaseDumpPath: databaseDump,
      auditDumpPath: auditDump,
      auditChainHeadDigest: "a".repeat(64),
      artifactRootPath: artifactDir,
      configurationPath: configuration,
      sourceSystem: "radplan-site-primary",
      timestamp: "2026-12-31T00:00:00.000Z",
      description: "weekly drill bundle",
    })
    : undefined;

  return { bundleDir, artifactDir, databaseDump, auditDump, artifactA, artifactB, configuration, manifest };
}

describe("backup manifest contract (T1.5.5)", () => {
  it("canonical JSON and manifest digest follow the shared convention", () => {
    const value = { b: 2, a: { d: null, c: [1, 2] } };
    assert.equal(canonicalJson(value), '{"a":{"c":[1,2],"d":null},"b":2}');

    const manifest = { schemaVersion: 1, application: "radplan", manifestDigest: "x".repeat(64) };
    const digest = manifestDigest(manifest);
    const expected = sha256Text(canonicalJson({ schemaVersion: 1, application: "radplan" }));
    assert.equal(digest, expected);
    assert.equal(manifestDigest(manifest), manifestDigest(structuredClone(manifest)));
  });

  it("validator rejects schema violations and an audit-less bundle", () => {
    const problems = validateBackupManifest({ schemaVersion: 2 });
    assert.ok(problems.some((problem) => problem.includes("schemaVersion")));
    assert.ok(problems.some((problem) => problem.includes("members are required")));

    const auditLess = {
      schemaVersion: BACKUP_MANIFEST_SCHEMA_VERSION,
      application: "radplan",
      generatedAt: "2026-12-31T00:00:00.000Z",
      restorePoint: { timestamp: "2026-12-31T00:00:00.000Z", sourceSystem: "site" },
      members: {
        databaseDump: { path: "dump.sql", size: 1, sha256: "a".repeat(64) },
        artifactStore: { path: "artifacts", files: [{ path: "f", size: 1, sha256: "a".repeat(64) }] },
        configuration: { path: "config.json", size: 1, sha256: "a".repeat(64) },
      },
      reactivationGate: { state: "pending", confirmedBy: null, confirmedAt: null },
      manifestDigest: "a".repeat(64),
    };
    const auditProblems = validateBackupManifest(auditLess);
    assert.ok(auditProblems.some((problem) => problem.includes("'auditSchema' is missing")));

    // Confirmed gates require identity + timestamp; pending gates must not carry them.
    const confirmed = structuredClone(auditLess);
    confirmed.reactivationGate = { state: "confirmed", confirmedBy: null, confirmedAt: null };
    assert.ok(validateBackupManifest(confirmed).some((problem) => problem.includes("confirmedBy")));
    const pendingWithIdentity = structuredClone(auditLess);
    pendingWithIdentity.reactivationGate = { state: "pending", confirmedBy: "op", confirmedAt: "2026-12-31T00:00:00.000Z" };
    assert.ok(validateBackupManifest(pendingWithIdentity).some((problem) => problem.includes("must not carry")));
  });
});

describe("backup bundle builder (T1.5.5)", () => {
  it("builds a deterministic manifest over a synthetic bundle", () => {
    const root = makeTempRoot();
    const fixture = createBundleFixture(root);
    const again = buildBackupManifest({
      bundleDir: fixture.bundleDir,
      databaseDumpPath: fixture.databaseDump,
      auditDumpPath: fixture.auditDump,
      auditChainHeadDigest: "a".repeat(64),
      artifactRootPath: fixture.artifactDir,
      configurationPath: fixture.configuration,
      sourceSystem: "radplan-site-primary",
      timestamp: "2026-12-31T00:00:00.000Z",
      description: "weekly drill bundle",
    });

    assert.equal(again.manifestDigest, fixture.manifest.manifestDigest);
    assert.equal(fixture.manifest.schemaVersion, BACKUP_MANIFEST_SCHEMA_VERSION);
    assert.equal(fixture.manifest.reactivationGate.state, "pending");
    assert.equal(fixture.manifest.members.auditSchema.chainHeadDigest, "a".repeat(64));
    assert.equal(fixture.manifest.members.artifactStore.fileCount, 2);
    assert.equal(fixture.manifest.members.configuration.secretReferencesOnly, true);
    rmSync(root, { recursive: true, force: true });
  });

  it("fails closed on bad chain digest, secret-like configuration and secret-like description", () => {
    const root = makeTempRoot();
    const fixture = createBundleFixture(root);

    assert.throws(
      () =>
        buildBackupManifest({
          bundleDir: fixture.bundleDir,
          databaseDumpPath: fixture.databaseDump,
          auditDumpPath: fixture.auditDump,
          auditChainHeadDigest: "not-a-digest",
          artifactRootPath: fixture.artifactDir,
          configurationPath: fixture.configuration,
          sourceSystem: "site",
          timestamp: "2026-12-31T00:00:00.000Z",
        }),
      (error) => error instanceof OperationsError && /audit-chain-head/.test(error.message),
    );

    const secretConfig = writeMember(fixture.bundleDir, "secret-config.json", JSON.stringify({ DbPassword: "hunter2" }));
    assert.throws(
      () =>
        buildBackupManifest({
          bundleDir: fixture.bundleDir,
          databaseDumpPath: fixture.databaseDump,
          auditDumpPath: fixture.auditDump,
          auditChainHeadDigest: "a".repeat(64),
          artifactRootPath: fixture.artifactDir,
          configurationPath: secretConfig,
          sourceSystem: "site",
          timestamp: "2026-12-31T00:00:00.000Z",
        }),
      (error) => error instanceof OperationsError && /secret material/.test(error.message),
    );

    assert.throws(
      () =>
        buildBackupManifest({
          bundleDir: fixture.bundleDir,
          databaseDumpPath: fixture.databaseDump,
          auditDumpPath: fixture.auditDump,
          auditChainHeadDigest: "a".repeat(64),
          artifactRootPath: fixture.artifactDir,
          configurationPath: fixture.configuration,
          sourceSystem: "site",
          timestamp: "2026-12-31T00:00:00.000Z",
          description: "ops password rotation bundle",
        }),
      (error) => error instanceof OperationsError && /secret-like material/.test(error.message),
    );
    rmSync(root, { recursive: true, force: true });
  });
});

describe("audit chain head cross-check (T1.5.5 review fix)", () => {
  const buildOptions = (fixture, overrides = {}) => ({
    bundleDir: fixture.bundleDir,
    databaseDumpPath: fixture.databaseDump,
    auditDumpPath: fixture.auditDump,
    artifactRootPath: fixture.artifactDir,
    configurationPath: fixture.configuration,
    sourceSystem: "radplan-site-primary",
    timestamp: "2026-12-31T00:00:00.000Z",
    ...overrides,
  });

  it("derives the chain head digest from the audit dump when --audit-chain-head is omitted", () => {
    const root = makeTempRoot();
    const fixture = createBundleFixture(root);

    const manifest = buildBackupManifest(buildOptions(fixture));
    assert.equal(manifest.members.auditSchema.chainHeadDigest, "a".repeat(64));
    rmSync(root, { recursive: true, force: true });
  });

  it("cross-checks a declared chain head against the audit dump (INSERT format too)", () => {
    const root = makeTempRoot();
    const fixture = createBundleFixture(root);
    const dumpWithInsert = writeMember(fixture.bundleDir, "audit-dump-insert.sql", [
      "-- pg_dump audit schema (INSERT style)",
      "INSERT INTO audit.audit_chain_state (id, head_digest, event_count, updated_at) " +
        `VALUES ('audit-chain', '${"c".repeat(64)}', 7, '2026-12-31 00:00:00+00');`,
    ].join("\n"));

    // Declared head matches the dump head → manifest records it.
    const manifest = buildBackupManifest(buildOptions(fixture, {
      auditDumpPath: dumpWithInsert,
      auditChainHeadDigest: "c".repeat(64),
    }));
    assert.equal(manifest.members.auditSchema.chainHeadDigest, "c".repeat(64));
    rmSync(root, { recursive: true, force: true });
  });

  it("fails closed when the declared chain head does not match the audit dump", () => {
    const root = makeTempRoot();
    const fixture = createBundleFixture(root);

    assert.throws(
      () => buildBackupManifest(buildOptions(fixture, { auditChainHeadDigest: "b".repeat(64) })),
      (error) => error instanceof OperationsError && /does not match the chain head digest recorded in the/.test(error.message),
    );
    rmSync(root, { recursive: true, force: true });
  });

  it("fails closed when the audit dump carries no audit_chain_state row", () => {
    const root = makeTempRoot();
    const fixture = createBundleFixture(root, { auditDumpWithChainState: false });

    // Omitted flag: nothing to derive from.
    assert.throws(
      () => buildBackupManifest(buildOptions(fixture)),
      (error) => error instanceof OperationsError && /does not contain an audit\.audit_chain_state row/.test(error.message),
    );
    // Declared flag: cannot be cross-checked → refuses the self-report.
    assert.throws(
      () => buildBackupManifest(buildOptions(fixture, { auditChainHeadDigest: "a".repeat(64) })),
      (error) => error instanceof OperationsError && /does not contain an audit\.audit_chain_state row/.test(error.message),
    );
    rmSync(root, { recursive: true, force: true });
  });
});

describe("restore verification (T1.5.5)", () => {
  it("verifies a clean bundle and reports the checklist with a pending gate", () => {
    const root = makeTempRoot();
    const fixture = createBundleFixture(root);
    const verification = verifyManifestObject(fixture.manifest, fixture.bundleDir);

    assert.equal(verification.verified, true);
    assert.deepEqual(verification.problems, []);
    assert.equal(verification.auditChainHeadDigest, "a".repeat(64));
    const checklist = buildChecklist(verification);
    assert.ok(checklist.length >= 5);
    assert.ok(checklist.some((step) => step.includes("audit/verify")));
    assert.ok(checklist.some((step) => step.includes("TPS-FR-188")));
    rmSync(root, { recursive: true, force: true });
  });

  it("detects missing files, tampered bytes, size mismatches and extra artifact files", () => {
    const check = (mutate, expectedFragment) => {
      const root = makeTempRoot();
      const fixture = createBundleFixture(root);
      mutate(fixture);
      const result = verifyManifestObject(fixture.manifest, fixture.bundleDir);
      assert.equal(result.verified, false, `expected failure for '${expectedFragment}'`);
      assert.ok(
        result.problems.some((problem) => problem.includes(expectedFragment)),
        `missing '${expectedFragment}' in ${JSON.stringify(result.problems)}`,
      );
      rmSync(root, { recursive: true, force: true });
    };

    // Missing dump member.
    check((fixture) => rmSync(fixture.databaseDump), "'databaseDump' is missing");

    // Tampered dump with same byte length → SHA-256 mismatch without a size signal.
    check(
      (fixture) => writeFileSync(fixture.auditDump, "-- pg_dump audit schema\nCREATE TABLE audit.audit_events(sequence BIGINT);\n"),
      "'auditSchema' SHA-256 mismatch",
    );

    // Size mismatch on a member.
    check(
      (fixture) => writeFileSync(fixture.auditDump, "-- pg_dump audit schema\nCREATE TABLE audit.audit_events(sequence bigint);\n-- extra\n"),
      "'auditSchema' size mismatch",
    );

    // Tampered artifact bytes.
    check((fixture) => writeFileSync(fixture.artifactA, "forged bytes\n"), "Artifact file 'ab/abcd1234' SHA-256 mismatch");

    // Missing artifact file.
    check((fixture) => rmSync(fixture.artifactB), "Artifact file missing: ef010203");

    // Extra artifact file not covered by the manifest.
    check((fixture) => writeFileSync(join(fixture.artifactDir, "deadbeef"), "smuggled\n"), "Extra artifact file");

    // Forged manifest digest (manifest edited after build without re-digesting).
    check((fixture) => {
      fixture.manifest = { ...fixture.manifest, manifestDigest: "b".repeat(64) };
    }, "Manifest digest mismatch");

    // Missing artifact directory entirely.
    check((fixture) => rmSync(fixture.artifactDir, { recursive: true, force: true }), "directory is missing");
  });

  it("keeps the reactivation gate pending and records operator/timestamp on explicit confirmation", () => {
    const root = makeTempRoot();
    const fixture = createBundleFixture(root);
    const manifestPath = join(fixture.bundleDir, "backup-manifest.json");

    const verification = verifyManifestObject(fixture.manifest, fixture.bundleDir);
    assert.equal(verification.reactivationGate.state, "pending");

    // Confirming without an operator fails.
    assert.throws(
      () => confirmSafeReactivation(fixture.manifest, "", "2026-12-31T01:00:00.000Z"),
      (error) => error instanceof OperationsError && /operator/.test(error.message),
    );

    const confirmed = confirmSafeReactivation(fixture.manifest, "ops-dan", "2026-12-31T01:00:00.000Z");
    assert.equal(confirmed.reactivationGate.state, "confirmed");
    assert.equal(confirmed.reactivationGate.confirmedBy, "ops-dan");
    assert.equal(confirmed.reactivationGate.confirmedAt, "2026-12-31T01:00:00.000Z");
    assert.notEqual(confirmed.manifestDigest, fixture.manifest.manifestDigest);

    // Re-confirmation is refused (single recorded decision).
    assert.throws(
      () => confirmSafeReactivation(confirmed, "ops-dan", "2026-12-31T02:00:00.000Z"),
      (error) => error instanceof OperationsError && /already confirmed/.test(error.message),
    );

    // A tampered bundle cannot be confirmed through the CLI.
    writeFileSync(manifestPath, JSON.stringify(fixture.manifest, null, 2));
    writeFileSync(fixture.artifactA, "forged bytes\n");
    const cli = runVerifyCliForTest([
      "--manifest", manifestPath,
      "--bundle-dir", fixture.bundleDir,
      "--report", join(root, "report.json"),
    ]);
    assert.equal(cli, 1);
    rmSync(root, { recursive: true, force: true });
  });

  it("interrupted verification leaves no partial verdict file (atomic write)", () => {
    const root = makeTempRoot();
    const outputPath = join(root, "verdict.json");
    const payload = { verified: true };

    assert.throws(
      () =>
        writeJsonAtomically(outputPath, payload, {
          rename: () => {
            throw new Error("interrupted");
          },
          makeDirectory: (dir) => mkdirSync(dir, { recursive: true }),
          remove: (path) => {
            if (existsSync(path)) rmSync(path);
          },
        }),
      /interrupted/,
    );

    assert.equal(existsSync(outputPath), false);
    const staging = readdirSync(root).filter((name) => name.includes("staging"));
    assert.deepEqual(staging, []);
    rmSync(root, { recursive: true, force: true });
  });

  it("both CLIs run end-to-end over a synthetic bundle", () => {
    const root = makeTempRoot();
    const fixture = createBundleFixture(root);
    const manifestPath = join(fixture.bundleDir, "backup-manifest.json");

    // No --audit-chain-head: the builder derives (and records) the digest from the audit dump.
    const build = spawnSync("node", [
      join(repositoryRoot, "deployment", "operations", "backup-bundle.mjs"),
      "--bundle-dir", fixture.bundleDir,
      "--database-dump", fixture.databaseDump,
      "--audit-dump", fixture.auditDump,
      "--artifact-root", fixture.artifactDir,
      "--config", fixture.configuration,
      "--source-system", "radplan-site-primary",
      "--timestamp", "2026-12-31T00:00:00.000Z",
      "--output", manifestPath,
    ], { encoding: "utf8" });
    assert.equal(build.status, 0, build.stderr);
    assert.match(build.stdout, /manifestDigest=[0-9a-f]{64}/);
    assert.match(build.stdout, /reactivationGate=pending/);
    const pendingManifest = loadManifest(manifestPath);
    assert.equal(pendingManifest.members.auditSchema.chainHeadDigest, "a".repeat(64));

    const verify = spawnSync("node", [
      join(repositoryRoot, "deployment", "operations", "verify-restore.mjs"),
      "--manifest", manifestPath,
      "--bundle-dir", fixture.bundleDir,
      "--report", join(root, "verify-report.json"),
    ], { encoding: "utf8" });
    assert.equal(verify.status, 0, verify.stderr);
    assert.match(verify.stdout, /reactivation gate is 'pending'/);

    // A declared head that contradicts the audit dump fails the builder.
    const mismatch = spawnSync("node", [
      join(repositoryRoot, "deployment", "operations", "backup-bundle.mjs"),
      "--bundle-dir", fixture.bundleDir,
      "--database-dump", fixture.databaseDump,
      "--audit-dump", fixture.auditDump,
      "--audit-chain-head", "b".repeat(64),
      "--artifact-root", fixture.artifactDir,
      "--config", fixture.configuration,
      "--source-system", "radplan-site-primary",
      "--timestamp", "2026-12-31T00:00:00.000Z",
      "--output", join(root, "mismatch-manifest.json"),
    ], { encoding: "utf8" });
    assert.equal(mismatch.status, 1);
    assert.match(mismatch.stderr, /does not match the chain head digest recorded in the/);

    // Confirmation refuses to overwrite the pending manifest in place.
    const inPlace = spawnSync("node", [
      join(repositoryRoot, "deployment", "operations", "verify-restore.mjs"),
      "--manifest", manifestPath,
      "--bundle-dir", fixture.bundleDir,
      "--confirm-safe-reactivation",
      "--operator", "ops-dan",
      "--confirmed-at", "2026-12-31T01:00:00.000Z",
      "--output", manifestPath,
      "--report", join(root, "in-place-report.json"),
    ], { encoding: "utf8" });
    assert.equal(inPlace.status, 1);
    assert.match(inPlace.stderr, /Refusing to overwrite the pending manifest/);
    assert.equal(loadManifest(manifestPath).reactivationGate.state, "pending");

    // Default confirmation writes <manifest>.confirmed.json and preserves the pending manifest.
    const confirm = spawnSync("node", [
      join(repositoryRoot, "deployment", "operations", "verify-restore.mjs"),
      "--manifest", manifestPath,
      "--bundle-dir", fixture.bundleDir,
      "--confirm-safe-reactivation",
      "--operator", "ops-dan",
      "--confirmed-at", "2026-12-31T01:00:00.000Z",
      "--report", join(root, "confirm-report.json"),
    ], { encoding: "utf8" });
    assert.equal(confirm.status, 0, confirm.stderr);
    assert.match(confirm.stdout, /CONFIRMED by 'ops-dan'/);

    // The pending manifest is untouched (pre-reactivation digest preserved as evidence).
    const preservedManifest = loadManifest(manifestPath);
    assert.equal(preservedManifest.reactivationGate.state, "pending");
    assert.equal(preservedManifest.manifestDigest, pendingManifest.manifestDigest);

    const confirmedManifest = loadManifest(`${manifestPath}.confirmed.json`);
    assert.equal(confirmedManifest.reactivationGate.state, "confirmed");
    assert.equal(confirmedManifest.reactivationGate.confirmedBy, "ops-dan");
    assert.notEqual(confirmedManifest.manifestDigest, preservedManifest.manifestDigest);

    const report = JSON.parse(readFileSync(join(root, "confirm-report.json"), "utf8"));
    assert.equal(report.verified, true);
    rmSync(root, { recursive: true, force: true });
  });
});

function runVerifyCliForTest(argv) {
  let status = 0;
  const originalExitCode = process.exitCode;
  try {
    status = runVerifyCli(argv);
  } finally {
    process.exitCode = originalExitCode ?? 0;
  }
  return status;
}
