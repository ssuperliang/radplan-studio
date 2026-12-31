# Release evidence and signing hooks

Tooling for T1.4.3: turns CI build outputs, gate evidence, dataset references and dependency
inventory into one integrity-verifiable release bundle, with detached Ed25519 signatures supplied
only through injected secrets. Approach and trust boundaries: [ADR-010](../../docs/adr/ADR-010-validated-release-pipeline.md)
and [release pipeline](../../docs/architecture/release-pipeline.md).

No private keys, certificates, registry credentials or HSM/KMS material live in the repository.
When signing configuration is absent the assembler produces an explicitly **unsigned** candidate
with `releaseReady=false`; it can be integrity-verified but never activated (T1.4.5).

## Scripts

| Script | Purpose |
|---|---|
| `generate-sbom.mjs` | Offline CycloneDX 1.5 SBOMs: `sbom-nuget.cdx.json` (NuGet packages from `dotnet list … package --include-transitive --format json`), `sbom-npm.cdx.json` (from `pnpm-lock.yaml`) and `sbom-container.cdx.json` (server container root component + base image + NuGet packages). Deterministic ordering/serial number; no project paths or credentials. |
| `assemble-release.mjs` | Validates build metadata, gate summary (`passed` required), dataset references and SBOMs; cross-checks every artifact against its build-metadata digest; copies everything into a staging directory and atomically publishes the bundle; signs manifest and checksums when a key is configured. |
| `verify-release.mjs` | Verifies manifest schema, detached signatures, checksums coverage, artifact digests, provenance/SBOM/gate-summary/dataset-reference consistency. `--require-release-ready` fails on unsigned candidates. |
| `sign-file.mjs` | Detached Ed25519 signature hook for arbitrary release files: `sign <file> …` / `verify <file> <sig.json> --trusted-keys <dir>`. |
| `container-signing-hook.mjs` | Container image signing hook over an immutable `sha256:<hex>` digest: `sign --image <ref> --digest …` / `verify <sig.json> --trusted-keys <dir>`. Fails closed without injected credentials; registry push and OCI signing remain release-agent gates. |
| `release-signing.mjs` / `release-contracts.mjs` | Shared signature record formats (`radplan-detached-signature-v1`, `radplan-container-signature-v1`), key resolution and manifest/provenance/dataset-reference validators used by assembly and verification. |

## Bundle layout

```text
release/
  release-manifest.json
  release-manifest.sig.json          # present only when signed
  checksums.sha256
  checksums.sha256.sig.json          # present only when signed
  build-metadata.json                # copied from candidate job evidence
  gate-summary.json                  # T1.4.2 gate summary (must be overall "passed")
  dataset-references.json            # T1.4.4 dataset id/version/digest/eligibility references
  provenance.json                    # source, builder, toolchain, lockfiles, inputs, SBOM and artifact digests
  sbom/
    sbom-nuget.cdx.json
    sbom-npm.cdx.json
    sbom-container.cdx.json
  artifacts/
    <artifact-name>/...              # artifacts copied exactly as verified against build metadata
```

`release-manifest.json` (schema version 1) records: version, source commit/ref/tag, toolchain,
lockfiles, artifacts (name, kind, platform, type, size, SHA-256, file count, bundle path, SBOM
references), dataset references (id/version/kind/classification/containsPatientData/digest/
releaseEligible), evidence digests (`build-metadata.json`, `gate-summary.json`,
`dataset-references.json`, `provenance.json`, `checksums.sha256`, SBOMs) and the signature block
(`signed` with `algorithm: ed25519`, `publicKeyId`, `detachedSignature`; or `unsigned` with a
reason). `releaseReady` is `true` only for a signed bundle. `checksums.sha256` lists every other
regular bundle file (including artifact files) as `<sha256>  <relative-path>` except the manifest,
itself and signature files; the manifest pins the checksums digest.

## Commands

```bash
# 1. SBOMs (release-candidate candidate job)
dotnet list RadPlanStudio.slnx package --include-transitive --format json > artifacts/nuget-packages.json
node deployment/release/generate-sbom.mjs --output artifacts/sbom --version 0.1.0 \
  --pnpm-lock pnpm-lock.yaml --nuget-list artifacts/nuget-packages.json \
  --container-image radplan-server:0.1.0

# 2. Assemble the bundle (secrets arrive only as injected env/secrets)
node deployment/release/assemble-release.mjs --output release --version 0.1.0 \
  --build-metadata build-metadata.json --gate-summary downloaded/gate-summary.json \
  --dataset-references downloaded/dataset-references.json --sbom-dir downloaded/sbom \
  --artifact server:server-publish=downloaded/server-publish \
  --artifact web:web-dist=downloaded/web-dist

# 3. Verify (prints JSON with --json; exit 1 on any integrity failure or when unsigned with --require-release-ready)
node deployment/release/verify-release.mjs release --trusted-keys /secure/trusted-keys --require-release-ready --json

# 4. Detached file / container signing hooks (release agents / tests with ephemeral keys only)
node deployment/release/sign-file.mjs sign <file> --signing-key /secure/key.pem --public-key-id radplan-release-2026
node deployment/release/container-signing-hook.mjs sign --image registry/radplan-server:0.1.0 \
  --digest sha256:<64 hex> --signing-key /secure/key.pem --public-key-id radplan-release-2026 --output container.sig.json
```

Signing configuration environment variables used by the workflow: `RADPLAN_RELEASE_SIGNING_KEY`
(PEM content or a path on the release agent) and `RADPLAN_RELEASE_PUBLIC_KEY_ID`. Configuring only
one of them fails assembly closed; configuring neither yields the explicit unsigned candidate.
`RADPLAN_RELEASE_TRUSTED_KEYS` or `--trusted-keys` supplies the public key directory
(`<publicKeyId>.pub`) for verification.

## Fail-closed and atomic behaviour

- A failed or missing gate summary, invalid build metadata, failed build job, missing/malformed
  SBOM, artifact that does not match its build-metadata digest/size/type/count, missing dataset
  references or missing/incomplete signing configuration aborts assembly.
- Assembly writes into a staging directory and renames it into place only after the complete
  bundle (including signatures) exists; failures leave no partial release manifest and keep any
  previous output directory intact.
- Verification reports actionable reasons for tampered artifact bytes, modified manifests,
  missing/forged signatures, unknown keys, checksum mismatches, missing evidence files, stray
  files not covered by checksums and manifest ↔ build-metadata ↔ provenance ↔ SBOM ↔ gate-summary
  ↔ dataset-reference mismatches. Unsigned bundles verify for integrity but keep
  `releaseReady=false` and fail `--require-release-ready`.

## Release gates not claimed here

- Production signing keys and HSM/KMS custody, public key distribution and rotation.
- Windows Authenticode signing, macOS codesign/notarization and fresh-VM install on target-OS
  release agents (see [desktop installers](../desktop-installers/README.md)).
- Container registry push and production OCI image signing; the signing hook only produces a
  detached record from an immutable digest supplied by the release agent.
- Approved golden clinical datasets/tolerances and clinical release approval (F2/F4, F5.5, T1.4.5).
