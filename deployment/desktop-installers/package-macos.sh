#!/usr/bin/env bash
set -euo pipefail

if [[ $# -lt 2 ]]; then
  echo "Usage: $0 <version> <arm64|x64>" >&2
  exit 2
fi
VERSION="$1"
ARCH="$2"
if [[ "$ARCH" != "arm64" && "$ARCH" != "x64" ]]; then
  echo "Architecture must be arm64 or x64." >&2
  exit 2
fi
: "${APPLE_SIGNING_IDENTITY:?APPLE_SIGNING_IDENTITY is required; unsigned clinical apps are not produced.}"
: "${RADPLAN_NOTARY_PROFILE:?RADPLAN_NOTARY_PROFILE must name a notarytool keychain profile.}"
: "${RADPLAN_MANIFEST_PRIVATE_KEY:?RADPLAN_MANIFEST_PRIVATE_KEY must point to the release Ed25519 signing key PEM; unsigned manifests are rejected by every updater.}"
: "${RADPLAN_MANIFEST_PUBLIC_KEY_ID:?RADPLAN_MANIFEST_PUBLIC_KEY_ID is required; it names the '<id>.pub' pinned in the installer trusted key store.}"
: "${RADPLAN_UPDATE_TRUSTED_KEYS:?RADPLAN_UPDATE_TRUSTED_KEYS must point to the directory containing '<id>.pub' trusted manifest keys.}"
[[ -f "$RADPLAN_MANIFEST_PRIVATE_KEY" ]] || { echo "RADPLAN_MANIFEST_PRIVATE_KEY does not point to a readable key file." >&2; exit 1; }
[[ -d "$RADPLAN_UPDATE_TRUSTED_KEYS" ]] || { echo "RADPLAN_UPDATE_TRUSTED_KEYS does not point to a directory." >&2; exit 1; }

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
OUTPUT="$ROOT/deployment/desktop-installers/out/macos-$ARCH"
mkdir -p "$OUTPUT"
security find-identity -v -p codesigning | grep -F "$APPLE_SIGNING_IDENTITY" >/dev/null || {
  echo "Approved signing identity is unavailable in the build keychain." >&2
  exit 1
}

cd "$ROOT"
pnpm install --frozen-lockfile
if [[ "$ARCH" == "arm64" ]]; then TARGET="aarch64-apple-darwin"; else TARGET="x86_64-apple-darwin"; fi
pnpm --dir apps/desktop exec tauri build --target "$TARGET" --bundles app,dmg

BUNDLE="$ROOT/apps/desktop/src-tauri/target/$TARGET/release/bundle"
APP="$BUNDLE/macos/RadPlan Studio.app"
DMG="$(find "$BUNDLE/dmg" -maxdepth 1 -name '*.dmg' -print -quit)"
[[ -d "$APP" && -n "$DMG" ]] || { echo "App/DMG artifact was not produced." >&2; exit 1; }
codesign --verify --deep --strict --verbose=2 "$APP"
xcrun notarytool submit "$DMG" --keychain-profile "$RADPLAN_NOTARY_PROFILE" --wait
xcrun stapler staple "$DMG"
xcrun stapler validate "$DMG"
spctl -a -t open --context context:primary-signature -v "$DMG"

cp "$DMG" "$OUTPUT/"
COPIED_DMG="$OUTPUT/$(basename "$DMG")"
node deployment/desktop-installers/write-artifact-manifest.mjs \
  --version "$VERSION" --platform "macos-$ARCH" --artifact "$COPIED_DMG" \
  --signature-status notarized --signing-key "$RADPLAN_MANIFEST_PRIVATE_KEY" \
  --public-key-id "$RADPLAN_MANIFEST_PUBLIC_KEY_ID" --output "${COPIED_DMG%.dmg}.manifest.json"
node deployment/desktop-installers/verify-artifact-manifest.mjs "${COPIED_DMG%.dmg}.manifest.json" --trusted-keys "$RADPLAN_UPDATE_TRUSTED_KEYS"
echo "Signed and notarized connected-client package ready: $COPIED_DMG"
