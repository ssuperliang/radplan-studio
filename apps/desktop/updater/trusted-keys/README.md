# Trusted manifest signing keys

This directory is the desktop updater's **default trust anchor** for update manifests. It must
contain one PEM file per approved release signing key, named `<publicKeyId>.pub` (for example
`radplan-release-2026.pub`). Only manifests carrying a valid Ed25519 signature from one of these
keys install; an empty store is valid but fail-closed — nothing installs until a release key is
pinned here.

Rules:

- **Public keys only.** Never commit or ship a private key here (or anywhere in the repo).
- Key ids are stable identifiers embedded in every release manifest (`signature.publicKeyId`);
  rotating a key means adding the new `<id>.pub` and keeping old ones only as long as older
  clients may still receive updates.
- Hosts can override the store at runtime with `RADPLAN_UPDATE_TRUSTED_KEYS` or
  `setTrustedKeysDirectory()` in `update-controller.mjs`; packaging agents verify against the
  same store with `verify-artifact-manifest.mjs --trusted-keys <dir>`.
