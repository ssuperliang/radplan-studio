import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import { cpSync, existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";
import { createBuildMetadata } from "../build-metadata.mjs";
import { buildDatasetReferences } from "../datasets.mjs";
import { GATE_CATALOG } from "../gates.mjs";
import { canonicalJson, generateReleaseKeyPair } from "../../../apps/desktop/updater/manifest-signing.mjs";
import { assembleRelease } from "../../../deployment/release/assemble-release.mjs";
import { createManifest } from "../../../deployment/desktop-installers/write-artifact-manifest.mjs";
import {
  buildCycloneDx,
  buildSbomBundle,
  parseNugetPackageList,
  parsePnpmLock,
  validateCycloneDx,
  writeSbomBundle,
} from "../../../deployment/release/generate-sbom.mjs";
import {
  validateDatasetReferences,
  validateProvenance,
  validateReleaseManifest,
} from "../../../deployment/release/release-contracts.mjs";
import {
  createDetachedFileSignature,
  signContainerImage,
  verifyContainerImageSignature,
  verifyDetachedFileSignature,
  writeDetachedSignatureFile,
} from "../../../deployment/release/release-signing.mjs";
import { verifyRelease } from "../../../deployment/release/verify-release.mjs";

const toolDirectory = fileURLToPath(new URL("../", import.meta.url));
const repositoryRoot = join(toolDirectory, "../..");
const releaseDirectory = join(repositoryRoot, "deployment/release");
const FIXED_TIME = "2026-12-31T00:00:00.000Z";
const FIXED_PUBLIC_KEY_ID = "test-release";
const FIXED_CONTAINER_DIGEST = `sha256:${"a".repeat(64)}`;
const FIXED_BASE_IMAGE_DIGEST = `sha256:${"9".repeat(64)}`;

function makeContainerEvidence(version = "0.1.0", overrides = {}) {
  return {
    schemaVersion: 1,
    version,
    commit: "abcdef1234567",
    builtAt: FIXED_TIME,
    image: { reference: `radplan-server:${version}`, digest: FIXED_CONTAINER_DIGEST },
    baseImage: { reference: "mcr.microsoft.com/dotnet/aspnet:10.0", digest: FIXED_BASE_IMAGE_DIGEST },
    smokeTest: { status: "passed", endpoint: "/health/live" },
    workflow: { runId: "42", runAttempt: 1 },
    ...overrides,
  };
}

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

function makeTestKeys(directory = mkdtempSync(join(tmpdir(), "radplan-release-keys-"))) {
  const pair = generateReleaseKeyPair();
  const keysDirectory = directory;
  mkdirSync(keysDirectory, { recursive: true });
  writeFileSync(join(keysDirectory, `${FIXED_PUBLIC_KEY_ID}.pub`), pair.publicKey.export({ type: "spki", format: "pem" }));
  const privateKeyPath = join(keysDirectory, `${FIXED_PUBLIC_KEY_ID}.key`);
  writeFileSync(privateKeyPath, pair.privateKey.export({ type: "pkcs8", format: "pem" }));
  return {
    keysDirectory,
    publicKeyId: FIXED_PUBLIC_KEY_ID,
    privateKeyPath,
    privateKeyPem: readFileSync(privateKeyPath, "utf8"),
  };
}

function makeGateSummary(overall = "passed") {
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
    const failed = overall === "failed" && gate.id === "dotnet-build";
    return {
      id: gate.id,
      suite: gate.suite,
      description: gate.description,
      selected: true,
      status: failed ? "failed" : "passed",
      command: "fixture",
      ...(failed ? { failureReason: "fixture failure" } : {}),
    };
  });
  return {
    schemaVersion: 1,
    application: "RadPlan Studio",
    generatedAt: FIXED_TIME,
    inputs: [{ path: "tests/test-impact-map.json", present: true, size: 10, sha256: "b".repeat(64) }],
    selection: { mode: "all", reason: "fixture" },
    overall,
    failureReasons: overall === "passed" ? [] : ["dotnet-build: fixture failure"],
    gates,
  };
}

function createFixtureRoot() {
  const root = mkdtempSync(join(tmpdir(), "radplan-release-"));
  writeFileSync(join(root, "global.json"), '{"sdk":{"version":"10.0.100"}}\n');
  writeFileSync(join(root, "pnpm-lock.yaml"), pnpmLockFixture);
  mkdirSync(join(root, "inputs/web-dist/assets"), { recursive: true });
  writeFileSync(join(root, "inputs/server.bin"), "server-binary-fixture\n");
  writeFileSync(join(root, "inputs/web-dist/index.html"), "<!doctype html><html></html>\n");
  writeFileSync(join(root, "inputs/web-dist/assets/app.js"), "console.log('radplan');\n");
  return root;
}

async function prepareReleaseFixture(options = {}) {
  const root = options.root ?? createFixtureRoot();
  const version = options.version ?? "0.1.0";
  const jobs = options.jobs ?? [
    { name: "gates", status: "executed" },
    { name: "container", status: "executed" },
    { name: "native", status: "not_available", reason: "no native sources yet" },
  ];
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
    artifacts: options.artifacts ?? [
      { name: "server-publish", kind: "server", path: "inputs/server.bin" },
      { name: "web-dist", kind: "web", path: "inputs/web-dist" },
    ],
    jobs,
  });
  const buildMetadataPath = join(root, "inputs/build-metadata.json");
  writeFileSync(buildMetadataPath, `${JSON.stringify(metadata, null, 2)}\n`);
  const gateSummaryPath = join(root, "inputs/gate-summary.json");
  writeFileSync(gateSummaryPath, `${JSON.stringify(makeGateSummary(options.overall ?? "passed"), null, 2)}\n`);
  const datasetReferencesPath = join(root, "inputs/dataset-references.json");
  writeFileSync(
    datasetReferencesPath,
    `${JSON.stringify(buildDatasetReferences({ root: repositoryRoot, generatedAt: FIXED_TIME }), null, 2)}\n`,
  );
  const containerEvidence = makeContainerEvidence(version);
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

  const artifactObjects = options.artifactObjects ?? [
    { kind: "server", name: "server-publish", sourcePath: join(root, "inputs/server.bin") },
    { kind: "web", name: "web-dist", sourcePath: join(root, "inputs/web-dist") },
  ];
  const artifactSpecs = options.artifactSpecs ?? [
    "server:server-publish=inputs/server.bin",
    "web:web-dist=inputs/web-dist",
  ];

  return {
    root,
    version,
    metadata,
    buildMetadataPath,
    gateSummaryPath,
    datasetReferencesPath,
    sbomDir,
    containerEvidence,
    containerEvidencePath,
    artifactObjects,
    artifactSpecs,
    baseOptions: {
      version,
      buildMetadataPath,
      gateSummaryPath,
      datasetReferencesPath,
      sbomDirectory: sbomDir,
      containerEvidencePath,
      artifacts: artifactObjects,
      generatedAt: FIXED_TIME,
      builderIdentity: "test-builder",
      env: {},
    },
  };
}

function sha256File(path) {
  return createHash("sha256").update(readFileSync(path)).digest("hex");
}

test("SBOM generation is deterministic, schema-valid and free of paths or credentials", () => {
  const npm = parsePnpmLock(pnpmLockFixture);
  assert.deepEqual(
    npm.map((pkg) => `${pkg.name}@${pkg.version}`),
    ["@scope/pkg@1.2.3", "react@19.2.0"],
  );
  const nuget = parseNugetPackageList(nugetListFixture);
  assert.deepEqual(
    nuget.map((pkg) => `${pkg.name}@${pkg.version}`),
    ["Example.Package@1.2.3", "Transitive.Package@4.5.6"],
  );

  const containerEvidence = makeContainerEvidence("0.1.0");
  const bundle = buildSbomBundle({
    version: "0.1.0",
    generatedAt: FIXED_TIME,
    pnpmLockContent: pnpmLockFixture,
    nugetPackageList: nugetListFixture,
    containerEvidence,
  });
  const repeated = buildSbomBundle({
    version: "0.1.0",
    generatedAt: FIXED_TIME,
    pnpmLockContent: pnpmLockFixture,
    nugetPackageList: nugetListFixture,
    containerEvidence,
  });
  assert.deepEqual(bundle, repeated);
  for (const document of Object.values(bundle)) {
    assert.equal(validateCycloneDx(document), true);
    assert.match(document.serialNumber, /^urn:uuid:[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);
    const text = JSON.stringify(document);
    assert.doesNotMatch(text, /\/secret\/workspace|C:\\\\|password|token|secret/i);
  }

  const npmComponent = bundle.npm.components.find((component) => component.name === "@scope/pkg");
  assert.equal(npmComponent.purl, "pkg:npm/%40scope/pkg@1.2.3");
  assert.deepEqual(npmComponent.hashes, [{ alg: "SHA-512", content: "000000" }]);
  assert.equal(bundle.nuget.metadata.component.name, "RadPlan Studio");
  assert.equal(bundle.nuget.components.length, 2);
  assert.equal(bundle.container.metadata.component.type, "container");
  assert.equal(
    bundle.container.metadata.component.purl,
    `pkg:oci/radplan-server@${encodeURIComponent(FIXED_CONTAINER_DIGEST)}`,
  );
  assert.ok(bundle.container.metadata.properties.some((property) => property.value === "mcr.microsoft.com/dotnet/aspnet:10.0"));
  assert.ok(bundle.container.metadata.properties.some((property) => property.name === "radplan:imageDigest" && property.value === FIXED_CONTAINER_DIGEST));
  assert.ok(bundle.container.metadata.properties.some((property) => property.name === "radplan:baseImageDigest" && property.value === FIXED_BASE_IMAGE_DIGEST));
  assert.throws(
    () =>
      buildSbomBundle({
        version: "0.1.0",
        generatedAt: FIXED_TIME,
        pnpmLockContent: pnpmLockFixture,
        nugetPackageList: nugetListFixture,
        containerEvidence: makeContainerEvidence("0.1.0", {
          image: { reference: "radplan-server:0.1.0", digest: "latest" },
        }),
      }),
    /image\.digest must be sha256/,
  );
  assert.throws(
    () =>
      buildSbomBundle({
        version: "0.2.0",
        generatedAt: FIXED_TIME,
        pnpmLockContent: pnpmLockFixture,
        nugetPackageList: nugetListFixture,
        containerEvidence,
      }),
    /version 0.1.0 does not match SBOM version 0.2.0/,
  );
  const onlyPackages = buildSbomBundle({
    version: "0.1.0",
    generatedAt: FIXED_TIME,
    pnpmLockContent: pnpmLockFixture,
    nugetPackageList: nugetListFixture,
    kinds: ["nuget", "npm"],
  });
  assert.deepEqual(Object.keys(onlyPackages).sort(), ["npm", "nuget"]);

  assert.throws(() => parsePnpmLock("garbage"), /missing lockfileVersion/);
  assert.throws(() => parsePnpmLock("lockfileVersion: '9.0'\npackages:\n"), /contains no package entries/);
  assert.throws(() => parseNugetPackageList("{}"), /projects array/);
  assert.throws(
    () => parseNugetPackageList({ projects: [{ frameworks: [{ topLevelPackages: [{ id: "Broken" }] }] }] }),
    /require id and resolvedVersion/,
  );
  assert.throws(
    () =>
      buildCycloneDx({
        kind: "nuget",
        rootComponent: { type: "application", name: "RadPlan Studio", version: "0.1.0" },
        components: [
          { type: "library", name: "A", version: "1.0.0", purl: "pkg:nuget/A@1.0.0" },
          { type: "library", name: "A", version: "1.0.0", purl: "pkg:nuget/A@1.0.0" },
        ],
        generatedAt: FIXED_TIME,
      }),
    /duplicate component/,
  );
  assert.throws(
    () => validateCycloneDx({ bomFormat: "SPDX", specVersion: "1.5", version: 1, components: [] }),
    /Invalid CycloneDX SBOM/,
  );
});

test("SBOM CLI writes the three CycloneDX files and fails closed on missing inputs", () => {
  const root = createFixtureRoot();
  try {
    const lockPath = join(root, "inputs/lock.yaml");
    writeFileSync(lockPath, pnpmLockFixture);
    const nugetPath = join(root, "inputs/nuget.json");
    writeFileSync(nugetPath, JSON.stringify(nugetListFixture));
    const evidencePath = join(root, "inputs/container-evidence.json");
    writeFileSync(evidencePath, JSON.stringify(makeContainerEvidence("0.1.0")));
    const outputDirectory = join(root, "sbom-cli");
    const cli = spawnSync(
      process.execPath,
      [
        join(releaseDirectory, "generate-sbom.mjs"),
        "--output",
        outputDirectory,
        "--version",
        "0.1.0",
        "--pnpm-lock",
        lockPath,
        "--nuget-list",
        nugetPath,
        "--container-evidence",
        evidencePath,
        "--generated-at",
        FIXED_TIME,
      ],
      { encoding: "utf8" },
    );
    assert.equal(cli.status, 0, cli.stderr);
    for (const name of ["sbom-nuget.cdx.json", "sbom-npm.cdx.json", "sbom-container.cdx.json"]) {
      assert.equal(validateCycloneDx(JSON.parse(readFileSync(join(outputDirectory, name), "utf8"))), true);
    }

    const containerOnlyDirectory = join(root, "sbom-cli-container");
    const containerOnly = spawnSync(
      process.execPath,
      [
        join(releaseDirectory, "generate-sbom.mjs"),
        "--output",
        containerOnlyDirectory,
        "--kinds",
        "container",
        "--version",
        "0.1.0",
        "--nuget-list",
        nugetPath,
        "--container-evidence",
        evidencePath,
        "--generated-at",
        FIXED_TIME,
      ],
      { encoding: "utf8" },
    );
    assert.equal(containerOnly.status, 0, containerOnly.stderr);
    assert.equal(existsSync(join(containerOnlyDirectory, "sbom-nuget.cdx.json")), false);
    assert.equal(existsSync(join(containerOnlyDirectory, "sbom-container.cdx.json")), true);

    const missingEvidence = spawnSync(
      process.execPath,
      [
        join(releaseDirectory, "generate-sbom.mjs"),
        "--output",
        outputDirectory,
        "--kinds",
        "container",
        "--version",
        "0.1.0",
        "--nuget-list",
        nugetPath,
      ],
      { encoding: "utf8" },
    );
    assert.equal(missingEvidence.status, 1);
    assert.match(missingEvidence.stderr, /Missing --container-evidence/);

    const missing = spawnSync(
      process.execPath,
      [join(releaseDirectory, "generate-sbom.mjs"), "--output", outputDirectory, "--version", "0.1.0"],
      { encoding: "utf8" },
    );
    assert.equal(missing.status, 1);
    assert.match(missing.stderr, /Missing --pnpm-lock/);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test("detached file signatures round-trip with ephemeral keys and reject tampering", () => {
  const keys = makeTestKeys();
  const root = createFixtureRoot();
  try {
    const target = join(root, "artifact.bin");
    writeFileSync(target, "signed artifact content\n");
    const record = createDetachedFileSignature(target, { signingKey: keys.privateKeyPem, publicKeyId: keys.publicKeyId });
    assert.equal(record.type, "file");
    assert.equal(record.algorithm, "ed25519");
    assert.equal(record.target.fileName, "artifact.bin");
    assert.equal(record.target.sha256, sha256File(target));
    assert.equal(record.target.bytes, "signed artifact content\n".length);
    const verified = verifyDetachedFileSignature(target, record, keys.keysDirectory);
    assert.equal(verified.publicKeyId, keys.publicKeyId);

    const signaturePath = join(root, "artifact.bin.sig.json");
    writeDetachedSignatureFile(target, signaturePath, { signingKey: keys.privateKeyPem, publicKeyId: keys.publicKeyId });
    const cli = spawnSync(
      process.execPath,
      [join(releaseDirectory, "sign-file.mjs"), "verify", target, signaturePath, "--trusted-keys", keys.keysDirectory],
      { encoding: "utf8" },
    );
    assert.equal(cli.status, 0, cli.stderr);

    writeFileSync(target, "forged artifact content\n");
    assert.throws(() => verifyDetachedFileSignature(target, record, keys.keysDirectory), /SHA-256 mismatch/);
    const tamperedCli = spawnSync(
      process.execPath,
      [join(releaseDirectory, "sign-file.mjs"), "verify", target, signaturePath, "--trusted-keys", keys.keysDirectory],
      { encoding: "utf8" },
    );
    assert.equal(tamperedCli.status, 1);

    writeFileSync(target, "signed artifact content\n");
    const forged = { ...record, signature: Buffer.alloc(64, 7).toString("base64") };
    assert.throws(() => verifyDetachedFileSignature(target, forged, keys.keysDirectory), /does not match/);
    const otherKeys = makeTestKeys();
    rmSync(join(otherKeys.keysDirectory, `${FIXED_PUBLIC_KEY_ID}.pub`));
    assert.throws(
      () => verifyDetachedFileSignature(target, record, otherKeys.keysDirectory),
      /not pinned in the trusted key store/,
    );
    rmSync(otherKeys.keysDirectory, { recursive: true, force: true });
    assert.throws(
      () => createDetachedFileSignature(target, { signingKey: null, publicKeyId: keys.publicKeyId }),
      /signing key is required/,
    );
    assert.throws(
      () => createDetachedFileSignature(target, { signingKey: "not a pem", publicKeyId: keys.publicKeyId }),
      /error|invalid|decoder/i,
    );
  } finally {
    rmSync(root, { recursive: true, force: true });
    rmSync(keys.keysDirectory, { recursive: true, force: true });
  }
});

test("container signing hook signs immutable digests and fails closed without credentials", () => {
  const keys = makeTestKeys();
  const root = createFixtureRoot();
  try {
    const digest = `sha256:${"c".repeat(64)}`;
    const record = signContainerImage({
      imageReference: "registry.example/radplan-server:0.1.0",
      imageDigest: digest,
      signingKey: keys.privateKeyPem,
      publicKeyId: keys.publicKeyId,
      signedAt: FIXED_TIME,
    });
    const verified = verifyContainerImageSignature(record, keys.keysDirectory);
    assert.equal(verified.imageDigest, digest);
    assert.equal(verified.imageReference, "registry.example/radplan-server:0.1.0");

    const tampered = { ...record, image: { reference: record.image.reference, digest: `sha256:${"d".repeat(64)}` } };
    assert.throws(() => verifyContainerImageSignature(tampered, keys.keysDirectory), /does not match/);
    assert.throws(
      () => signContainerImage({ imageReference: "radplan-server:0.1.0", imageDigest: "latest", signingKey: keys.privateKeyPem, publicKeyId: keys.publicKeyId }),
      /immutable sha256/,
    );
    assert.throws(
      () => signContainerImage({ imageReference: "radplan-server:0.1.0", imageDigest: digest, signingKey: null, publicKeyId: keys.publicKeyId }),
      /requires injected release credentials/,
    );

    const outputPath = join(root, "container-signature.json");
    const signCli = spawnSync(
      process.execPath,
      [
        join(releaseDirectory, "container-signing-hook.mjs"),
        "sign",
        "--image",
        "registry.example/radplan-server:0.1.0",
        "--digest",
        digest,
        "--signing-key",
        keys.privateKeyPath,
        "--public-key-id",
        keys.publicKeyId,
        "--output",
        outputPath,
      ],
      { encoding: "utf8", env: { ...process.env, RADPLAN_RELEASE_SIGNING_KEY: "", RADPLAN_RELEASE_PUBLIC_KEY_ID: "" } },
    );
    assert.equal(signCli.status, 0, signCli.stderr);
    const verifyCli = spawnSync(
      process.execPath,
      [join(releaseDirectory, "container-signing-hook.mjs"), "verify", outputPath, "--trusted-keys", keys.keysDirectory],
      { encoding: "utf8" },
    );
    assert.equal(verifyCli.status, 0, verifyCli.stderr);

    const missingKeyCli = spawnSync(
      process.execPath,
      [
        join(releaseDirectory, "container-signing-hook.mjs"),
        "sign",
        "--image",
        "registry.example/radplan-server:0.1.0",
        "--digest",
        digest,
        "--public-key-id",
        keys.publicKeyId,
        "--output",
        join(root, "should-not-exist.json"),
      ],
      { encoding: "utf8", env: { ...process.env, RADPLAN_RELEASE_SIGNING_KEY: "", RADPLAN_RELEASE_PUBLIC_KEY_ID: "" } },
    );
    assert.equal(missingKeyCli.status, 1);
    assert.match(missingKeyCli.stderr, /requires injected release credentials/);
    assert.equal(existsSync(join(root, "should-not-exist.json")), false);

    const missingDigestCli = spawnSync(
      process.execPath,
      [join(releaseDirectory, "container-signing-hook.mjs"), "sign", "--image", "radplan-server:0.1.0", "--signing-key", keys.privateKeyPath, "--public-key-id", keys.publicKeyId, "--output", outputPath],
      { encoding: "utf8" },
    );
    assert.equal(missingDigestCli.status, 1);
    assert.match(missingDigestCli.stderr, /Missing --digest/);
  } finally {
    rmSync(root, { recursive: true, force: true });
    rmSync(keys.keysDirectory, { recursive: true, force: true });
  }
});

test("signed release assembly is traceable across manifest, provenance, SBOMs, checksums, gate summary and datasets", async () => {
  const fixture = await prepareReleaseFixture();
  const keys = makeTestKeys();
  try {
    const outputDirectory = join(fixture.root, "release");
    const result = await assembleRelease({
      ...fixture.baseOptions,
      outputDirectory,
      signingKey: keys.privateKeyPem,
      publicKeyId: keys.publicKeyId,
    });
    assert.equal(result.signatureState, "signed");
    assert.equal(result.releaseReady, true);

    const manifest = JSON.parse(readFileSync(join(outputDirectory, "release-manifest.json"), "utf8"));
    assert.equal(manifest.schemaVersion, 1);
    assert.equal(manifest.releaseReady, true);
    assert.deepEqual(manifest.signature, {
      state: "signed",
      algorithm: "ed25519",
      publicKeyId: keys.publicKeyId,
      detachedSignature: "release-manifest.sig.json",
    });
    assert.equal(manifest.version, "0.1.0");
    assert.deepEqual(manifest.source, { commit: "abcdef1234567", ref: "refs/tags/v0.1.0", tag: "v0.1.0" });
    assert.deepEqual(manifest.toolchain, { dotnet: "10.0.405", node: "v22.0.0", pnpm: "12.16.1" });
    assert.deepEqual(manifest.artifacts.map((artifact) => artifact.name), ["server-publish", "web-dist"]);
    const server = manifest.artifacts.find((artifact) => artifact.name === "server-publish");
    const web = manifest.artifacts.find((artifact) => artifact.name === "web-dist");
    assert.equal(server.kind, "server");
    assert.equal(server.type, "file");
    assert.equal(server.path, "artifacts/server-publish");
    assert.deepEqual(server.sboms, ["nuget"]);
    assert.equal(server.sha256, sha256File(join(fixture.root, "inputs/server.bin")));
    assert.equal(web.kind, "web");
    assert.equal(web.type, "directory");
    assert.equal(web.files, 2);
    assert.deepEqual(web.sboms, ["npm"]);
    assert.equal(manifest.datasets.length, 2);
    assert.ok(manifest.datasets.every((dataset) => dataset.releaseEligible === false));
    assert.deepEqual(manifest.evidence.sboms.map((entry) => entry.name), ["nuget", "npm", "container"]);
    assert.deepEqual(manifest.container, {
      image: { reference: "radplan-server:0.1.0", digest: FIXED_CONTAINER_DIGEST },
      baseImage: { reference: "mcr.microsoft.com/dotnet/aspnet:10.0", digest: FIXED_BASE_IMAGE_DIGEST },
      smokeTest: { status: "passed", endpoint: "/health/live" },
      evidence: {
        path: "container-evidence.json",
        sha256: sha256File(join(outputDirectory, "container-evidence.json")),
      },
    });
    for (const entry of [
      manifest.evidence.buildMetadata,
      manifest.evidence.gateSummary,
      manifest.evidence.datasetReferences,
      manifest.evidence.provenance,
      manifest.evidence.checksums,
      ...manifest.evidence.sboms,
    ]) {
      assert.equal(entry.sha256, sha256File(join(outputDirectory, entry.path)), `${entry.path} digest`);
    }

    const checksums = readFileSync(join(outputDirectory, "checksums.sha256"), "utf8");
    assert.match(checksums, new RegExp(`${manifest.evidence.provenance.sha256}  provenance\\.json`));
    assert.match(checksums, /artifacts\/server-publish/);
    assert.match(checksums, /artifacts\/web-dist\/assets\/app\.js/);
    assert.doesNotMatch(checksums, /release-manifest\.json/);

    const provenance = JSON.parse(readFileSync(join(outputDirectory, "provenance.json"), "utf8"));
    assert.equal(provenance.builder.identity, "test-builder");
    assert.equal(provenance.builder.workflow, "Release candidate");
    assert.deepEqual(provenance.inputs.gateSummary, manifest.evidence.gateSummary);
    assert.deepEqual(provenance.artifacts, manifest.artifacts);
    assert.deepEqual(provenance.container, manifest.container);
    assert.deepEqual(provenance.sboms, manifest.evidence.sboms);
    assert.deepEqual(provenance.jobStatuses, fixture.metadata.jobs);

    assert.deepEqual(readdirSync(outputDirectory).sort(), [
      "artifacts",
      "build-metadata.json",
      "checksums.sha256",
      "checksums.sha256.sig.json",
      "container-evidence.json",
      "dataset-references.json",
      "gate-summary.json",
      "provenance.json",
      "release-manifest.json",
      "release-manifest.sig.json",
      "sbom",
    ]);

    const verified = await verifyRelease({ releaseDirectory: outputDirectory, trustedKeysDirectory: keys.keysDirectory });
    assert.equal(verified.verified, true, verified.reasons.join("; "));
    assert.equal(verified.releaseReady, true);
    assert.deepEqual(verified.reasons, []);

    const cli = spawnSync(
      process.execPath,
      [join(releaseDirectory, "verify-release.mjs"), outputDirectory, "--trusted-keys", keys.keysDirectory, "--require-release-ready", "--json"],
      { encoding: "utf8" },
    );
    assert.equal(cli.status, 0, cli.stderr);
    const cliResult = JSON.parse(cli.stdout);
    assert.equal(cliResult.verified, true);
    assert.equal(cliResult.releaseReady, true);

    // Signed candidates cannot be verified without a trusted key store.
    const withoutKeys = await verifyRelease({ releaseDirectory: outputDirectory });
    assert.equal(withoutKeys.verified, false);
    assert.ok(withoutKeys.reasons.some((reason) => /trusted key store/i.test(reason)));
  } finally {
    rmSync(fixture.root, { recursive: true, force: true });
    rmSync(keys.keysDirectory, { recursive: true, force: true });
  }
});

test("unsigned assembly is explicit, integrity-verifiable and never release-ready", async () => {
  const fixture = await prepareReleaseFixture();
  try {
    const outputDirectory = join(fixture.root, "release-unsigned");
    const result = await assembleRelease({ ...fixture.baseOptions, outputDirectory });
    assert.equal(result.signatureState, "unsigned");
    assert.equal(result.releaseReady, false);
    assert.equal(existsSync(join(outputDirectory, "release-manifest.sig.json")), false);
    assert.equal(existsSync(join(outputDirectory, "checksums.sha256.sig.json")), false);

    const manifest = JSON.parse(readFileSync(join(outputDirectory, "release-manifest.json"), "utf8"));
    assert.equal(manifest.releaseReady, false);
    assert.equal(manifest.signature.state, "unsigned");
    assert.match(manifest.signature.reason, /not release-ready/);

    const verified = await verifyRelease({ releaseDirectory: outputDirectory });
    assert.equal(verified.verified, true, verified.reasons.join("; "));
    assert.equal(verified.releaseReady, false);
    assert.equal(verified.signatureState, "unsigned");
    assert.ok(verified.warnings.some((warning) => /unsigned/i.test(warning)));

    const cli = spawnSync(
      process.execPath,
      [join(releaseDirectory, "verify-release.mjs"), outputDirectory, "--require-release-ready", "--json"],
      { encoding: "utf8" },
    );
    assert.equal(cli.status, 1);
    const cliResult = JSON.parse(cli.stdout);
    assert.equal(cliResult.verified, false);
    assert.ok(cliResult.reasons.some((reason) => /--require-release-ready/.test(reason)));

    const plainCli = spawnSync(
      process.execPath,
      [join(releaseDirectory, "verify-release.mjs"), outputDirectory, "--json"],
      { encoding: "utf8" },
    );
    assert.equal(plainCli.status, 0);
    assert.equal(JSON.parse(plainCli.stdout).releaseReady, false);

    await assert.rejects(
      () => assembleRelease({ ...fixture.baseOptions, outputDirectory: join(fixture.root, "release-bad-key-1"), publicKeyId: "test-release" }),
      /configured without a signing key/,
    );
    await assert.rejects(
      () =>
        assembleRelease({
          ...fixture.baseOptions,
          outputDirectory: join(fixture.root, "release-bad-key-2"),
          signingKey: "not-a-pem",
          publicKeyId: "test-release",
        }),
      /Invalid signing key material/,
    );
    const keys = makeTestKeys();
    try {
      await assert.rejects(
        () =>
          assembleRelease({
            ...fixture.baseOptions,
            outputDirectory: join(fixture.root, "release-bad-key-3"),
            signingKey: keys.privateKeyPem,
            publicKeyId: "",
          }),
        /public key id is missing/,
      );
    } finally {
      rmSync(keys.keysDirectory, { recursive: true, force: true });
    }
  } finally {
    rmSync(fixture.root, { recursive: true, force: true });
  }
});

test("assembly fails closed on failed gates, failed jobs, artifact mismatch and missing SBOM without partial output", async () => {
  const keys = makeTestKeys();
  const failedGateFixture = await prepareReleaseFixture({ overall: "failed" });
  try {
    await assert.rejects(
      () =>
        assembleRelease({
          ...failedGateFixture.baseOptions,
          outputDirectory: join(failedGateFixture.root, "release-failed-gates"),
          signingKey: keys.privateKeyPem,
          publicKeyId: keys.publicKeyId,
        }),
      /Gate summary is not passed/,
    );
    assert.equal(existsSync(join(failedGateFixture.root, "release-failed-gates")), false);
    assert.deepEqual(
      readdirSync(failedGateFixture.root).filter((entry) => entry.includes("staging")),
      [],
    );
  } finally {
    rmSync(failedGateFixture.root, { recursive: true, force: true });
  }

  const failedJobFixture = await prepareReleaseFixture({
    jobs: [
      { name: "gates", status: "executed" },
      { name: "container", status: "failed", reason: "image build failed" },
    ],
  });
  try {
    await assert.rejects(
      () =>
        assembleRelease({
          ...failedJobFixture.baseOptions,
          outputDirectory: join(failedJobFixture.root, "release-failed-job"),
          signingKey: keys.privateKeyPem,
          publicKeyId: keys.publicKeyId,
        }),
      /records failed job\(s\): container/,
    );
  } finally {
    rmSync(failedJobFixture.root, { recursive: true, force: true });
  }

  const tamperedFixture = await prepareReleaseFixture();
  try {
    writeFileSync(join(tamperedFixture.root, "inputs/server.bin"), "tampered-bytes\n");
    await assert.rejects(
      () =>
        assembleRelease({
          ...tamperedFixture.baseOptions,
          outputDirectory: join(tamperedFixture.root, "release-tampered"),
          signingKey: keys.privateKeyPem,
          publicKeyId: keys.publicKeyId,
        }),
      /Artifact 'server-publish' (size|SHA-256) mismatch/,
    );
    assert.equal(existsSync(join(tamperedFixture.root, "release-tampered")), false);
  } finally {
    rmSync(tamperedFixture.root, { recursive: true, force: true });
  }

  const missingSbomFixture = await prepareReleaseFixture();
  try {
    rmSync(join(missingSbomFixture.sbomDir, "sbom-npm.cdx.json"));
    await assert.rejects(
      () =>
        assembleRelease({
          ...missingSbomFixture.baseOptions,
          outputDirectory: join(missingSbomFixture.root, "release-missing-sbom"),
          signingKey: keys.privateKeyPem,
          publicKeyId: keys.publicKeyId,
        }),
      /npm SBOM not found/,
    );
    assert.equal(existsSync(join(missingSbomFixture.root, "release-missing-sbom")), false);
  } finally {
    rmSync(missingSbomFixture.root, { recursive: true, force: true });
  }

  const unrecordedFixture = await prepareReleaseFixture();
  try {
    const strayArtifact = join(unrecordedFixture.root, "inputs/stray.bin");
    writeFileSync(strayArtifact, "stray\n");
    await assert.rejects(
      () =>
        assembleRelease({
          ...unrecordedFixture.baseOptions,
          outputDirectory: join(unrecordedFixture.root, "release-stray"),
          artifacts: [
            ...unrecordedFixture.artifactObjects,
            { kind: "other", name: "stray-artifact", sourcePath: strayArtifact },
          ],
          signingKey: keys.privateKeyPem,
          publicKeyId: keys.publicKeyId,
        }),
      /Artifact 'stray-artifact' is not recorded in build metadata/,
    );
    await assert.rejects(
      () =>
        assembleRelease({
          ...unrecordedFixture.baseOptions,
          outputDirectory: join(unrecordedFixture.root, "release-wrong-kind"),
          artifacts: [{ ...unrecordedFixture.artifactObjects[0], kind: "web" }],
          signingKey: keys.privateKeyPem,
          publicKeyId: keys.publicKeyId,
        }),
      /kind mismatch/,
    );

    const existingDirectory = join(unrecordedFixture.root, "release-existing");
    mkdirSync(existingDirectory);
    writeFileSync(join(existingDirectory, "marker.txt"), "old\n");
    await assert.rejects(
      () =>
        assembleRelease({
          ...unrecordedFixture.baseOptions,
          outputDirectory: existingDirectory,
          signingKey: keys.privateKeyPem,
          publicKeyId: keys.publicKeyId,
        }),
      /already exists/,
    );
    const overwritten = await assembleRelease({
      ...unrecordedFixture.baseOptions,
      outputDirectory: existingDirectory,
      overwrite: true,
      signingKey: keys.privateKeyPem,
      publicKeyId: keys.publicKeyId,
    });
    assert.equal(overwritten.releaseReady, true);
    assert.equal(existsSync(join(existingDirectory, "marker.txt")), false);
    assert.equal(existsSync(join(existingDirectory, "release-manifest.json")), true);
  } finally {
    rmSync(unrecordedFixture.root, { recursive: true, force: true });
    rmSync(keys.keysDirectory, { recursive: true, force: true });
  }
});

test("verification rejects tampered artifacts, signatures, checksums, evidence files and stray files", async () => {
  const fixture = await prepareReleaseFixture();
  const keys = makeTestKeys();
  try {
    const outputDirectory = join(fixture.root, "release");
    await assembleRelease({
      ...fixture.baseOptions,
      outputDirectory,
      signingKey: keys.privateKeyPem,
      publicKeyId: keys.publicKeyId,
    });

    const copyAndVerify = async (name, mutate) => {
      const directory = join(fixture.root, `verify-${name}`);
      cpSync(outputDirectory, directory, { recursive: true });
      mutate(directory);
      return await verifyRelease({ releaseDirectory: directory, trustedKeysDirectory: keys.keysDirectory });
    };

    const artifactTamper = await copyAndVerify("artifact", (directory) => {
      writeFileSync(join(directory, "artifacts/server-publish"), "tampered-bundle-artifact\n");
    });
    assert.equal(artifactTamper.verified, false);
    assert.ok(artifactTamper.reasons.some((reason) => /SHA-256 mismatch/.test(reason)));

    const manifestTamper = await copyAndVerify("manifest", (directory) => {
      const manifestPath = join(directory, "release-manifest.json");
      const manifest = JSON.parse(readFileSync(manifestPath, "utf8"));
      manifest.version = "9.9.9";
      writeFileSync(manifestPath, `${JSON.stringify(manifest, null, 2)}\n`);
    });
    assert.equal(manifestTamper.verified, false);
    assert.ok(manifestTamper.reasons.some((reason) => /Manifest signature verification failed/.test(reason)));

    const missingSignature = await copyAndVerify("missing-sig", (directory) => {
      rmSync(join(directory, "release-manifest.sig.json"));
    });
    assert.equal(missingSignature.verified, false);
    assert.ok(missingSignature.reasons.some((reason) => /Detached manifest signature file is missing/.test(reason)));

    const forgedSignature = await copyAndVerify("forged-sig", (directory) => {
      const signaturePath = join(directory, "release-manifest.sig.json");
      const record = JSON.parse(readFileSync(signaturePath, "utf8"));
      record.signature = Buffer.alloc(64, 3).toString("base64");
      writeFileSync(signaturePath, `${JSON.stringify(record, null, 2)}\n`);
    });
    assert.equal(forgedSignature.verified, false);
    assert.ok(forgedSignature.reasons.some((reason) => /does not match/.test(reason)));

    const unknownKeysDirectory = join(fixture.root, "unknown-keys");
    mkdirSync(unknownKeysDirectory, { recursive: true });
    const unknownKey = await verifyRelease({ releaseDirectory: outputDirectory, trustedKeysDirectory: unknownKeysDirectory });
    assert.equal(unknownKey.verified, false);
    assert.ok(unknownKey.reasons.some((reason) => /not pinned in the trusted key store/.test(reason)));

    const missingProvenance = await copyAndVerify("missing-provenance", (directory) => {
      rmSync(join(directory, "provenance.json"));
    });
    assert.equal(missingProvenance.verified, false);
    assert.ok(missingProvenance.reasons.some((reason) => /Provenance file is missing/.test(reason)));

    const gateSummaryTamper = await copyAndVerify("gate-summary", (directory) => {
      const path = join(directory, "gate-summary.json");
      const summary = JSON.parse(readFileSync(path, "utf8"));
      summary.overall = "failed";
      summary.failureReasons = ["dotnet-build: tampered"];
      writeFileSync(path, `${JSON.stringify(summary, null, 2)}\n`);
    });
    assert.equal(gateSummaryTamper.verified, false);
    assert.ok(gateSummaryTamper.reasons.some((reason) => /Gate summary SHA-256 mismatch/.test(reason)));
    assert.ok(gateSummaryTamper.reasons.some((reason) => /Gate summary is not passed/.test(reason)));

    const sbomTamper = await copyAndVerify("sbom", (directory) => {
      const path = join(directory, "sbom/sbom-npm.cdx.json");
      const sbom = JSON.parse(readFileSync(path, "utf8"));
      sbom.components = [];
      writeFileSync(path, `${JSON.stringify(sbom, null, 2)}\n`);
    });
    assert.equal(sbomTamper.verified, false);
    assert.ok(sbomTamper.reasons.some((reason) => /npm SBOM SHA-256 mismatch/.test(reason)));

    const strayFile = await copyAndVerify("stray", (directory) => {
      writeFileSync(join(directory, "artifacts/injected.txt"), "injected\n");
    });
    assert.equal(strayFile.verified, false);
    assert.ok(strayFile.reasons.some((reason) => /not covered by checksums\.sha256: artifacts\/injected\.txt/.test(reason)));

    const checksumTamper = await copyAndVerify("checksums", (directory) => {
      const path = join(directory, "checksums.sha256");
      const content = readFileSync(path, "utf8").split("\n");
      content[0] = `${"0".repeat(64)}  provenance.json`;
      writeFileSync(path, content.join("\n"));
    });
    assert.equal(checksumTamper.verified, false);
    assert.ok(checksumTamper.reasons.some((reason) => /Checksums file SHA-256 mismatch|Checksum mismatch for/.test(reason)));
  } finally {
    rmSync(fixture.root, { recursive: true, force: true });
    rmSync(keys.keysDirectory, { recursive: true, force: true });
  }
});

test("verification detects traceability mismatches between manifest, build metadata, provenance and dataset references", async () => {
  const fixture = await prepareReleaseFixture();
  try {
    const outputDirectory = join(fixture.root, "release-unsigned");
    await assembleRelease({ ...fixture.baseOptions, outputDirectory });

    // Manifest is not signed here, so edits stay checksum-consistent and exercise cross-checks.
    const manifestPath = join(outputDirectory, "release-manifest.json");
    const original = readFileSync(manifestPath, "utf8");

    const mutateManifest = async (name, mutate) => {
      const manifest = JSON.parse(original);
      mutate(manifest);
      writeFileSync(manifestPath, `${JSON.stringify(manifest, null, 2)}\n`);
      return await verifyRelease({ releaseDirectory: outputDirectory });
    };

    const sourceMismatch = await mutateManifest("source", (manifest) => {
      manifest.source.commit = "deadbeef";
    });
    assert.equal(sourceMismatch.verified, false);
    assert.ok(sourceMismatch.reasons.some((reason) => /Manifest source does not match build metadata source/.test(reason)));
    assert.ok(sourceMismatch.reasons.some((reason) => /Provenance source does not match the manifest/.test(reason)));

    const datasetMismatch = await mutateManifest("datasets", (manifest) => {
      manifest.datasets[0].releaseEligible = true;
    });
    assert.equal(datasetMismatch.verified, false);
    assert.ok(datasetMismatch.reasons.some((reason) => /Manifest dataset references do not match dataset-references\.json/.test(reason)));

    const artifactMismatch = await mutateManifest("artifact", (manifest) => {
      manifest.artifacts[0].sha256 = "f".repeat(64);
    });
    assert.equal(artifactMismatch.verified, false);
    assert.ok(artifactMismatch.reasons.some((reason) => /Manifest artifact 'server-publish' sha256 does not match build metadata/.test(reason)));
    assert.ok(artifactMismatch.reasons.some((reason) => /Artifact 'server-publish' SHA-256 mismatch/.test(reason)));

    const schemaMismatch = await mutateManifest("schema", (manifest) => {
      manifest.evidence.provenance.sha256 = "e".repeat(64);
    });
    assert.equal(schemaMismatch.verified, false);
    assert.ok(schemaMismatch.reasons.some((reason) => /Provenance SHA-256 mismatch/.test(reason)));

    writeFileSync(manifestPath, original);
    const restored = await verifyRelease({ releaseDirectory: outputDirectory });
    assert.equal(restored.verified, true, restored.reasons.join("; "));
  } finally {
    rmSync(fixture.root, { recursive: true, force: true });
  }
});

test("manifest, provenance and dataset-reference validators reject malformed evidence", async () => {
  const fixture = await prepareReleaseFixture();
  try {
    const outputDirectory = join(fixture.root, "release");
    await assembleRelease({ ...fixture.baseOptions, outputDirectory });
    const manifest = JSON.parse(readFileSync(join(outputDirectory, "release-manifest.json"), "utf8"));
    const provenance = JSON.parse(readFileSync(join(outputDirectory, "provenance.json"), "utf8"));
    const references = JSON.parse(readFileSync(join(outputDirectory, "dataset-references.json"), "utf8"));

    const rejectManifest = (mutate, pattern) => {
      const copy = structuredClone(manifest);
      mutate(copy);
      assert.throws(() => validateReleaseManifest(copy), pattern);
    };
    rejectManifest((value) => {
      value.schemaVersion = 2;
    }, /schemaVersion must be 1/);
    rejectManifest((value) => {
      value.releaseReady = true;
    }, /unsigned manifest must declare releaseReady false/);
    rejectManifest((value) => {
      delete value.evidence.gateSummary;
    }, /evidence\.gateSummary/);
    rejectManifest((value) => {
      value.signature = {
        state: "signed",
        algorithm: "rsa",
        publicKeyId: "bad key!",
        detachedSignature: "release-manifest.sig.json",
      };
    }, /signature\.algorithm must be 'ed25519'|signature\.publicKeyId is required/);
    rejectManifest((value) => {
      value.artifacts.push(structuredClone(value.artifacts[0]));
    }, /artifacts\[2\]\.name is duplicated/);
    rejectManifest((value) => {
      delete value.container;
    }, /container must bind the built image digest/);
    rejectManifest((value) => {
      value.container.image.digest = "latest";
    }, /container\.image\.digest must be sha256/);
    rejectManifest((value) => {
      value.container.smokeTest.status = "skipped";
    }, /container\.smokeTest must record status 'passed'/);

    const rejectProvenance = (mutate, pattern) => {
      const copy = structuredClone(provenance);
      mutate(copy);
      assert.throws(() => validateProvenance(copy), pattern);
    };
    rejectProvenance((value) => {
      value.schemaVersion = 7;
    }, /schemaVersion must be 1/);
    rejectProvenance((value) => {
      delete value.builder.identity;
    }, /builder\.identity is required/);
    rejectProvenance((value) => {
      value.inputs.gateSummary.sha256 = "not-a-sha";
    }, /inputs\.gateSummary\.sha256 must be a lowercase SHA-256/);
    rejectProvenance((value) => {
      delete value.container;
    }, /container must bind the built image digest/);

    const rejectReferences = (mutate, pattern) => {
      const copy = structuredClone(references);
      mutate(copy);
      assert.throws(() => validateDatasetReferences(copy), pattern);
    };
    rejectReferences((value) => {
      value.schemaVersion = 0;
    }, /schemaVersion must be 1/);
    rejectReferences((value) => {
      value.datasets[0].releaseEligible = "yes";
    }, /releaseEligible must be boolean/);

    assert.equal(canonicalJson(manifest), canonicalJson(JSON.parse(JSON.stringify(manifest))));
  } finally {
    rmSync(fixture.root, { recursive: true, force: true });
  }
});

test("desktop installer manifests remain compatible and can be carried in the release bundle", async () => {
  const keys = makeTestKeys();
  const root = createFixtureRoot();
  try {
    const desktopDirectory = join(root, "inputs/windows-x64");
    mkdirSync(desktopDirectory, { recursive: true });
    const installerPath = join(desktopDirectory, "RadPlanStudio-0.1.0-windows-x64.exe");
    writeFileSync(installerPath, "synthetic-installer-binary\n");
    const desktopManifest = createManifest({
      version: "0.1.0",
      platform: "windows-x64",
      artifact: installerPath,
      signatureStatus: "verified",
      generatedAt: FIXED_TIME,
      signingKey: keys.privateKeyPem,
      publicKeyId: keys.publicKeyId,
    });
    const manifestFile = join(desktopDirectory, "RadPlanStudio-0.1.0-windows-x64.exe.manifest.json");
    writeFileSync(manifestFile, `${JSON.stringify(desktopManifest, null, 2)}\n`);

    const standaloneVerification = spawnSync(
      process.execPath,
      [
        join(repositoryRoot, "deployment/desktop-installers/verify-artifact-manifest.mjs"),
        manifestFile,
        "--trusted-keys",
        keys.keysDirectory,
      ],
      { encoding: "utf8" },
    );
    assert.equal(standaloneVerification.status, 0, standaloneVerification.stderr);

    const fixture = await prepareReleaseFixture({
      root,
      artifacts: [
        { name: "server-publish", kind: "server", path: "inputs/server.bin" },
        { name: "web-dist", kind: "web", path: "inputs/web-dist" },
        { name: "desktop-windows-package", kind: "desktop", path: "inputs/windows-x64" },
      ],
      artifactObjects: [
        { kind: "server", name: "server-publish", sourcePath: join(root, "inputs/server.bin") },
        { kind: "web", name: "web-dist", sourcePath: join(root, "inputs/web-dist") },
        { kind: "desktop", name: "desktop-windows-package", sourcePath: desktopDirectory },
      ],
      artifactSpecs: [],
    });
    const outputDirectory = join(root, "release-desktop");
    await assembleRelease({
      ...fixture.baseOptions,
      outputDirectory,
      signingKey: keys.privateKeyPem,
      publicKeyId: keys.publicKeyId,
    });
    const manifest = JSON.parse(readFileSync(join(outputDirectory, "release-manifest.json"), "utf8"));
    const desktop = manifest.artifacts.find((artifact) => artifact.name === "desktop-windows-package");
    assert.equal(desktop.platform, "windows-x64");
    assert.equal(desktop.kind, "desktop");
    assert.deepEqual(desktop.sboms, ["nuget", "npm"]);
    assert.equal(
      existsSync(join(outputDirectory, "artifacts/desktop-windows-package/RadPlanStudio-0.1.0-windows-x64.exe.manifest.json")),
      true,
    );

    const verified = await verifyRelease({ releaseDirectory: outputDirectory, trustedKeysDirectory: keys.keysDirectory });
    assert.equal(verified.verified, true, verified.reasons.join("; "));
    assert.equal(verified.releaseReady, true);
  } finally {
    rmSync(root, { recursive: true, force: true });
    rmSync(keys.keysDirectory, { recursive: true, force: true });
  }
});

test("container image evidence binds the bundle to the built digest and fails closed on mismatches", async () => {
  const keys = makeTestKeys();
  try {
    // Missing evidence path is rejected before any bundle is written.
    const missingEvidence = await prepareReleaseFixture();
    try {
      const { containerEvidencePath: _ignored, ...withoutEvidence } = missingEvidence.baseOptions;
      await assert.rejects(
        () =>
          assembleRelease({
            ...withoutEvidence,
            outputDirectory: join(missingEvidence.root, "release-no-evidence"),
            signingKey: keys.privateKeyPem,
            publicKeyId: keys.publicKeyId,
          }),
        /containerEvidencePath is required/,
      );
      assert.equal(existsSync(join(missingEvidence.root, "release-no-evidence")), false);
    } finally {
      rmSync(missingEvidence.root, { recursive: true, force: true });
    }

    // The container job must be recorded as executed: a skipped/failed container job cannot
    // silently ship a container SBOM without a built image.
    const skippedContainer = await prepareReleaseFixture({
      jobs: [
        { name: "gates", status: "executed" },
        { name: "container", status: "not_available", reason: "container job did not run" },
      ],
    });
    try {
      await assert.rejects(
        () =>
          assembleRelease({
            ...skippedContainer.baseOptions,
            outputDirectory: join(skippedContainer.root, "release-no-container"),
            signingKey: keys.privateKeyPem,
            publicKeyId: keys.publicKeyId,
          }),
        /Container job is not recorded as executed/,
      );
    } finally {
      rmSync(skippedContainer.root, { recursive: true, force: true });
    }

    // Evidence for another version, commit or run cannot be replayed into this candidate.
    const mismatchedVersion = await prepareReleaseFixture();
    try {
      writeFileSync(mismatchedVersion.containerEvidencePath, JSON.stringify(makeContainerEvidence("9.9.9")));
      await assert.rejects(
        () =>
          assembleRelease({
            ...mismatchedVersion.baseOptions,
            outputDirectory: join(mismatchedVersion.root, "release-wrong-version"),
            signingKey: keys.privateKeyPem,
            publicKeyId: keys.publicKeyId,
          }),
        /Container image evidence version mismatch/,
      );
    } finally {
      rmSync(mismatchedVersion.root, { recursive: true, force: true });
    }

    const mismatchedCommit = await prepareReleaseFixture();
    try {
      writeFileSync(
        mismatchedCommit.containerEvidencePath,
        JSON.stringify(makeContainerEvidence("0.1.0", { commit: "deadbeef1234" })),
      );
      await assert.rejects(
        () =>
          assembleRelease({
            ...mismatchedCommit.baseOptions,
            outputDirectory: join(mismatchedCommit.root, "release-wrong-commit"),
            signingKey: keys.privateKeyPem,
            publicKeyId: keys.publicKeyId,
          }),
        /Container image evidence commit deadbeef1234 does not match build metadata source commit/,
      );
    } finally {
      rmSync(mismatchedCommit.root, { recursive: true, force: true });
    }

    // A container SBOM generated for a different image digest is rejected instead of being
    // re-labelled during assembly.
    const mismatchedSbom = await prepareReleaseFixture();
    try {
      const otherEvidence = makeContainerEvidence("0.1.0", {
        image: { reference: "radplan-server:0.1.0", digest: `sha256:${"b".repeat(64)}` },
      });
      writeSbomBundle(
        mismatchedSbom.sbomDir,
        buildSbomBundle({
          version: "0.1.0",
          generatedAt: FIXED_TIME,
          pnpmLockContent: pnpmLockFixture,
          nugetPackageList: nugetListFixture,
          containerEvidence: otherEvidence,
          kinds: ["container"],
        }),
      );
      await assert.rejects(
        () =>
          assembleRelease({
            ...mismatchedSbom.baseOptions,
            outputDirectory: join(mismatchedSbom.root, "release-wrong-sbom"),
            signingKey: keys.privateKeyPem,
            publicKeyId: keys.publicKeyId,
          }),
        /Container SBOM root purl .* does not match the recorded image digest/,
      );
      assert.equal(existsSync(join(mismatchedSbom.root, "release-wrong-sbom")), false);
    } finally {
      rmSync(mismatchedSbom.root, { recursive: true, force: true });
    }

    // Verification detects tampered container evidence and a mismatched manifest binding.
    const tamperedFixture = await prepareReleaseFixture();
    try {
      const outputDirectory = join(tamperedFixture.root, "release");
      await assembleRelease({ ...tamperedFixture.baseOptions, outputDirectory });
      const evidenceCopy = join(tamperedFixture.root, "verify-container-evidence");
      cpSync(outputDirectory, evidenceCopy, { recursive: true });
      const evidencePath = join(evidenceCopy, "container-evidence.json");
      const evidence = JSON.parse(readFileSync(evidencePath, "utf8"));
      evidence.image.digest = `sha256:${"c".repeat(64)}`;
      writeFileSync(evidencePath, `${JSON.stringify(evidence, null, 2)}\n`);
      const tamperedEvidence = await verifyRelease({ releaseDirectory: evidenceCopy });
      assert.equal(tamperedEvidence.verified, false);
      assert.ok(tamperedEvidence.reasons.some((reason) => /Container image evidence SHA-256 mismatch/.test(reason)));

      const manifestCopy = join(tamperedFixture.root, "verify-container-manifest");
      cpSync(outputDirectory, manifestCopy, { recursive: true });
      const manifestPath = join(manifestCopy, "release-manifest.json");
      const manifest = JSON.parse(readFileSync(manifestPath, "utf8"));
      manifest.container.image.digest = `sha256:${"d".repeat(64)}`;
      writeFileSync(manifestPath, `${JSON.stringify(manifest, null, 2)}\n`);
      const tamperedManifest = await verifyRelease({ releaseDirectory: manifestCopy });
      assert.equal(tamperedManifest.verified, false);
      assert.ok(
        tamperedManifest.reasons.some((reason) => /Container SBOM root purl .* does not match the manifest image digest/.test(reason)),
      );
      assert.ok(
        tamperedManifest.reasons.some((reason) => /Container evidence image does not match the manifest container binding/.test(reason)),
      );
      assert.ok(tamperedManifest.reasons.some((reason) => /Provenance container binding does not match the manifest/.test(reason)));
    } finally {
      rmSync(tamperedFixture.root, { recursive: true, force: true });
    }
  } finally {
    rmSync(keys.keysDirectory, { recursive: true, force: true });
  }
});
