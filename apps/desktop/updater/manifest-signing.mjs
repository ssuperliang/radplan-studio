// Shared crypto helpers for release artifact manifests and the desktop updater.
//
// This module is the single implementation of two release-gate contracts:
//   1. Canonical manifest signing — `deployment/desktop-installers/write-artifact-manifest.mjs`
//      signs with the release Ed25519 private key; `apps/desktop/updater/update-controller.mjs`
//      verifies with pinned public keys. Both sides MUST stay byte-compatible; changing either
//      requires a manifest schemaVersion bump.
//   2. Streaming artifact hashing — SHA-256 is computed in bounded chunks so large installers
//      never load into memory.
//
// Trust model: a manifest is trusted only when it carries a valid Ed25519 signature over its
// canonical form, made by a key whose id resolves to a PEM file in the trusted key store.
// `signature.status` ("verified"/"notarized") is evidence recorded by the packaging agent, not a
// trust anchor by itself. `stagedAt` is installer-local bookkeeping and excluded from the payload.
import { createHash, createPublicKey, generateKeyPairSync, sign as cryptoSign, verify as cryptoVerify } from "node:crypto";
import { closeSync, existsSync, openSync, readFileSync, readSync } from "node:fs";
import { join } from "node:path";

const HASH_CHUNK_BYTES = 1024 * 1024;
const publicKeyIdPattern = /^[A-Za-z0-9][A-Za-z0-9._-]*$/;

/** Deterministic JSON serialization with recursively sorted object keys; the signed payload format. */
export function canonicalJson(value) {
  if (Array.isArray(value)) return `[${value.map(item => canonicalJson(item)).join(",")}]`;
  if (value !== null && typeof value === "object") {
    const entries = Object.entries(value)
      .filter(([, item]) => item !== undefined)
      .sort(([left], [right]) => (left < right ? -1 : left > right ? 1 : 0));
    return `{${entries.map(([key, item]) => `${JSON.stringify(key)}:${canonicalJson(item)}`).join(",")}}`;
  }
  return JSON.stringify(value);
}

/** Streams the file through SHA-256 in bounded chunks; never loads the artifact into memory. */
export function sha256FileStreaming(file) {
  const descriptor = openSync(file, "r");
  try {
    const hash = createHash("sha256");
    const buffer = Buffer.allocUnsafe(HASH_CHUNK_BYTES);
    let position = 0;
    for (;;) {
      const bytes = readSync(descriptor, buffer, 0, HASH_CHUNK_BYTES, position);
      if (bytes === 0) break;
      hash.update(buffer.subarray(0, bytes));
      position += bytes;
    }
    return hash.digest("hex");
  } finally {
    closeSync(descriptor);
  }
}

/** Bytes covered by the manifest signature: everything except the signature block and stagedAt. */
function signedPayload(manifest) {
  const { signature: _signature, stagedAt: _stagedAt, ...payload } = manifest;
  return canonicalJson(payload);
}

/**
 * Returns the manifest with an embedded Ed25519 signature over its canonical form.
 * `signingKey` is PEM content (release private key); `publicKeyId` names the matching
 * public key file (`<publicKeyId>.pub`) that installers must pin in their trusted key store.
 */
export function signManifest(manifest, signingKey, publicKeyId) {
  if (!manifest?.artifact?.sha256 || !manifest?.artifact?.bytes) {
    throw new Error("Refusing to sign a manifest without a complete artifact hash and size.");
  }
  if (typeof publicKeyId !== "string" || !publicKeyIdPattern.test(publicKeyId)) {
    throw new Error("Signing requires a stable public key id (letters, digits, dot, dash, underscore).");
  }
  const value = cryptoSign(null, Buffer.from(signedPayload(manifest), "utf8"), signingKey).toString("base64");
  return { ...manifest, signature: { ...manifest.signature, algorithm: "ed25519", publicKeyId, value } };
}

/**
 * Verifies the embedded manifest signature against the trusted key store and returns the key id.
 * Fails closed: a missing, malformed, untrusted or mismatching signature throws.
 */
export function verifyManifestSignature(manifest, trustedKeysDirectory) {
  const signature = manifest?.signature;
  if (signature?.algorithm !== "ed25519" || typeof signature.publicKeyId !== "string" || !signature.publicKeyId || typeof signature.value !== "string" || !signature.value) {
    throw new Error("The manifest is not signed with the release Ed25519 key.");
  }
  if (!publicKeyIdPattern.test(signature.publicKeyId)) {
    throw new Error("The manifest references a malformed signing key id.");
  }
  const keyPath = join(trustedKeysDirectory, `${signature.publicKeyId}.pub`);
  if (!existsSync(keyPath)) {
    throw new Error(`Signing key '${signature.publicKeyId}' is not pinned in the trusted key store (${trustedKeysDirectory}).`);
  }
  const trusted = createPublicKey(readFileSync(keyPath));
  const payload = Buffer.from(signedPayload(manifest), "utf8");
  const matches = cryptoVerify(null, payload, trusted, Buffer.from(signature.value, "base64"));
  if (!matches) {
    throw new Error("The manifest signature does not match its content; the manifest was modified or signed by an unapproved key.");
  }
  return signature.publicKeyId;
}

/** Generates an Ed25519 release keypair for packaging agents and tests. Never ship the private key. */
export function generateReleaseKeyPair() {
  return generateKeyPairSync("ed25519");
}
