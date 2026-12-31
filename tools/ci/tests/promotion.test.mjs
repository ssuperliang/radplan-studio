import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import {
  cpSync,
  existsSync,
  mkdirSync,
  mkdtempSync,
  readdirSync,
  readFileSync,
  rmSync,
  writeFileSync,
} from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";
import { createBuildMetadata } from "../build-metadata.mjs";
import { buildDatasetReferences } from "../datasets.mjs";
import { GATE_CATALOG } from "../gates.mjs";
import { canonicalJson, generateReleaseKeyPair } from "../../../apps/desktop/updater/manifest-signing.mjs";
import { assembleRelease } from "../../../deployment/release/assemble-release.mjs";
import { buildSbomBundle, writeSbomBundle } from "../../../deployment/release/generate-sbom.mjs";
import {
  PROMOTION_RECORD_FILE,
  PROMOTION_SCHEMA_VERSION,
  allowedNextStates,
  initializePromotion,
  loadLedger,
  transitionActivate,
  transitionApprove,
  transitionReject,
  transitionRollback,
  transitionSiteQualify,
  transitionVerify,
  validateLedger,
  writeFileAtomically,
} from "../../../deployment/release/promote.mjs";

const repositoryRoot = fileURLToPath(new URL("../../../", import.meta.url));
const promoteScript = join(repositoryRoot, "deployment/release/promote.mjs");
const FIXED_TIME = "2026-12-31T00:00:00.000Z";

const pnpmLockFixture = `lockfileVersion: '9.0'

importers:
  .:
    dependencies:
      react:
        specifier: ^19.0.0
        version: 19.2.0

packages:
  'react@19.2.0':
    resolution: {integrity: sha512-AAAA}

  '@scope/pkg@1.2.3':
    resolution: {integrity: sha512-AAAA}
`;

const nugetListFixture = {
  version: 1,
  projects: [
    {
      path: "/secret/workspace/src/Lib/Lib.csproj",
      frameworks: [
        {
          framework: "net10.0",
          topLevelPackages: [{ id: "Example.Package", requestedVersion: "1.2.3", resolvedVersion: "1.2.3" }],
          transitivePackages: [{ id: "Transitive.Package", resolvedVersion: "4.5.6" }],
        },
        {
          framework: "net9.0",
          topLevelPackages: [{ id: "Example.Package", requestedVersion: "1.2.3", resolvedVersion: "1.2.3" }],
        },
      ],
    },
  ],
};

function ts(minute) {
  return new Date(Date.UTC(2026, 11, 31, 0, minute, 0)).toISOString();
}

function sha256Text(value) {
  return createHash("sha256").update(value).digest("hex");
}

function sha256Bytes(value) {
  return createHash("sha256").update(value).digest("hex");
}

function makeGateSummary() {
  const gates = GATE_CATALOG.map((gate) => {
    if (!gate.available) {
      return {
        id: gate.id,
        suite: gate.suite,
        description: gate.description,
        selected: false,
        status: "not_available",
        reason: gate.reason,
      };
    }
    if (gate.derived) {
      return {
        id: gate.id,
        suite: gate.suite,
        description: gate.description,
        selected: true,
        status: "passed",
        details: { skippedTests: 0, enforced: true, evaluatedTestGates: [] },
      };
    }
    return {
      id: gate.id,
      suite: gate.suite,
      description: gate.description,
      selected: true,
      status: "passed",
      command: "fixture",
    };
  });
  return {
    schemaVersion: 1,
    application: "RadPlan Studio",
    generatedAt: FIXED_TIME,
    inputs: [{ path: "tests/test-impact-map.json", present: true, size: 10, sha256: "b".repeat(64) }],
    selection: { mode: "all", reason: "fixture" },
    overall: "passed",
    failureReasons: [],
    gates,
  };
}

async function prepareRelease({ signed = true, version = "0.1.0" } = {}) {
  const root = mkdtempSync(join(tmpdir(), "radplan-promotion-"));
  const keysDirectory = join(root, "keys");
  mkdirSync(keysDirectory, { recursive: true });
  const pair = generateReleaseKeyPair();
  const publicKeyId = "test-release";
  writeFileSync(
    join(keysDirectory, `${publicKeyId}.pub`),
    pair.publicKey.export({ type: "spki", format: "pem" }),
  );
  const privateKeyPem = pair.privateKey.export({ type: "pkcs8", format: "pem" });

  writeFileSync(join(root, "global.json"), '{"sdk":{"version":"10.0.100"}}\n');
  writeFileSync(join(root, "pnpm-lock.yaml"), pnpmLockFixture);
  mkdirSync(join(root, "inputs/web-dist/assets"), { recursive: true });
  writeFileSync(join(root, "inputs/server.bin"), "server-binary-fixture\n");
  writeFileSync(join(root, "inputs/web-dist/index.html"), "<!doctype html><html></html>\n");
  writeFileSync(join(root, "inputs/web-dist/assets/app.js"), "console.log('radplan');\n");

  const metadata = await createBuildMetadata({
    root,
    commit: "abcdef1234567",
    ref: "refs/tags/v0.1.0",
    tag: "v0.1.0",
    version,
    workflow: "Release candidate",
    runId: "42",
    runAttempt: 1,
    generatedAt: FIXED_TIME,
    toolchain: { dotnet: "10.0.405", node: "v22.0.0", pnpm: "12.16.1" },
    artifacts: [
      { name: "server-publish", kind: "server", path: "inputs/server.bin" },
      { name: "web-dist", kind: "web", path: "inputs/web-dist" },
    ],
    jobs: [
      { name: "gates", status: "executed" },
      { name: "container", status: "executed" },
    ],
  });
  const buildMetadataPath = join(root, "inputs/build-metadata.json");
  writeFileSync(buildMetadataPath, `${JSON.stringify(metadata, null, 2)}\n`);
  const gateSummaryPath = join(root, "inputs/gate-summary.json");
  writeFileSync(gateSummaryPath, `${JSON.stringify(makeGateSummary(), null, 2)}\n`);
  const datasetReferencesPath = join(root, "inputs/dataset-references.json");
  writeFileSync(
    datasetReferencesPath,
    `${JSON.stringify(buildDatasetReferences({ root: repositoryRoot, generatedAt: FIXED_TIME }), null, 2)}\n`,
  );
  const containerEvidence = {
    schemaVersion: 1,
    version,
    commit: "abcdef1234567",
    builtAt: FIXED_TIME,
    image: { reference: `radplan-server:${version}`, digest: `sha256:${"a".repeat(64)}` },
    baseImage: { reference: "mcr.microsoft.com/dotnet/aspnet:10.0", digest: `sha256:${"9".repeat(64)}` },
    smokeTest: { status: "passed", endpoint: "/health/live" },
    workflow: { runId: "42", runAttempt: 1 },
  };
  const containerEvidencePath = join(root, "inputs/container-evidence.json");
  writeFileSync(containerEvidencePath, `${JSON.stringify(containerEvidence, null, 2)}\n`);
  const sbomDir = join(root, "inputs/sbom");
  writeSbomBundle(
    sbomDir,
    buildSbomBundle({
      version,
      generatedAt: FIXED_TIME,
      pnpmLockContent: pnpmLockFixture,
      nugetPackageList: nugetListFixture,
      containerEvidence,
    }),
  );

  const releaseDirectory = join(root, "release");
  await assembleRelease({
    outputDirectory: releaseDirectory,
    version,
    buildMetadataPath,
    gateSummaryPath,
    datasetReferencesPath,
    sbomDirectory: sbomDir,
    containerEvidencePath,
    artifacts: [
      { kind: "server", name: "server-publish", sourcePath: join(root, "inputs/server.bin") },
      { kind: "web", name: "web-dist", sourcePath: join(root, "inputs/web-dist") },
    ],
    generatedAt: FIXED_TIME,
    builderIdentity: "test-builder",
    env: {},
    ...(signed ? { signingKey: privateKeyPem, publicKeyId } : {}),
  });

  return {
    root,
    version,
    keysDirectory,
    publicKeyId,
    releaseDirectory,
    manifestSha256: sha256Bytes(readFileSync(join(releaseDirectory, "release-manifest.json"))),
    cleanup: () => rmSync(root, { recursive: true, force: true }),
  };
}

function rehashLedger(ledger, { reindex = false, preservePreviousLinks = false } = {}) {
  const clone = structuredClone(ledger);
  let previous = null;
  for (const [index, record] of clone.history.entries()) {
    if (reindex) {
      record.sequence = index + 1;
      record.fromState = previous === null ? null : clone.history[index - 1].stage;
    }
    if (!preservePreviousLinks) record.previousRecordSha256 = previous;
    const { recordSha256: _ignored, ...payload } = record;
    record.recordSha256 = sha256Text(canonicalJson(payload));
    previous = record.recordSha256;
  }
  const { ledgerSha256: _ignored, ...payload } = clone;
  clone.ledgerSha256 = sha256Text(canonicalJson(payload));
  return clone;
}

async function flowToActivated(fixture, stateDirectory, startMinute = 0) {
  await initializePromotion({
    releaseDirectory: fixture.releaseDirectory,
    stateDirectory,
    actor: "builder-1",
    reference: "release-bundle-v0.1.0",
    timestamp: ts(startMinute),
  });
  await transitionVerify({
    releaseDirectory: fixture.releaseDirectory,
    stateDirectory,
    actor: "verifier-1",
    trustedKeysDirectory: fixture.keysDirectory,
    timestamp: ts(startMinute + 1),
  });
  transitionApprove({
    stateDirectory,
    actor: "approver-1",
    evidenceReference: "cab-approval-2026-001",
    timestamp: ts(startMinute + 2),
  });
  transitionSiteQualify({
    stateDirectory,
    actor: "site-qualifier-1",
    siteId: "site-a",
    evidenceReference: "site-qualification-report",
    timestamp: ts(startMinute + 3),
  });
  return transitionActivate({
    releaseDirectory: fixture.releaseDirectory,
    stateDirectory,
    actor: "operator-1",
    trustedKeysDirectory: fixture.keysDirectory,
    timestamp: ts(startMinute + 4),
  });
}

test("promotion happy path records hash-chained transitions through activation and rollback", async () => {
  const fixture = await prepareRelease();
  try {
    const stateDirectory = join(fixture.root, "state");
    const ledger = await flowToActivated(fixture, stateDirectory);

    assert.equal(ledger.currentState, "activated");
    assert.equal(ledger.promotionId, `prom-${fixture.manifestSha256.slice(0, 16)}`);
    assert.deepEqual(ledger.release, {
      version: "0.1.0",
      manifestSha256: fixture.manifestSha256,
      signatureState: "signed",
      releaseReady: true,
    });
    assert.deepEqual(
      ledger.history.map((record) => record.stage),
      ["candidate", "verified", "approved", "site_qualified", "activated"],
    );
    assert.deepEqual(
      ledger.history.map((record) => record.sequence),
      [1, 2, 3, 4, 5],
    );
    assert.deepEqual(
      ledger.history.map((record) => record.fromState),
      [null, "candidate", "verified", "approved", "site_qualified"],
    );
    assert.deepEqual(
      ledger.history.map((record) => [record.actor.identity, record.actor.role]),
      [
        ["builder-1", "builder"],
        ["verifier-1", "verifier"],
        ["approver-1", "approver"],
        ["site-qualifier-1", "site_qualifier"],
        ["operator-1", "operator"],
      ],
    );
    assert.deepEqual(
      ledger.history.map((record) => record.evidence),
      [
        { type: "release-bundle", reference: "release-bundle-v0.1.0" },
        {
          type: "verification-report",
          reference: "verify-release",
          verified: true,
          releaseReady: true,
          signatureState: "signed",
        },
        { type: "approval", reference: "cab-approval-2026-001" },
        { type: "site-qualification", siteId: "site-a", reference: "site-qualification-report" },
        {
          type: "activation",
          reference: "operator-activation",
          verified: true,
          releaseReady: true,
          signatureState: "signed",
        },
      ],
    );
    for (const record of ledger.history) {
      assert.equal(record.manifestSha256, fixture.manifestSha256);
    }
    for (const [index, record] of ledger.history.entries()) {
      assert.equal(record.previousRecordSha256, index === 0 ? null : ledger.history[index - 1].recordSha256);
      const { recordSha256, ...payload } = record;
      assert.equal(recordSha256, sha256Text(canonicalJson(payload)), `independent digest mismatch at ${index}`);
    }
    const { ledgerSha256, ...ledgerPayload } = ledger;
    assert.equal(ledgerSha256, sha256Text(canonicalJson(ledgerPayload)));
    assert.deepEqual(
      ledger.history.map((record) => Date.parse(record.timestamp)),
      [...ledger.history.map((record) => Date.parse(record.timestamp))].sort((a, b) => a - b),
    );

    assert.deepEqual(loadLedger(stateDirectory), ledger);
    assert.deepEqual(allowedNextStates("activated"), ["rolled_back"]);

    const rolledBack = transitionRollback({
      stateDirectory,
      actor: "operator-2",
      reason: "post-activation regression detected",
      previousKnownGood: "0.0.9",
      timestamp: ts(5),
    });
    assert.equal(rolledBack.currentState, "rolled_back");
    assert.deepEqual(rolledBack.history.at(-1).evidence, {
      type: "rollback",
      reason: "post-activation regression detected",
      reference: "0.0.9",
      previousKnownGood: "0.0.9",
    });
    assert.deepEqual(allowedNextStates("rolled_back"), []);
    assert.deepEqual(loadLedger(stateDirectory), rolledBack);
    const { ledgerSha256: rolledBackLedgerSha256, ...rolledBackPayload } = rolledBack;
    assert.equal(rolledBackLedgerSha256, sha256Text(canonicalJson(rolledBackPayload)));
  } finally {
    fixture.cleanup();
  }
});

test("promotion rejects skipped stages, missing evidence and invalid sites without mutating state", async () => {
  const fixture = await prepareRelease();
  try {
    const stateDirectory = join(fixture.root, "state");
    await initializePromotion({
      releaseDirectory: fixture.releaseDirectory,
      stateDirectory,
      actor: "builder-1",
      reference: "release-bundle-v0.1.0",
      timestamp: ts(0),
    });
    const recordPath = join(stateDirectory, PROMOTION_RECORD_FILE);
    let snapshot = readFileSync(recordPath);
    const assertStateUnchanged = () => {
      assert.equal(readFileSync(recordPath, "utf8"), snapshot.toString("utf8"));
      assert.deepEqual(
        readdirSync(stateDirectory).filter((entry) => entry.includes(".tmp")),
        [],
      );
      assert.equal(loadLedger(stateDirectory).currentState, JSON.parse(snapshot.toString("utf8")).currentState);
    };

    assert.throws(
      () => transitionApprove({ stateDirectory, actor: "approver-1", evidenceReference: "cab-approval-001", timestamp: ts(1) }),
      /current state is 'candidate'; allowed next states: verified, rejected.*Precondition failed: stage 'verified' must be reached before 'approve'/,
    );
    assertStateUnchanged();
    assert.throws(
      () => transitionSiteQualify({ stateDirectory, actor: "site-qualifier-1", siteId: "site-a", evidenceReference: "report", timestamp: ts(1) }),
      /current state is 'candidate'.*Precondition failed: stage 'approved' must be reached before 'site-qualify'/,
    );
    assertStateUnchanged();
    await assert.rejects(
      () =>
        transitionActivate({
          releaseDirectory: fixture.releaseDirectory,
          stateDirectory,
          actor: "operator-1",
          trustedKeysDirectory: fixture.keysDirectory,
          timestamp: ts(1),
        }),
      /current state is 'candidate'.*Precondition failed: stage 'site_qualified' must be reached before 'activate'/,
    );
    assertStateUnchanged();

    await transitionVerify({
      releaseDirectory: fixture.releaseDirectory,
      stateDirectory,
      actor: "verifier-1",
      trustedKeysDirectory: fixture.keysDirectory,
      timestamp: ts(1),
    });
    snapshot = readFileSync(recordPath);
    assert.throws(
      () => transitionApprove({ stateDirectory, actor: "approver-1", timestamp: ts(2) }),
      /Transition 'approve' rejected: an approval evidence reference is required/,
    );
    assertStateUnchanged();
    assert.throws(
      () => transitionApprove({ stateDirectory, actor: "approver-1", evidenceReference: "   ", timestamp: ts(2) }),
      /an approval evidence reference is required/,
    );
    assertStateUnchanged();
    await assert.rejects(
      () =>
        transitionVerify({
          releaseDirectory: fixture.releaseDirectory,
          stateDirectory,
          actor: "verifier-2",
          trustedKeysDirectory: fixture.keysDirectory,
          timestamp: ts(2),
        }),
      /current state is 'verified'; allowed next states: approved, rejected/,
    );
    assertStateUnchanged();

    transitionApprove({
      stateDirectory,
      actor: "approver-1",
      evidenceReference: "cab-approval-2026-001",
      timestamp: ts(2),
    });
    snapshot = readFileSync(recordPath);
    assert.throws(
      () => transitionSiteQualify({ stateDirectory, actor: "site-qualifier-1", siteId: "Site_A", evidenceReference: "report", timestamp: ts(3) }),
      /site-qualify.*lowercase site identifier is required/,
    );
    assert.throws(
      () => transitionSiteQualify({ stateDirectory, actor: "site-qualifier-1", siteId: "site-a", timestamp: ts(3) }),
      /site qualification evidence reference is required/,
    );
    assertStateUnchanged();
    assert.throws(
      () => transitionSiteQualify({ stateDirectory, actor: "site-qualifier-1", siteId: "site-a", evidenceReference: "report", timestamp: ts(-5) }),
      /precedes the previous transition/,
    );
    assertStateUnchanged();

    transitionSiteQualify({
      stateDirectory,
      actor: "site-qualifier-1",
      siteId: "site-a",
      evidenceReference: "site-qualification-report",
      timestamp: ts(3),
    });
    await transitionActivate({
      releaseDirectory: fixture.releaseDirectory,
      stateDirectory,
      actor: "operator-1",
      trustedKeysDirectory: fixture.keysDirectory,
      timestamp: ts(4),
    });
    assert.equal(loadLedger(stateDirectory).currentState, "activated");
    assert.deepEqual(readdirSync(stateDirectory).filter((entry) => entry.includes(".tmp")), []);
  } finally {
    fixture.cleanup();
  }
});

test("promotion enforces role restrictions and separation of duties at every stage", async () => {
  const fixture = await prepareRelease();
  try {
    const stateDirectory = join(fixture.root, "state-separation");
    await initializePromotion({
      releaseDirectory: fixture.releaseDirectory,
      stateDirectory,
      actor: "builder-1",
      reference: "release-bundle-v0.1.0",
      timestamp: ts(0),
    });

    await assert.rejects(
      () =>
        transitionVerify({
          releaseDirectory: fixture.releaseDirectory,
          stateDirectory,
          actor: "builder-1",
          trustedKeysDirectory: fixture.keysDirectory,
          timestamp: ts(1),
        }),
      /identity 'builder-1' must differ from builder 'builder-1'/,
    );
    await assert.rejects(
      () =>
        transitionVerify({
          releaseDirectory: fixture.releaseDirectory,
          stateDirectory,
          actor: "   ",
          trustedKeysDirectory: fixture.keysDirectory,
          timestamp: ts(1),
        }),
      /Actor identity is required/,
    );

    await transitionVerify({
      releaseDirectory: fixture.releaseDirectory,
      stateDirectory,
      actor: "verifier-1",
      trustedKeysDirectory: fixture.keysDirectory,
      timestamp: ts(1),
    });

    for (const identity of ["builder-1", "verifier-1"]) {
      assert.throws(
        () => transitionApprove({ stateDirectory, actor: identity, evidenceReference: "approval", timestamp: ts(2) }),
        new RegExp(`identity '${identity}' must differ from (builder|verifier) '${identity}'`),
      );
    }
    assert.throws(
      () => transitionApprove({ stateDirectory, actor: "", evidenceReference: "approval", timestamp: ts(2) }),
      /Actor identity is required/,
    );
    transitionApprove({
      stateDirectory,
      actor: "approver-1",
      evidenceReference: "cab-approval-2026-001",
      timestamp: ts(2),
    });

    for (const identity of ["builder-1", "verifier-1", "approver-1"]) {
      assert.throws(
        () =>
          transitionSiteQualify({
            stateDirectory,
            actor: identity,
            siteId: "site-a",
            evidenceReference: "report",
            timestamp: ts(3),
          }),
        new RegExp(`identity '${identity}' must differ from (builder|verifier|approver) '${identity}'`),
      );
    }
    transitionSiteQualify({
      stateDirectory,
      actor: "site-qualifier-1",
      siteId: "site-a",
      evidenceReference: "site-qualification-report",
      timestamp: ts(3),
    });

    for (const identity of ["builder-1", "verifier-1", "approver-1", "site-qualifier-1"]) {
      await assert.rejects(
        () =>
          transitionActivate({
            releaseDirectory: fixture.releaseDirectory,
            stateDirectory,
            actor: identity,
            trustedKeysDirectory: fixture.keysDirectory,
            timestamp: ts(4),
          }),
        new RegExp(`identity '${identity}' must differ from (builder|verifier|approver|site qualifier) '${identity}'`),
      );
    }
    await transitionActivate({
      releaseDirectory: fixture.releaseDirectory,
      stateDirectory,
      actor: "operator-1",
      trustedKeysDirectory: fixture.keysDirectory,
      timestamp: ts(4),
    });

    for (const identity of ["builder-1", "verifier-1", "approver-1", "site-qualifier-1"]) {
      assert.throws(
        () => transitionRollback({ stateDirectory, actor: identity, reason: "rollback", timestamp: ts(5) }),
        new RegExp(`identity '${identity}' must differ from`),
      );
    }
    transitionRollback({
      stateDirectory,
      actor: "operator-2",
      reason: "rollback after regression",
      previousKnownGood: null,
      timestamp: ts(5),
    });
    assert.equal(loadLedger(stateDirectory).history.at(-1).evidence.previousKnownGood, null);

    // Structural validation re-enforces separation/roles even when digests are recomputed consistently.
    const ledger = loadLedger(stateDirectory);
    const tampered = structuredClone(ledger);
    tampered.history[2].actor.identity = "builder-1";
    const rehashed = rehashLedger(tampered);
    assert.throws(() => validateLedger(rehashed), /separation of duties/);

    const wrongRole = structuredClone(ledger);
    wrongRole.history[2].actor.role = "builder";
    assert.throws(() => validateLedger(rehashLedger(wrongRole)), /actor\.role 'builder' is not allowed for stage approved/);

    const verifiedRole = structuredClone(ledger);
    verifiedRole.history[1].actor.role = "approver";
    assert.throws(
      () => validateLedger(rehashLedger(verifiedRole)),
      /actor\.role 'approver' is not allowed for stage verified/,
    );
  } finally {
    fixture.cleanup();
  }
});

test("unsigned and tampered candidates cannot be verified, activated or replayed under another record", async () => {
  const unsigned = await prepareRelease({ signed: false });
  try {
    const stateDirectory = join(unsigned.root, "state-unsigned");
    const ledger = await initializePromotion({
      releaseDirectory: unsigned.releaseDirectory,
      stateDirectory,
      actor: "builder-1",
      reference: "unsigned-bundle",
      timestamp: ts(0),
    });
    assert.equal(ledger.release.signatureState, "unsigned");
    assert.equal(ledger.release.releaseReady, false);
    await assert.rejects(
      () =>
        transitionVerify({
          releaseDirectory: unsigned.releaseDirectory,
          stateDirectory,
          actor: "verifier-1",
          trustedKeysDirectory: unsigned.keysDirectory,
          timestamp: ts(1),
        }),
      /unsigned or non-release-ready candidate cannot pass verification/,
    );
    assert.equal(loadLedger(stateDirectory).currentState, "candidate");

    // A rehashed ledger claiming a verified stage for an unsigned release is structurally invalid.
    const forged = rehashLedger(ledger);
    forged.history.push({
      sequence: 2,
      stage: "verified",
      fromState: "candidate",
      actor: { identity: "verifier-1", role: "verifier" },
      timestamp: ts(1),
      manifestSha256: unsigned.manifestSha256,
      evidence: {
        type: "verification-report",
        reference: "verify-release",
        verified: true,
        releaseReady: true,
        signatureState: "signed",
      },
      previousRecordSha256: forged.history[0].recordSha256,
      recordSha256: "0".repeat(64),
    });
    forged.currentState = "verified";
    assert.throws(
      () => validateLedger(rehashLedger(forged)),
      /release\.signatureState must be 'signed' and releaseReady true once a verified\/activated stage is recorded/,
    );
  } finally {
    unsigned.cleanup();
  }

  const signed = await prepareRelease();
  try {
    const tamperedCopy = join(signed.root, "release-tampered");
    cpSync(signed.releaseDirectory, tamperedCopy, { recursive: true });
    writeFileSync(join(tamperedCopy, "artifacts/server-publish"), "forged server artifact\n");
    const stateDirectory = join(signed.root, "state-tampered");
    await initializePromotion({
      releaseDirectory: tamperedCopy,
      stateDirectory,
      actor: "builder-1",
      reference: "tampered-bundle",
      timestamp: ts(0),
    });
    await assert.rejects(
      () =>
        transitionVerify({
          releaseDirectory: tamperedCopy,
          stateDirectory,
          actor: "verifier-1",
          trustedKeysDirectory: signed.keysDirectory,
          timestamp: ts(1),
        }),
      /release verification failed.*SHA-256 mismatch/,
    );
    assert.equal(loadLedger(stateDirectory).currentState, "candidate");
  } finally {
    signed.cleanup();
  }

  const tamperAfterVerify = await prepareRelease();
  try {
    const stateDirectory = join(tamperAfterVerify.root, "state-after-verify");
    await initializePromotion({
      releaseDirectory: tamperAfterVerify.releaseDirectory,
      stateDirectory,
      actor: "builder-1",
      reference: "release-bundle-v0.1.0",
      timestamp: ts(0),
    });
    await transitionVerify({
      releaseDirectory: tamperAfterVerify.releaseDirectory,
      stateDirectory,
      actor: "verifier-1",
      trustedKeysDirectory: tamperAfterVerify.keysDirectory,
      timestamp: ts(1),
    });
    writeFileSync(
      join(tamperAfterVerify.releaseDirectory, "artifacts/server-publish"),
      "forged server artifact\n",
    );
    transitionApprove({
      stateDirectory,
      actor: "approver-1",
      evidenceReference: "cab-approval-2026-001",
      timestamp: ts(2),
    });
    transitionSiteQualify({
      stateDirectory,
      actor: "site-qualifier-1",
      siteId: "site-a",
      evidenceReference: "site-qualification-report",
      timestamp: ts(3),
    });
    await assert.rejects(
      () =>
        transitionActivate({
          releaseDirectory: tamperAfterVerify.releaseDirectory,
          stateDirectory,
          actor: "operator-1",
          trustedKeysDirectory: tamperAfterVerify.keysDirectory,
          timestamp: ts(4),
        }),
      /activation verification failed.*SHA-256 mismatch/,
    );
    assert.equal(loadLedger(stateDirectory).currentState, "site_qualified");
  } finally {
    tamperAfterVerify.cleanup();
  }

  const signatureRemoved = await prepareRelease();
  try {
    const stateDirectory = join(signatureRemoved.root, "state-signature");
    await initializePromotion({
      releaseDirectory: signatureRemoved.releaseDirectory,
      stateDirectory,
      actor: "builder-1",
      reference: "release-bundle-v0.1.0",
      timestamp: ts(0),
    });
    await transitionVerify({
      releaseDirectory: signatureRemoved.releaseDirectory,
      stateDirectory,
      actor: "verifier-1",
      trustedKeysDirectory: signatureRemoved.keysDirectory,
      timestamp: ts(1),
    });
    transitionApprove({
      stateDirectory,
      actor: "approver-1",
      evidenceReference: "cab-approval-2026-001",
      timestamp: ts(2),
    });
    transitionSiteQualify({
      stateDirectory,
      actor: "site-qualifier-1",
      siteId: "site-a",
      evidenceReference: "site-qualification-report",
      timestamp: ts(3),
    });
    rmSync(join(signatureRemoved.releaseDirectory, "release-manifest.sig.json"));
    await assert.rejects(
      () =>
        transitionActivate({
          releaseDirectory: signatureRemoved.releaseDirectory,
          stateDirectory,
          actor: "operator-1",
          trustedKeysDirectory: signatureRemoved.keysDirectory,
          timestamp: ts(4),
        }),
      /activation verification failed.*signature/,
    );
    assert.equal(loadLedger(stateDirectory).currentState, "site_qualified");
  } finally {
    signatureRemoved.cleanup();
  }

  const original = await prepareRelease();
  const other = await prepareRelease({ version: "0.2.0" });
  try {
    const stateDirectory = join(original.root, "state-replay");
    await initializePromotion({
      releaseDirectory: original.releaseDirectory,
      stateDirectory,
      actor: "builder-1",
      reference: "release-bundle-v0.1.0",
      timestamp: ts(0),
    });
    await assert.rejects(
      () =>
        transitionVerify({
          releaseDirectory: other.releaseDirectory,
          stateDirectory,
          actor: "verifier-1",
          trustedKeysDirectory: other.keysDirectory,
          timestamp: ts(1),
        }),
      /release manifest digest mismatch: promotion record pins .* supplied bundle has .* different release cannot be promoted/,
    );
    assert.equal(loadLedger(stateDirectory).currentState, "candidate");

    writeFileSync(
      join(original.releaseDirectory, "release-manifest.json"),
      readFileSync(join(original.releaseDirectory, "release-manifest.json"), "utf8").replace(
        '"version": "0.1.0"',
        '"version": "0.1.1"',
      ),
    );
    await assert.rejects(
      () =>
        transitionVerify({
          releaseDirectory: original.releaseDirectory,
          stateDirectory,
          actor: "verifier-1",
          trustedKeysDirectory: original.keysDirectory,
          timestamp: ts(1),
        }),
      /release manifest digest mismatch/,
    );
    assert.equal(loadLedger(stateDirectory).currentState, "candidate");
  } finally {
    original.cleanup();
    other.cleanup();
  }
});

test("promotion ledger tampering, chain breaks and skipped stages are rejected", async () => {
  const fixture = await prepareRelease();
  try {
    const stateDirectory = join(fixture.root, "state-integrity");
    const ledger = await flowToActivated(fixture, stateDirectory);

    const reject = (mutate, pattern, { reindex = false, preservePreviousLinks = false } = {}) => {
      const copy = structuredClone(ledger);
      mutate(copy);
      assert.throws(
        () => validateLedger(rehashLedger(copy, { reindex, preservePreviousLinks })),
        pattern,
      );
    };

    assert.throws(
      () => validateLedger({ ...structuredClone(ledger), schemaVersion: 2 }),
      /schemaVersion must be 1/,
    );
    assert.throws(
      () => validateLedger({ ...structuredClone(ledger), application: "Other" }),
      /application must be 'RadPlan Studio'/,
    );
    assert.throws(
      () => validateLedger({ ...structuredClone(ledger), promotionId: "prom-0000000000000000" }),
      /promotionId does not match the release manifest digest/,
    );
    assert.throws(
      () => validateLedger({ ...structuredClone(ledger), ledgerSha256: "0".repeat(64) }),
      /ledgerSha256 does not match its content; the promotion record was tampered with/,
    );

    const recordTampered = structuredClone(ledger);
    recordTampered.history[0].actor.identity = "mallory";
    assert.throws(
      () => validateLedger(recordTampered),
      /recordSha256 does not match its content; the record was tampered with/,
    );

    const onDiskPath = join(stateDirectory, PROMOTION_RECORD_FILE);
    writeFileSync(onDiskPath, `${JSON.stringify(recordTampered, null, 2)}\n`);
    assert.throws(() => loadLedger(stateDirectory), /failed integrity validation.*record was tampered with/);
    writeFileSync(onDiskPath, `${JSON.stringify(ledger, null, 2)}\n`);

    reject((copy) => {
      copy.history[2].sequence = 4;
    }, /history\[2\]\.sequence must be 3/);
    reject((copy) => {
      copy.history[1].fromState = "approved";
    }, /history\[1\]\.fromState must be 'candidate'/);
    reject(
      (copy) => {
        copy.history[1].previousRecordSha256 = "f".repeat(64);
      },
      /history\[1\]\.previousRecordSha256 does not match the previous record digest/,
      { preservePreviousLinks: true },
    );
    reject((copy) => {
      copy.history[2].manifestSha256 = "9".repeat(64);
    }, /history\[2\]\.manifestSha256 must match release\.manifestSha256/);
    reject((copy) => {
      copy.history[2].timestamp = ts(-10);
    }, /history\[2\]\.timestamp must not precede the previous transition/);
    reject((copy) => {
      delete copy.history[2].evidence.reference;
    }, /history\[2\]\.evidence\.reference is required/);
    reject((copy) => {
      copy.history[1].evidence.releaseReady = false;
    }, /history\[1\]\.evidence\.releaseReady must be true for stage verified/);
    reject((copy) => {
      copy.history[4].evidence.signatureState = "unsigned";
    }, /history\[4\]\.evidence\.signatureState must be 'signed' for stage activated/);
    reject((copy) => {
      copy.history[0].actor.role = "verifier";
    }, /history\[0\]\.actor\.role 'verifier' is not allowed for stage candidate/);

    const skipped = structuredClone(ledger);
    skipped.history = skipped.history.filter((record) => record.stage !== "approved");
    skipped.currentState = "activated";
    assert.throws(
      () => validateLedger(rehashLedger(skipped, { reindex: true })),
      /history\[2\]\.stage 'site_qualified' is not allowed from state 'verified'/,
    );

    const wrongState = structuredClone(ledger);
    wrongState.currentState = "approved";
    assert.throws(
      () => validateLedger(rehashLedger(wrongState)),
      /currentState 'approved' does not match the last recorded stage 'activated'/,
    );

    const forgedRecord = structuredClone(ledger);
    forgedRecord.history[3].recordSha256 = "a".repeat(64);
    assert.throws(
      () => validateLedger(forgedRecord),
      /history\[3\]\.recordSha256 does not match its content/,
    );

    assert.throws(
      () => validateLedger({ ...structuredClone(ledger), history: [] }),
      /history must be a non-empty array/,
    );
  } finally {
    fixture.cleanup();
  }
});

test("rejection is only possible before activation and terminal states cannot transition", async () => {
  const fixture = await prepareRelease();
  try {
    const rejectedState = join(fixture.root, "state-rejected");
    await initializePromotion({
      releaseDirectory: fixture.releaseDirectory,
      stateDirectory: rejectedState,
      actor: "builder-1",
      reference: "release-bundle-v0.1.0",
      timestamp: ts(0),
    });
    assert.throws(
      () => transitionReject({ stateDirectory: rejectedState, actor: "reviewer-1", role: "verifier", timestamp: ts(1) }),
      /Transition 'reject' rejected: a rejection reason is required/,
    );
    assert.throws(
      () => transitionReject({ stateDirectory: rejectedState, actor: "reviewer-1", reason: "gate failed", timestamp: ts(1) }),
      /actor role is required/,
    );
    assert.throws(
      () => transitionReject({ stateDirectory: rejectedState, actor: "reviewer-1", role: "builder", reason: "x", timestamp: ts(1) }),
      /actor role 'builder' is not allowed; required role 'verifier'/,
    );
    assert.throws(
      () => transitionReject({ stateDirectory: rejectedState, actor: "builder-1", role: "verifier", reason: "x", timestamp: ts(1) }),
      /identity 'builder-1' must differ from builder/,
    );
    const rejected = transitionReject({
      stateDirectory: rejectedState,
      actor: "reviewer-1",
      role: "verifier",
      reason: "gate summary failed",
      timestamp: ts(1),
    });
    assert.equal(rejected.currentState, "rejected");
    assert.deepEqual(rejected.history.at(-1).evidence, { type: "rejection", reason: "gate summary failed" });
    assert.deepEqual(allowedNextStates(rejected.currentState), []);
    assert.throws(
      () => transitionReject({ stateDirectory: rejectedState, actor: "reviewer-2", role: "verifier", reason: "again", timestamp: ts(2) }),
      /current state is 'rejected'; allowed next states: none \(terminal state\)/,
    );
    await assert.rejects(
      () =>
        transitionVerify({
          releaseDirectory: fixture.releaseDirectory,
          stateDirectory: rejectedState,
          actor: "verifier-2",
          trustedKeysDirectory: fixture.keysDirectory,
          timestamp: ts(2),
        }),
      /current state is 'rejected'; allowed next states: none \(terminal state\)/,
    );
    await assert.rejects(
      () =>
        transitionActivate({
          releaseDirectory: fixture.releaseDirectory,
          stateDirectory: rejectedState,
          actor: "operator-1",
          trustedKeysDirectory: fixture.keysDirectory,
          timestamp: ts(2),
        }),
      /current state is 'rejected'.*Precondition failed/,
    );

    const activatedState = join(fixture.root, "state-activated");
    await flowToActivated(fixture, activatedState);
    assert.throws(
      () => transitionReject({ stateDirectory: activatedState, actor: "reviewer-1", role: "operator", reason: "late reject", timestamp: ts(5) }),
      /current state is 'activated'; allowed next states: rolled_back.*Rejection is only allowed before activation/,
    );
    assert.throws(
      () => transitionRollback({ stateDirectory: activatedState, actor: "operator-2", timestamp: ts(5) }),
      /a rollback reason is required/,
    );
    assert.throws(
      () => transitionRollback({ stateDirectory: activatedState, actor: "   ", reason: "regression", timestamp: ts(5) }),
      /Actor identity is required/,
    );
    transitionRollback({
      stateDirectory: activatedState,
      actor: "operator-2",
      reason: "regression",
      previousKnownGood: "0.0.9",
      timestamp: ts(5),
    });
    assert.throws(
      () => transitionReject({ stateDirectory: activatedState, actor: "reviewer-1", role: "operator", reason: "late reject", timestamp: ts(6) }),
      /current state is 'rolled_back'; allowed next states: none \(terminal state\)/,
    );
  } finally {
    fixture.cleanup();
  }
});

test("atomic writes leave the previous record intact when interrupted and clean up temp files", () => {
  const root = mkdtempSync(join(tmpdir(), "radplan-promotion-atomic-"));
  try {
    const target = join(root, "nested/record.json");
    writeFileAtomically(target, '{"state":"previous"}\n');
    assert.equal(readFileSync(target, "utf8"), '{"state":"previous"}\n');
    assert.deepEqual(readdirSync(join(root, "nested")), ["record.json"]);

    writeFileAtomically(target, '{"state":"next"}\n');
    assert.equal(readFileSync(target, "utf8"), '{"state":"next"}\n');
    assert.deepEqual(readdirSync(join(root, "nested")), ["record.json"]);

    writeFileSync(target, '{"state":"previous"}\n');
    assert.throws(
      () =>
        writeFileAtomically(target, '{"state":"corrupt"}\n', {
          writeFile: (path, content) => {
            writeFileSync(path, content);
            throw new Error("disk full");
          },
          rename: () => {
            throw new Error("rename should not be attempted");
          },
        }),
      /disk full/,
    );
    assert.equal(readFileSync(target, "utf8"), '{"state":"previous"}\n');
    assert.deepEqual(readdirSync(join(root, "nested")), ["record.json"]);

    assert.throws(
      () =>
        writeFileAtomically(target, '{"state":"corrupt"}\n', {
          rename: () => {
            throw new Error("rename failed");
          },
        }),
      /rename failed/,
    );
    assert.equal(readFileSync(target, "utf8"), '{"state":"previous"}\n');
    assert.deepEqual(readdirSync(join(root, "nested")), ["record.json"]);

    const calls = [];
    const fakeDirectory = join(root, "fake");
    writeFileAtomically(join(fakeDirectory, "state.json"), "payload", {
      makeDirectory: (path, options) => calls.push(["mkdir", path, options]),
      writeFile: (path, content) => calls.push(["write", path, content]),
      rename: (from, to) => calls.push(["rename", from, to]),
      remove: (path) => calls.push(["remove", path]),
    });
    assert.deepEqual(
      calls.map((call) => call[0]),
      ["mkdir", "write", "rename"],
    );
    assert.equal(calls[1][1], `${join(fakeDirectory, "state.json")}.${process.pid}.tmp`);
    assert.equal(calls[2][1], `${join(fakeDirectory, "state.json")}.${process.pid}.tmp`);
    assert.equal(calls[2][2], join(fakeDirectory, "state.json"));
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test("promote CLI runs the full flow, reports failures and fails closed on invalid usage", async () => {
  const fixture = await prepareRelease();
  try {
    const stateDirectory = join(fixture.root, "state-cli");
    const run = (args) => spawnSync(process.execPath, [promoteScript, ...args], { encoding: "utf8" });

    const init = run([
      "init",
      "--state-dir",
      stateDirectory,
      "--release-dir",
      fixture.releaseDirectory,
      "--actor",
      "builder-1",
      "--reference",
      "release-bundle-v0.1.0",
      "--timestamp",
      ts(0),
      "--json",
    ]);
    assert.equal(init.status, 0, init.stderr);
    const initOutput = JSON.parse(init.stdout);
    assert.equal(initOutput.currentState, "candidate");
    assert.deepEqual(initOutput.allowedNextStates, ["verified", "rejected"]);
    assert.equal(initOutput.ledger.history.length, 1);
    assert.match(initOutput.lastRecordSha256, /^[0-9a-f]{64}$/);

    const duplicateInit = run([
      "init",
      "--state-dir",
      stateDirectory,
      "--release-dir",
      fixture.releaseDirectory,
      "--actor",
      "builder-2",
    ]);
    assert.equal(duplicateInit.status, 1);
    assert.match(duplicateInit.stderr, /promote: Promotion record already exists/);

    const verify = run([
      "verify",
      "--state-dir",
      stateDirectory,
      "--release-dir",
      fixture.releaseDirectory,
      "--actor",
      "verifier-1",
      "--trusted-keys",
      fixture.keysDirectory,
      "--timestamp",
      ts(1),
      "--json",
    ]);
    assert.equal(verify.status, 0, verify.stderr);
    assert.equal(JSON.parse(verify.stdout).currentState, "verified");

    const missingEvidence = run([
      "approve",
      "--state-dir",
      stateDirectory,
      "--actor",
      "approver-1",
      "--timestamp",
      ts(2),
    ]);
    assert.equal(missingEvidence.status, 1);
    assert.match(
      missingEvidence.stderr,
      /promote: Transition 'approve' rejected: an approval evidence reference is required/,
    );
    assert.equal(loadLedger(stateDirectory).currentState, "verified");

    const approve = run([
      "approve",
      "--state-dir",
      stateDirectory,
      "--actor",
      "approver-1",
      "--evidence",
      "cab-approval-2026-001",
      "--timestamp",
      ts(2),
      "--json",
    ]);
    assert.equal(approve.status, 0, approve.stderr);
    assert.equal(JSON.parse(approve.stdout).currentState, "approved");

    const siteQualify = run([
      "site-qualify",
      "--state-dir",
      stateDirectory,
      "--actor",
      "site-qualifier-1",
      "--site",
      "site-a",
      "--evidence",
      "site-qualification-report",
      "--timestamp",
      ts(3),
      "--json",
    ]);
    assert.equal(siteQualify.status, 0, siteQualify.stderr);
    assert.deepEqual(JSON.parse(siteQualify.stdout).allowedNextStates, ["activated", "rejected"]);

    const activate = run([
      "activate",
      "--state-dir",
      stateDirectory,
      "--release-dir",
      fixture.releaseDirectory,
      "--actor",
      "operator-1",
      "--trusted-keys",
      fixture.keysDirectory,
      "--timestamp",
      ts(4),
      "--json",
    ]);
    assert.equal(activate.status, 0, activate.stderr);
    assert.equal(JSON.parse(activate.stdout).currentState, "activated");

    const rollback = run([
      "rollback",
      "--state-dir",
      stateDirectory,
      "--actor",
      "operator-2",
      "--reason",
      "post-activation regression",
      "--previous-known-good",
      "0.0.9",
      "--timestamp",
      ts(5),
      "--json",
    ]);
    assert.equal(rollback.status, 0, rollback.stderr);
    assert.equal(JSON.parse(rollback.stdout).currentState, "rolled_back");

    const statusJson = run(["status", "--state-dir", stateDirectory, "--json"]);
    assert.equal(statusJson.status, 0, statusJson.stderr);
    assert.equal(JSON.parse(statusJson.stdout).currentState, "rolled_back");

    const statusText = run(["status", "--state-dir", stateDirectory]);
    assert.equal(statusText.status, 0, statusText.stderr);
    assert.equal(statusText.stdout.trim(), "0.1.0 rolled_back");

    const invalidCommand = run(["promote-release", "--state-dir", stateDirectory]);
    assert.equal(invalidCommand.status, 1);
    assert.match(invalidCommand.stderr, /promote: Usage: promote\.mjs </);

    const unknownFlag = run(["status", "--state-dir", stateDirectory, "--force", "true"]);
    assert.equal(unknownFlag.status, 1);
    assert.match(unknownFlag.stderr, /Unknown argument: --force/);

    const missingRecord = run(["status", "--state-dir", join(fixture.root, "state-missing")]);
    assert.equal(missingRecord.status, 1);
    assert.match(missingRecord.stderr, /Promotion record not found/);
  } finally {
    fixture.cleanup();
  }
});

test("CI workflows cannot invoke promotion, hold approval/activation credentials or write contents", () => {
  const workflows = {
    ci: readFileSync(join(repositoryRoot, ".github/workflows/ci.yml"), "utf8"),
    release: readFileSync(join(repositoryRoot, ".github/workflows/release-candidate.yml"), "utf8"),
  };
  const expectedSecrets = new Set([
    "RADPLAN_RELEASE_SIGNING_KEY",
    "RADPLAN_RELEASE_PUBLIC_KEY_ID",
    "RADPLAN_RELEASE_PUBLIC_KEY",
    "RADPLAN_MANIFEST_PRIVATE_KEY",
    "RADPLAN_MANIFEST_PUBLIC_KEY_ID",
    "RADPLAN_UPDATE_TRUSTED_KEYS",
    "RADPLAN_WINDOWS_CERT_THUMBPRINT",
    "RADPLAN_WINDOWS_TIMESTAMP_URL",
    "APPLE_SIGNING_IDENTITY",
    "RADPLAN_NOTARY_PROFILE",
  ]);
  for (const [name, workflow] of Object.entries(workflows)) {
    assert.doesNotMatch(workflow, /promote\.mjs/, `${name} must not invoke promotion transitions`);
    assert.doesNotMatch(workflow, /promotion-record\.json/, `${name} must not read or write promotion records`);
    assert.doesNotMatch(workflow, /--state-dir/, `${name} must not pass promotion state directories`);
    assert.doesNotMatch(
      workflow,
      /site-qualify|--previous-known-good|--trusted-keys/i,
      `${name} must not site-qualify or roll back releases`,
    );
    assert.match(workflow, /permissions:\n  contents: read/);
    assert.doesNotMatch(workflow, /contents: write/);
    assert.doesNotMatch(workflow, /id-token: write/);
    assert.doesNotMatch(workflow, /actions: write/);
    const secrets = (workflow.match(/secrets\.[A-Z0-9_]+/g) ?? []).map((entry) => entry.replace("secrets.", ""));
    for (const secret of secrets) {
      assert.ok(expectedSecrets.has(secret), `${name} references unexpected secret ${secret}`);
      assert.doesNotMatch(secret, /APPROV|ACTIVAT|SITE|PROMOTION/);
    }
  }
});

test("promotion state constants and schema version remain stable", () => {
  assert.equal(PROMOTION_SCHEMA_VERSION, 1);
  assert.equal(PROMOTION_RECORD_FILE, "promotion-record.json");
  assert.deepEqual(allowedNextStates("candidate"), ["verified", "rejected"]);
  assert.deepEqual(allowedNextStates("verified"), ["approved", "rejected"]);
  assert.deepEqual(allowedNextStates("approved"), ["site_qualified", "rejected"]);
  assert.deepEqual(allowedNextStates("site_qualified"), ["activated", "rejected"]);
  assert.deepEqual(allowedNextStates("activated"), ["rolled_back"]);
  assert.deepEqual(allowedNextStates("rejected"), []);
  assert.deepEqual(allowedNextStates("rolled_back"), []);
  assert.equal(existsSync(promoteScript), true);
});
