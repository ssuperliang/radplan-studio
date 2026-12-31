import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";

const root = fileURLToPath(new URL("../../../", import.meta.url));
const read = (path) => readFileSync(join(root, path), "utf8");

const ciWorkflow = read(".github/workflows/ci.yml");
const releaseWorkflow = read(".github/workflows/release-candidate.yml");
const dockerfile = read("deployment/containers/server/Dockerfile");
const smokeScript = read("deployment/containers/smoke-test.sh");
const dockerignore = read(".dockerignore");

test("CI workflow gates merge candidates through the shared gate runner", () => {
  assert.match(ciWorkflow, /^name: CI$/m);
  assert.match(ciWorkflow, /^  quality-gates:$/m);
  assert.match(ciWorkflow, /^  container:$/m);
  assert.match(ciWorkflow, /^  reproducibility:$/m);
  assert.match(ciWorkflow, /node tools\/ci\/gates\.mjs run --changed-files/);
  assert.match(ciWorkflow, /node tools\/ci\/gates\.mjs run --all --output artifacts\/gate-summary\.json/);
  assert.match(ciWorkflow, /name: gate-summary/);
  assert.match(ciWorkflow, /path: artifacts\/gate-summary\.json/);
  assert.match(ciWorkflow, /docker build --file deployment\/containers\/server\/Dockerfile/);
  assert.match(ciWorkflow, /deployment\/containers\/smoke-test\.sh/);
  assert.match(ciWorkflow, /node tools\/ci\/digest\.mjs apps\/web\/dist/);
  assert.match(ciWorkflow, /dotnet publish apps\/server\/RadPlan\.Server\.csproj/);
  assert.match(ciWorkflow, /RADPLAN_TEST_POSTGRES:/);
  assert.match(ciWorkflow, /permissions:\n  contents: read/);
});

test("release-candidate workflow runs on tags and manual dispatch with explicit placeholders", () => {
  assert.match(releaseWorkflow, /^name: Release candidate$/m);
  assert.match(releaseWorkflow, /tags: \["v\*"\]/);
  assert.match(releaseWorkflow, /workflow_dispatch:/);
  assert.match(releaseWorkflow, /package_desktop:/);
  assert.match(releaseWorkflow, /permissions:\n  contents: read/);
  assert.match(releaseWorkflow, /^  candidate:$/m);
  assert.match(releaseWorkflow, /^  container:$/m);
  assert.match(releaseWorkflow, /^  desktop-windows:$/m);
  assert.match(releaseWorkflow, /^  desktop-macos:$/m);
  assert.match(releaseWorkflow, /^  assemble:$/m);
  assert.match(releaseWorkflow, /package-windows\.ps1/);
  assert.match(releaseWorkflow, /package-macos\.sh/);
  assert.match(releaseWorkflow, /node tools\/ci\/gates\.mjs run --all --output artifacts\/gate-summary\.json/);
  assert.match(releaseWorkflow, /artifacts\/gate-summary\.json/);
  assert.match(releaseWorkflow, /downloaded\/gate-summary\.json/);
  assert.match(releaseWorkflow, /node tools\/ci\/datasets\.mjs references --output artifacts\/dataset-references\.json/);
  assert.match(releaseWorkflow, /downloaded\/dataset-references\.json/);
  assert.match(releaseWorkflow, /node deployment\/release\/generate-sbom\.mjs/);
  assert.match(releaseWorkflow, /artifacts\/sbom/);
  assert.match(releaseWorkflow, /node deployment\/release\/assemble-release\.mjs/);
  assert.match(releaseWorkflow, /RADPLAN_RELEASE_SIGNING_KEY/);
  assert.match(releaseWorkflow, /RADPLAN_RELEASE_PUBLIC_KEY_ID/);
  assert.match(releaseWorkflow, /--sbom-dir downloaded\/sbom/);
  assert.match(releaseWorkflow, /--kinds nuget,npm/);
  assert.match(releaseWorkflow, /--kinds container/);
  assert.match(releaseWorkflow, /node deployment\/release\/container-evidence\.mjs/);
  assert.match(releaseWorkflow, /--image-digest "\$IMAGE_DIGEST"/);
  assert.match(releaseWorkflow, /--base-image-digest "\$BASE_IMAGE_DIGEST"/);
  assert.match(releaseWorkflow, /docker pull --quiet "\$BASE_IMAGE"/);
  assert.match(releaseWorkflow, /docker image inspect --format '\{\{\.Id\}\}'/);
  assert.match(releaseWorkflow, /--container-evidence downloaded\/container-evidence\.json/);
  assert.match(releaseWorkflow, /artifacts\/nuget-packages\.json/);
  assert.match(releaseWorkflow, /node deployment\/release\/verify-release\.mjs release --json/);
  assert.doesNotMatch(releaseWorkflow, /--container-image\b/);
  assert.match(releaseWorkflow, /path: release/);
  assert.match(releaseWorkflow, /runs-on: \[self-hosted, windows, release-agent\]/);
  assert.match(releaseWorkflow, /runs-on: \[self-hosted, macos, release-agent\]/);
  assert.match(releaseWorkflow, /node tools\/ci\/build-metadata\.mjs/);
  assert.match(releaseWorkflow, /native=not_available=/);
  assert.match(releaseWorkflow, /connectors=not_available=/);
  assert.match(releaseWorkflow, /clinical-regression=not_available=/);
  assert.match(releaseWorkflow, /actions\/upload-artifact@v4/);
  assert.doesNotMatch(releaseWorkflow, /contents: write/);
  assert.doesNotMatch(releaseWorkflow, /id-token: write/);
});

test("release-candidate workflow desktop jobs are gated and fail closed on missing signing inputs", () => {
  const windowsJob = releaseWorkflow.slice(
    releaseWorkflow.indexOf("  desktop-windows:"),
    releaseWorkflow.indexOf("  desktop-macos:"),
  );
  assert.match(windowsJob, /if: \$\{\{ inputs\.package_desktop == true \}\}/);
  assert.match(windowsJob, /secrets\.RADPLAN_WINDOWS_CERT_THUMBPRINT/);
  assert.match(windowsJob, /secrets\.RADPLAN_MANIFEST_PRIVATE_KEY/);
  assert.match(windowsJob, /if-no-files-found: error/);

  const macosJob = releaseWorkflow.slice(
    releaseWorkflow.indexOf("  desktop-macos:"),
    releaseWorkflow.indexOf("  assemble:"),
  );
  assert.match(macosJob, /if: \$\{\{ inputs\.package_desktop == true \}\}/);
  assert.match(macosJob, /secrets\.APPLE_SIGNING_IDENTITY/);
  assert.match(macosJob, /secrets\.RADPLAN_NOTARY_PROFILE/);
  assert.match(macosJob, /if-no-files-found: error/);
});

test("server image is multi-stage, non-root, secret-free and probed at /health/live", () => {
  assert.match(dockerfile, /FROM mcr\.microsoft\.com\/dotnet\/sdk:10\.0 AS build/);
  assert.match(dockerfile, /FROM mcr\.microsoft\.com\/dotnet\/aspnet:10\.0 AS runtime/);
  assert.match(dockerfile, /dotnet publish apps\/server\/RadPlan\.Server\.csproj/);
  assert.match(dockerfile, /^USER app$/m);
  assert.match(dockerfile, /EXPOSE 8080/);
  assert.match(dockerfile, /ASPNETCORE_URLS=http:\/\/\+:8080/);
  assert.match(dockerfile, /ENTRYPOINT \["dotnet", "RadPlan\.Server\.dll"\]/);
  assert.doesNotMatch(dockerfile, /PASSWORD|SECRET|TOKEN|PRIVATE KEY|password=|secret=/);
  assert.match(smokeScript, /health\/live/);
  assert.match(smokeScript, /trap cleanup EXIT/);
  assert.match(smokeScript, /curl -fsS/);
  assert.match(dockerignore, /node_modules/);
  assert.match(dockerignore, /\.git/);
  assert.match(dockerignore, /\*\*\/bin/);
  assert.match(dockerignore, /\*\*\/obj/);
});
