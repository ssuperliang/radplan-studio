# Release evidence and signing hooks

Tooling for T1.4.3/T1.4.5: turns CI build outputs, gate evidence, dataset references and dependency
inventory into one integrity-verifiable release bundle with detached Ed25519 signatures supplied
only through injected secrets, and records the controlled human promotion/rollback of a verified
bundle. Approach and trust boundaries: [ADR-010](../../docs/adr/ADR-010-validated-release-pipeline.md),
[release pipeline](../../docs/architecture/release-pipeline.md) and
[controlled deployment](../../docs/engineering/controlled-deployment.md).

No private keys, certificates, registry credentials or HSM/KMS material live in the repository.
When signing configuration is absent the assembler produces an explicitly **unsigned** candidate
with `releaseReady=false`; it can be integrity-verified but never verified/activated in the
promotion state machine (T1.4.5).

## Scripts

| Script | Purpose |
|---|---|
| `generate-sbom.mjs` | Offline CycloneDX 1.5 SBOMs: `sbom-nuget.cdx.json` (NuGet packages from `dotnet list … package --include-transitive --format json`), `sbom-npm.cdx.json` (from `pnpm-lock.yaml`) and `sbom-container.cdx.json` (root component bound to the recorded image digest, base image + base image digest, NuGet packages). `--kinds nuget,npm,container` selects the subset; the container SBOM requires `--container-evidence` and fails closed on a missing/mismatched digest. Deterministic ordering/serial number; no project paths or credentials. |
| `container-evidence.mjs` | Records the `container` job's build evidence (`container-evidence.json`): version, commit, built image reference and `sha256` digest, base image reference and digest, passed `/health/live` smoke test, workflow run id/attempt. Validates and writes atomically; a tag alone is never accepted as evidence. |
| `assemble-release.mjs` | Validates build metadata (including container job `executed`), container image evidence (version/commit/run id and image digest against the container SBOM root purl/property), gate summary (`passed` required), dataset references and SBOMs; cross-checks every artifact against its build-metadata digest; copies everything plus `container-evidence.json` into a staging directory and atomically publishes the bundle; writes the `container` binding into manifest and provenance; signs manifest and checksums when a key is configured. |
| `verify-release.mjs` | Verifies manifest schema, detached signatures, checksums coverage, artifact digests, provenance/SBOM/gate-summary/dataset-reference consistency and the container binding (evidence digest, SBOM root purl, manifest/provenance equality, commit and run id). `--require-release-ready` fails on unsigned candidates; `--trusted-keys` or `RADPLAN_RELEASE_TRUSTED_KEYS` supplies the trusted key directory. |
| `sign-file.mjs` | Detached Ed25519 signature hook for arbitrary release files: `sign <file> …` / `verify <file> <sig.json> --trusted-keys <dir>`. |
| `container-signing-hook.mjs` | Container image signing hook over an immutable `sha256:<hex>` digest: `sign --image <ref> --digest …` / `verify <sig.json> --trusted-keys <dir>`. Fails closed without injected credentials; registry push and OCI signing remain release-agent gates. |
| `promote.mjs` | Controlled promotion state machine and ledger writer (T1.4.5): `init / verify / approve / site-qualify / activate / rollback / reject / status`. Enforces per-stage roles, separation of duties, signed/release-ready bundles, manifest-digest binding and re-verification before activation; hash-chained `promotion-record.json` with atomic temp-file+rename writes. Run only by humans/operators, never by CI. |
| `release-signing.mjs` / `release-contracts.mjs` | Shared signature record formats (`radplan-detached-signature-v1`, `radplan-container-signature-v1`), key resolution and manifest/provenance/dataset-reference validators used by assembly and verification. |

## Bundle layout

```text
release/
  release-manifest.json
  release-manifest.sig.json          # present only when signed
  checksums.sha256
  checksums.sha256.sig.json          # present only when signed
  build-metadata.json                # copied from candidate job evidence
  container-evidence.json            # built image digest + base image digest + smoke test (container job)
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
references), the container binding (image/base image reference + `sha256` digest, passed smoke
test, evidence file digest), dataset references (id/version/kind/classification/containsPatientData/digest/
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
node deployment/release/generate-sbom.mjs --output artifacts/sbom --kinds nuget,npm --version 0.1.0 \
  --pnpm-lock pnpm-lock.yaml --nuget-list artifacts/nuget-packages.json

# 1b. Container job: record the built image digest and smoke-test evidence
docker image inspect --format '{{.Id}}' radplan-server:0.1.0    # -> sha256:<image digest>
node deployment/release/container-evidence.mjs --output container-evidence.json \
  --version 0.1.0 --image radplan-server:0.1.0 --image-digest sha256:<image digest> \
  --base-image mcr.microsoft.com/dotnet/aspnet:10.0 --base-image-digest sha256:<base digest> \
  --commit "$GITHUB_SHA" --run-id "$GITHUB_RUN_ID" --run-attempt "$GITHUB_RUN_ATTEMPT"

# 1c. Assemble job: container SBOM bound to the recorded image digest
node deployment/release/generate-sbom.mjs --output downloaded/sbom --kinds container --version 0.1.0 \
  --nuget-list downloaded/nuget-packages.json \
  --container-evidence downloaded/container-evidence.json

# 2. Assemble the bundle (secrets arrive only as injected env/secrets)
node deployment/release/assemble-release.mjs --output release --version 0.1.0 \
  --build-metadata build-metadata.json --gate-summary downloaded/gate-summary.json \
  --dataset-references downloaded/dataset-references.json --sbom-dir downloaded/sbom \
  --container-evidence downloaded/container-evidence.json \
  --artifact server:server-publish=downloaded/server-publish \
  --artifact web:web-dist=downloaded/web-dist

# 3. Verify (prints JSON with --json; exit 1 on any integrity failure or when unsigned with --require-release-ready)
node deployment/release/verify-release.mjs release --trusted-keys /secure/trusted-keys --require-release-ready --json

# 4. Detached file / container signing hooks (release agents / tests with ephemeral keys only)
node deployment/release/sign-file.mjs sign <file> --signing-key /secure/key.pem --public-key-id radplan-release-2026
node deployment/release/container-signing-hook.mjs sign --image registry/radplan-server:0.1.0 \
  --digest sha256:<64 hex> --signing-key /secure/key.pem --public-key-id radplan-release-2026 --output container.sig.json

# 5. Controlled promotion (operator-run; see docs/engineering/controlled-deployment.md)
node deployment/release/promote.mjs init --state-dir /secure/promotions/v0.1.0 \
  --release-dir release --actor builder-1 --reference release-bundle-v0.1.0
node deployment/release/promote.mjs verify --state-dir /secure/promotions/v0.1.0 \
  --release-dir release --actor verifier-1 --trusted-keys /secure/trusted-keys
node deployment/release/promote.mjs approve --state-dir /secure/promotions/v0.1.0 \
  --actor approver-1 --evidence cab-approval-2026-001
node deployment/release/promote.mjs site-qualify --state-dir /secure/promotions/v0.1.0 \
  --actor site-qualifier-1 --site site-a --evidence site-qualification-report
node deployment/release/promote.mjs activate --state-dir /secure/promotions/v0.1.0 \
  --release-dir release --actor operator-1 --trusted-keys /secure/trusted-keys
node deployment/release/promote.mjs rollback --state-dir /secure/promotions/v0.1.0 \
  --actor operator-2 --reason "post-activation regression" --previous-known-good 0.0.9
```

Signing configuration environment variables used by the workflow: `RADPLAN_RELEASE_SIGNING_KEY`
(PEM content or a path on the release agent) and `RADPLAN_RELEASE_PUBLIC_KEY_ID`. Configuring only
one of them fails assembly closed; configuring neither yields the explicit unsigned candidate.
`RADPLAN_RELEASE_TRUSTED_KEYS` or `--trusted-keys` supplies the public key directory
(`<publicKeyId>.pub`) for verification; the assemble job's `verify-release.mjs` self-check
materializes that directory from the optional `RADPLAN_RELEASE_PUBLIC_KEY` secret (PEM content)
when a signed candidate is produced, and fails closed if signing is configured without it.

## Fail-closed and atomic behaviour

- A failed or missing gate summary, invalid build metadata, failed build job, container job not
  executed, missing/tampered container evidence or SBOM digest mismatch, missing/malformed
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
- Promotion refuses skipped stages, repeated stages, self-approved/duplicate identities, unsigned
  or tampered bundles, mismatched manifest digests, missing site/qualification evidence and
  tampered ledgers; failed transitions leave `promotion-record.json` unchanged and no temp files.
  Rollback records reason and optional previous known-good; `rejected`/`rolled_back` are terminal.

## Release gates not claimed here

- Production signing keys and HSM/KMS custody, public key distribution and rotation.
- Windows Authenticode signing, macOS codesign/notarization and fresh-VM install on target-OS
  release agents (see [desktop installers](../desktop-installers/README.md)).
- Container registry push and production OCI image signing; the signing hook only produces a
  detached record from an immutable digest supplied by the release agent.
- Approved golden clinical datasets/tolerances and real site acceptance/qualification evidence
  (F2/F4, F5.5); production operator credentials, approval UI/service, durable/WORM records and
  target-OS activation remain release gates (see [controlled deployment](../../docs/engineering/controlled-deployment.md)).
