# Signed desktop installers

Packaging entry points for T1.2.3. They produce **connected-client** installers only: no .NET SDK, Node.js, Rust, PostgreSQL or manual database setup is required on a clinical workstation. The React bundle and native host are included; Windows also uses Tauri's offline WebView2 installer.

## Release prerequisites (build agents only)

| Platform | Required tooling and secrets | Output |
|---|---|---|
| Windows 11 x64 | Windows SDK/NSIS through Tauri, approved Authenticode certificate in the build agent store, `RADPLAN_WINDOWS_CERT_THUMBPRINT`; optional `RADPLAN_WINDOWS_TIMESTAMP_URL` | Signed NSIS EXE + SHA-256 manifest |
| macOS 14+ arm64/x64 | Xcode tools, `APPLE_SIGNING_IDENTITY` in the build keychain, `RADPLAN_NOTARY_PROFILE` naming a `notarytool` keychain profile | Signed/notarized DMG + SHA-256 manifest |

Do not commit certificates, private keys, notarization passwords or keychain profiles. Scripts fail before packaging when signing configuration is missing. Windows ARM64 is blocked until ADR-023 qualification evidence exists.

```powershell
# Windows build agent
$env:RADPLAN_WINDOWS_CERT_THUMBPRINT = "<approved-thumbprint>"
./deployment/desktop-installers/package-windows.ps1 -Version 0.1.0
```

```bash
# macOS build agent
export APPLE_SIGNING_IDENTITY="Developer ID Application: <organization> (<team>)"
export RADPLAN_NOTARY_PROFILE="radplan-notary"
./deployment/desktop-installers/package-macos.sh 0.1.0 arm64
```

## Release gates

- **Windows:** NSIS `currentUser` install, offline/silent WebView2 prerequisite, SHA-256 Authenticode signature and trusted timestamp. The script re-reads the produced EXE with `Get-AuthenticodeSignature` and requires the approved signer thumbprint.
- **macOS:** minimum macOS 14, empty entitlements (no camera/microphone/filesystem/JIT exceptions), `codesign --verify --deep --strict`, notarization, stapling and Gatekeeper assessment.
- **Both:** a manifest records version, platform, artifact size, SHA-256, signature/notarization evidence and the absence of SDK/local-database prerequisites. Verification fails on tampering or missing evidence.
- **Connected mode:** no local PostgreSQL/object store is installed. The first-run wizard connects to a managed server (T1.2.4); standalone mode requires a separate managed-service package and validation.

Artifacts land in `deployment/desktop-installers/out/<platform>/` and are ignored by Git. Actual signing, notarization and fresh-machine install evidence must be captured on target-OS release agents; Linux workspace verification covers configuration, script syntax and manifest behavior only.

## Artifact verification

```bash
node deployment/desktop-installers/verify-artifact-manifest.mjs \
  deployment/desktop-installers/out/windows-x64/<installer>.manifest.json
```

Release automation and signed provenance are wired into CI by T1.4.1/T1.4.3. Upgrade, rollback and repair are implemented by T1.2.5.
