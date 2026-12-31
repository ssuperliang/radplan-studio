# Signed desktop installers

Packaging entry points for T1.2.3. They produce **connected-client** installers only: no .NET SDK, Node.js, Rust, PostgreSQL or manual database setup is required on a clinical workstation. The React bundle and native host are included; Windows also uses Tauri's offline WebView2 installer.

## Release prerequisites (build agents only)

| Platform | Required tooling and secrets | Output |
|---|---|---|
| Windows 11 x64 | Windows SDK/NSIS through Tauri, approved Authenticode certificate in the build agent store, `RADPLAN_WINDOWS_CERT_THUMBPRINT`; optional `RADPLAN_WINDOWS_TIMESTAMP_URL`; release Ed25519 key (`RADPLAN_MANIFEST_PRIVATE_KEY`, `RADPLAN_MANIFEST_PUBLIC_KEY_ID`), trusted key store (`RADPLAN_UPDATE_TRUSTED_KEYS`) | Signed NSIS EXE + signed SHA-256 manifest |
| macOS 14+ arm64/x64 | Xcode tools, `APPLE_SIGNING_IDENTITY` in the build keychain, `RADPLAN_NOTARY_PROFILE` naming a `notarytool` keychain profile; release Ed25519 key (`RADPLAN_MANIFEST_PRIVATE_KEY`, `RADPLAN_MANIFEST_PUBLIC_KEY_ID`), trusted key store (`RADPLAN_UPDATE_TRUSTED_KEYS`) | Signed/notarized DMG + signed SHA-256 manifest |

Do not commit certificates, private keys, notarization passwords or keychain profiles. Scripts fail before packaging when signing configuration is missing. Windows ARM64 is blocked until ADR-023 qualification evidence exists.

```powershell
# Windows build agent
$env:RADPLAN_WINDOWS_CERT_THUMBPRINT = "<approved-thumbprint>"
$env:RADPLAN_MANIFEST_PRIVATE_KEY    = "<secure-path>\radplan-release.ed25519.pem"
$env:RADPLAN_MANIFEST_PUBLIC_KEY_ID  = "radplan-release-2026"
$env:RADPLAN_UPDATE_TRUSTED_KEYS     = "<secure-path>\trusted-keys"
./deployment/desktop-installers/package-windows.ps1 -Version 0.1.0
```

```bash
# macOS build agent
export APPLE_SIGNING_IDENTITY="Developer ID Application: <organization> (<team>)"
export RADPLAN_NOTARY_PROFILE="radplan-notary"
export RADPLAN_MANIFEST_PRIVATE_KEY="/secure/radplan-release.ed25519.pem"
export RADPLAN_MANIFEST_PUBLIC_KEY_ID="radplan-release-2026"
export RADPLAN_UPDATE_TRUSTED_KEYS="/secure/trusted-keys"
./deployment/desktop-installers/package-macos.sh 0.1.0 arm64
```

## Release gates

- **Windows:** NSIS `currentUser` install, offline/silent WebView2 prerequisite, SHA-256 Authenticode signature and trusted timestamp. The script re-reads the produced EXE with `Get-AuthenticodeSignature` and requires the approved signer thumbprint.
- **macOS:** minimum macOS 14, empty entitlements (no camera/microphone/filesystem/JIT exceptions), `codesign --verify --deep --strict`, notarization, stapling and Gatekeeper assessment.
- **Both:** a manifest records version, platform, artifact size, SHA-256, signature/notarization evidence and the absence of SDK/local-database prerequisites. Verification fails on tampering or missing evidence.
- **Manifest trust anchor:** the manifest itself carries an embedded **Ed25519 signature** over its canonical form (everything except the `signature` block and installer-local `stagedAt`), made by the release key named by `signature.publicKeyId`. Installers verify it against the pinned key store (`apps/desktop/updater/trusted-keys/<id>.pub`, overridable via `RADPLAN_UPDATE_TRUSTED_KEYS`) and fail closed on a missing, untrusted or mismatching signature. `signature.status` records OS signing evidence but is never a trust anchor on its own. Unsigned manifests are not produced: `write-artifact-manifest.mjs` refuses to run without `--signing-key` and `--public-key-id`.
- **Connected mode:** no local PostgreSQL/object store is installed. The first-run wizard connects to a managed server (T1.2.4); standalone mode requires a separate managed-service package and validation.

Artifacts land in `deployment/desktop-installers/out/<platform>/` and are ignored by Git. Actual signing, notarization and fresh-machine install evidence must be captured on target-OS release agents; Linux workspace verification covers configuration, script syntax and manifest behavior only.

## Artifact verification

```bash
node deployment/desktop-installers/verify-artifact-manifest.mjs \
  --trusted-keys /secure/trusted-keys \
  deployment/desktop-installers/out/windows-x64/<installer>.manifest.json
```

Release automation and signed provenance are wired into CI by T1.4.1/T1.4.3
(`.github/workflows/ci.yml`, `.github/workflows/release-candidate.yml`). The packaging scripts and
their signed artifact manifests are unchanged: the release-candidate workflow passes the same
injected signing secrets to the self-hosted release agents, and `assemble` includes the produced
desktop directory (installer plus its signed `.manifest.json`) as a `desktop` artifact in the
digest-pinned release bundle (`deployment/release/README.md`). Desktop signing/notarization and
fresh-machine install remain target-OS release gates; Linux CI verifies release-bundle consistency
and that the existing manifest tooling stays compatible. Upgrade, rollback and repair are
implemented by T1.2.5.
