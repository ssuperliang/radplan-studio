import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import { mkdirSync, mkdtempSync, readFileSync, rmSync, symlinkSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";
import {
  createBuildMetadata,
  describeArtifact,
  sha256File,
  sha256Tree,
  validateBuildMetadata,
} from "../build-metadata.mjs";
import { digestPath } from "../digest.mjs";

const toolDirectory = fileURLToPath(new URL("../", import.meta.url));
const repositoryRoot = resolve(toolDirectory, "../..");

async function withTempDirectory(prefix, callback) {
  const directory = mkdtempSync(join(tmpdir(), prefix));
  try {
    return await callback(directory);
  } finally {
    rmSync(directory, { recursive: true, force: true });
  }
}

function independentTreeDigest(root, files) {
  const hash = createHash("sha256");
  const sorted = [...files].sort((left, right) => (left < right ? -1 : left > right ? 1 : 0));
  for (const relativePath of sorted) {
    const bytes = readFileSync(join(root, relativePath));
    hash.update(`${relativePath}\0${bytes.length}\0${createHash("sha256").update(bytes).digest("hex")}\n`);
  }

  return hash.digest("hex");
}

function createFixture(root) {
  mkdirSync(join(root, "fixtures"), { recursive: true });
  writeFileSync(join(root, "global.json"), '{"sdk":{"version":"10.0.100"}}\n');
  writeFileSync(join(root, "pnpm-lock.yaml"), "lockfileVersion: '9.0'\n");
  writeFileSync(join(root, "fixtures", "server.bin"), Buffer.from("server-artifact"));
  mkdirSync(join(root, "fixtures", "web", "assets"), { recursive: true });
  writeFileSync(join(root, "fixtures", "web", "index.html"), "<html>ok</html>");
  writeFileSync(join(root, "fixtures", "web", "assets", "app.js"), "console.log('ok');\n");
}

test("file and directory digests match independent SHA-256 recomputation", async () => {
  await withTempDirectory("radplan-digest-", async (root) => {
    createFixture(root);

    const fileDigest = await sha256File(join(root, "fixtures", "server.bin"));
    assert.equal(
      fileDigest,
      createHash("sha256").update(Buffer.from("server-artifact")).digest("hex"),
    );

    const tree = await sha256Tree(join(root, "fixtures", "web"));
    assert.equal(tree.files, 2);
    assert.equal(tree.size, Buffer.byteLength("<html>ok</html>") + Buffer.byteLength("console.log('ok');\n"));
    assert.equal(
      tree.sha256,
      independentTreeDigest(join(root, "fixtures", "web"), ["index.html", "assets/app.js"]),
    );

    const describedFile = await describeArtifact(join(root, "fixtures", "server.bin"));
    assert.deepEqual(describedFile, {
      type: "file",
      size: Buffer.byteLength("server-artifact"),
      sha256: fileDigest,
      files: 1,
    });

    const describedDirectory = await describeArtifact(join(root, "fixtures", "web"));
    assert.deepEqual(describedDirectory, {
      type: "directory",
      size: tree.size,
      sha256: tree.sha256,
      files: 2,
    });
  });
});

test("tree digest is independent of creation order and changes with content or path", async () => {
  await withTempDirectory("radplan-tree-a-", async (first) => {
    await withTempDirectory("radplan-tree-b-", async (second) => {
      mkdirSync(join(first, "nested"), { recursive: true });
      writeFileSync(join(first, "a.txt"), "alpha");
      writeFileSync(join(first, "nested", "b.txt"), "beta");

      // Created in reverse order under a different absolute path.
      mkdirSync(join(second, "nested"), { recursive: true });
      writeFileSync(join(second, "nested", "b.txt"), "beta");
      writeFileSync(join(second, "a.txt"), "alpha");

      const baseline = await sha256Tree(first);
      assert.equal((await sha256Tree(second)).sha256, baseline.sha256);

      writeFileSync(join(second, "nested", "b.txt"), "beta!");
      assert.notEqual((await sha256Tree(second)).sha256, baseline.sha256);

      writeFileSync(join(second, "nested", "b.txt"), "beta");
      mkdirSync(join(second, "renamed"), { recursive: true });
      writeFileSync(join(second, "renamed", "b.txt"), "beta");
      rmSync(join(second, "nested"), { recursive: true });
      assert.notEqual((await sha256Tree(second)).sha256, baseline.sha256);
    });
  });
});

test("createBuildMetadata records source, lockfiles, toolchain, artifacts and jobs", async () => {
  await withTempDirectory("radplan-metadata-", async (root) => {
    createFixture(root);
    const metadata = await createBuildMetadata({
      root,
      commit: "ABCDEF1234567",
      ref: "refs/tags/v0.1.0",
      tag: "v0.1.0",
      version: "0.1.0",
      workflow: "Release candidate",
      runId: "123456",
      runAttempt: "2",
      generatedAt: "2026-12-31T00:00:00.000Z",
      toolchain: { dotnet: "10.0.405", node: "22.22.3", pnpm: "12.16.1" },
      artifacts: [
        { name: "web-dist", kind: "web", path: "fixtures/web" },
        { name: "server-publish", kind: "server", path: "fixtures/server.bin" },
      ],
      jobs: [
        { name: "node", status: "executed" },
        { name: "native", status: "not_available", reason: "no native sources" },
        { name: "desktop-windows", status: "failed", reason: "missing signing certificate" },
      ],
    });

    assert.equal(metadata.schemaVersion, 1);
    assert.equal(metadata.generatedAt, "2026-12-31T00:00:00.000Z");
    assert.deepEqual(metadata.source, { commit: "abcdef1234567", ref: "refs/tags/v0.1.0", tag: "v0.1.0" });
    assert.equal(metadata.version, "0.1.0");
    assert.deepEqual(metadata.workflow, { name: "Release candidate", runId: "123456", runAttempt: 2 });
    assert.deepEqual(metadata.toolchain, { dotnet: "10.0.405", node: "22.22.3", pnpm: "12.16.1" });
    assert.deepEqual(Object.keys(metadata.lockfiles), ["global.json", "pnpm-lock.yaml"]);
    assert.equal(metadata.lockfiles["global.json"].sha256, await sha256File(join(root, "global.json")));
    assert.deepEqual(
      metadata.artifacts.map((artifact) => artifact.name),
      ["server-publish", "web-dist"],
    );
    assert.equal(metadata.artifacts.find((artifact) => artifact.name === "server-publish").type, "file");
    assert.equal(metadata.artifacts.find((artifact) => artifact.name === "web-dist").type, "directory");
    assert.deepEqual(
      metadata.jobs.map((job) => job.name),
      ["desktop-windows", "native", "node"],
    );
    assert.equal(validateBuildMetadata(metadata), true);
    assert.doesNotThrow(() => validateBuildMetadata(JSON.parse(JSON.stringify(metadata))));
  });
});

test("createBuildMetadata rejects invalid or incomplete inputs", async () => {
  await withTempDirectory("radplan-metadata-invalid-", async (root) => {
    createFixture(root);
    const base = {
      root,
      commit: "abcdef1",
      ref: "refs/heads/main",
      workflow: "Release candidate",
      artifacts: [{ name: "server", kind: "server", path: "fixtures/server.bin" }],
    };

    await assert.rejects(createBuildMetadata({ ...base, commit: "not-a-sha" }), /commit must be/);
    await assert.rejects(createBuildMetadata({ ...base, ref: " " }), /ref is required/);
    await assert.rejects(createBuildMetadata({ ...base, workflow: "" }), /workflow is required/);
    await assert.rejects(createBuildMetadata({ ...base, generatedAt: "yesterday" }), /generatedAt must be/);
    await assert.rejects(createBuildMetadata({ ...base, lockfiles: ["missing.lock"] }), /Lockfile not found/);
    await assert.rejects(createBuildMetadata({ ...base, artifacts: [] }), /At least one artifact is required/);
    await assert.rejects(
      createBuildMetadata({ ...base, artifacts: [{ name: "server", kind: "server", path: "fixtures/missing.bin" }] }),
      /Artifact path does not exist/,
    );
    await assert.rejects(
      createBuildMetadata({
        ...base,
        artifacts: [
          { name: "server", kind: "server", path: "fixtures/server.bin" },
          { name: "server", kind: "server", path: "fixtures/server.bin" },
        ],
      }),
      /Duplicate artifact name/,
    );
    await assert.rejects(
      createBuildMetadata({ ...base, jobs: [{ name: "native", status: "not_available" }] }),
      /requires a reason/,
    );
    await assert.rejects(
      createBuildMetadata({ ...base, jobs: [{ name: "native", status: "unknown" }] }),
      /status must be one of/,
    );
  });
});

test("validateBuildMetadata rejects tampered, incomplete or duplicate evidence", () => {
  const metadata = {
    schemaVersion: 1,
    application: "RadPlan Studio",
    generatedAt: "2026-12-31T00:00:00.000Z",
    source: { commit: "abcdef1", ref: "main", tag: null },
    version: null,
    workflow: { name: "Release candidate", runId: null, runAttempt: null },
    toolchain: {},
    lockfiles: { "global.json": { sha256: "a".repeat(64), size: 1 } },
    artifacts: [
      { name: "server", kind: "server", type: "file", size: 1, sha256: "b".repeat(64), files: 1 },
    ],
    jobs: [{ name: "dotnet", status: "executed" }],
  };

  assert.equal(validateBuildMetadata(metadata), true);

  const tamperedHash = structuredClone(metadata);
  tamperedHash.artifacts[0].sha256 = "not-hex";
  assert.throws(() => validateBuildMetadata(tamperedHash), /sha256 must be a lowercase SHA-256/);

  const missingArtifacts = structuredClone(metadata);
  missingArtifacts.artifacts = [];
  assert.throws(() => validateBuildMetadata(missingArtifacts), /at least one artifact/);

  const duplicateJobs = structuredClone(metadata);
  duplicateJobs.jobs.push({ name: "dotnet", status: "executed" });
  assert.throws(() => validateBuildMetadata(duplicateJobs), /duplicates dotnet/);

  const failedWithoutReason = structuredClone(metadata);
  failedWithoutReason.jobs.push({ name: "desktop", status: "failed" });
  assert.throws(() => validateBuildMetadata(failedWithoutReason), /reason is required/);

  assert.throws(() => validateBuildMetadata(null), /must be an object/);
});

test("build-metadata CLI writes validated evidence and fails closed on bad arguments", async () => {
  await withTempDirectory("radplan-cli-", async (root) => {
    createFixture(root);
    const output = join(root, "out", "build-metadata.json");
    const result = spawnSync(
      process.execPath,
      [
        join(toolDirectory, "build-metadata.mjs"),
        "--root",
        root,
        "--output",
        output,
        "--commit",
        "abcdef1234567",
        "--ref",
        "refs/tags/v0.1.0",
        "--tag",
        "v0.1.0",
        "--version",
        "0.1.0",
        "--workflow",
        "Release candidate",
        "--generated-at",
        "2026-12-31T00:00:00.000Z",
        "--tool",
        "node=22.22.3",
        "--artifact",
        "server:server-publish=fixtures/server.bin",
        "--artifact",
        "web:web-dist=fixtures/web",
        "--job",
        "node=executed",
        "--job",
        "native=not_available=no native sources yet",
      ],
      { encoding: "utf8" },
    );

    assert.equal(result.status, 0, result.stderr);
    const metadata = JSON.parse(readFileSync(output, "utf8"));
    assert.equal(validateBuildMetadata(metadata), true);
    assert.equal(metadata.source.tag, "v0.1.0");
    assert.equal(metadata.jobs.find((job) => job.name === "native").reason, "no native sources yet");
    assert.equal(metadata.artifacts.length, 2);

    const missingArtifact = spawnSync(
      process.execPath,
      [
        join(toolDirectory, "build-metadata.mjs"),
        "--root",
        root,
        "--output",
        join(root, "bad.json"),
        "--commit",
        "abcdef1",
        "--ref",
        "main",
        "--workflow",
        "Release candidate",
        "--artifact",
        "server:server=fixtures/does-not-exist.bin",
      ],
      { encoding: "utf8" },
    );
    assert.notEqual(missingArtifact.status, 0);
    assert.match(missingArtifact.stderr, /Artifact path does not exist/);

    const unknownFlag = spawnSync(
      process.execPath,
      [join(toolDirectory, "build-metadata.mjs"), "--output", "x.json", "--bogus", "value"],
      { encoding: "utf8" },
    );
    assert.notEqual(unknownFlag.status, 0);
    assert.match(unknownFlag.stderr, /Unknown argument/);
  });
});

test("digest CLI prints the deterministic tree digest", async () => {
  await withTempDirectory("radplan-digest-cli-", async (root) => {
    mkdirSync(join(root, "one"), { recursive: true });
    mkdirSync(join(root, "two"), { recursive: true });
    writeFileSync(join(root, "one", "a.txt"), "same");
    writeFileSync(join(root, "two", "a.txt"), "same");

    const first = spawnSync(process.execPath, [join(toolDirectory, "digest.mjs"), join(root, "one")], {
      encoding: "utf8",
    });
    const second = spawnSync(process.execPath, [join(toolDirectory, "digest.mjs"), join(root, "two")], {
      encoding: "utf8",
    });

    assert.equal(first.status, 0, first.stderr);
    assert.equal(second.status, 0, second.stderr);
    assert.equal(first.stdout.trim(), second.stdout.trim());
    assert.equal(first.stdout.trim(), await digestPath(join(root, "one")));
    assert.match(first.stdout.trim(), /^[0-9a-f]{64}$/);
  });
});

test("symbolic links inside artifacts are rejected", async (context) => {
  if (process.platform === "win32") {
    context.skip("Symlink creation may require elevated privileges on Windows");
    return;
  }

  await withTempDirectory("radplan-symlink-", async (root) => {
    mkdirSync(join(root, "tree"), { recursive: true });
    writeFileSync(join(root, "target.txt"), "target");
    symlinkSync(join(root, "target.txt"), join(root, "tree", "link.txt"));
    await assert.rejects(sha256Tree(join(root, "tree")), /Symbolic links are not supported/);
  });
});
