#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Architecture = "x64"
)

$ErrorActionPreference = "Stop"
if ($Architecture -ne "x64") { throw "Only windows-x64 is currently qualified; ARM64 requires ADR-023 evidence." }
$Thumbprint = $env:RADPLAN_WINDOWS_CERT_THUMBPRINT
if ([string]::IsNullOrWhiteSpace($Thumbprint)) { throw "RADPLAN_WINDOWS_CERT_THUMBPRINT is required; unsigned clinical installers are not produced." }
$TimestampUrl = $env:RADPLAN_WINDOWS_TIMESTAMP_URL
if ([string]::IsNullOrWhiteSpace($TimestampUrl)) { $TimestampUrl = "http://timestamp.digicert.com" }
$ManifestSigningKey = $env:RADPLAN_MANIFEST_PRIVATE_KEY
if ([string]::IsNullOrWhiteSpace($ManifestSigningKey) -or -not (Test-Path $ManifestSigningKey)) { throw "RADPLAN_MANIFEST_PRIVATE_KEY must point to the release Ed25519 signing key PEM; unsigned manifests are rejected by every updater." }
$ManifestKeyId = $env:RADPLAN_MANIFEST_PUBLIC_KEY_ID
if ([string]::IsNullOrWhiteSpace($ManifestKeyId)) { throw "RADPLAN_MANIFEST_PUBLIC_KEY_ID is required; it names the '<id>.pub' pinned in the installer trusted key store." }
$TrustedKeys = $env:RADPLAN_UPDATE_TRUSTED_KEYS
if ([string]::IsNullOrWhiteSpace($TrustedKeys) -or -not (Test-Path $TrustedKeys)) { throw "RADPLAN_UPDATE_TRUSTED_KEYS must point to the directory containing '<id>.pub' trusted manifest keys." }

$Root = Resolve-Path (Join-Path $PSScriptRoot "../..")
$Output = Join-Path $PSScriptRoot "out/windows-x64"
New-Item -ItemType Directory -Force -Path $Output | Out-Null
# Signing identity is supplied at release time; no certificate or secret is committed.
$SigningConfig = (@{
    bundle = @{
        windows = @{
            certificateThumbprint = $Thumbprint
            timestampUrl = $TimestampUrl
            digestAlgorithm = "sha256"
        }
    }
} | ConvertTo-Json -Depth 5 -Compress)

Push-Location $Root
try {
    pnpm install --frozen-lockfile
    pnpm --dir apps/desktop exec tauri build --bundles nsis --config $SigningConfig
    $Artifact = Get-ChildItem -Path "apps/desktop/src-tauri/target/release/bundle/nsis" -Filter "*.exe" |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $Artifact) { throw "NSIS artifact was not produced." }
    $Signature = Get-AuthenticodeSignature -FilePath $Artifact.FullName
    if ($Signature.Status -ne "Valid") { throw "Installer signature is invalid: $($Signature.StatusMessage)" }
    $ActualThumbprint = $Signature.SignerCertificate.Thumbprint.Replace(" ", "")
    if ($ActualThumbprint -ne $Thumbprint.Replace(" ", "")) { throw "Installer signer does not match the approved certificate." }

    Copy-Item $Artifact.FullName -Destination $Output -Force
    $CopiedArtifact = Join-Path $Output $Artifact.Name
    $Manifest = Join-Path $Output ($Artifact.BaseName + ".manifest.json")
    node deployment/desktop-installers/write-artifact-manifest.mjs --version $Version --platform windows-x64 --artifact $CopiedArtifact --signature-status verified --signing-key $ManifestSigningKey --public-key-id $ManifestKeyId --output $Manifest
    node deployment/desktop-installers/verify-artifact-manifest.mjs $Manifest --trusted-keys $TrustedKeys
    Write-Host "Signed connected-client installer ready: $CopiedArtifact"
}
finally {
    Pop-Location
}
