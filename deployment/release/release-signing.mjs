import { createPrivateKey, createPublicKey, sign as cryptoSign, verify as cryptoVerify } from "node:crypto";
import { existsSync, mkdirSync, readFileSync, renameSync, statSync, writeFileSync } from "node:fs";
import { basename, dirname } from "node:path";
import { sha256FileStreaming } from "../../apps/desktop/updater/manifest-signing.mjs";

/**
 * Detached release signatures (T1.4.3, ADR-010).
 *
 * Private keys are never stored in the repository: callers pass injected key material
 * (secret/PEM content or a path on the release agent). Missing or malformed key material
 * fails closed before any signature claim is made. A signature record covers the canonical
 * descriptor string of its target (type, file name, byte length, SHA-256) so large files are
 * hashed in bounded chunks and never loaded into memory.
 */
export const RELEASE_SIGNATURE_SCHEMA_VERSION = 1;
export const RELEASE_SIGNATURE_ALGORITHM = "ed25519";
export const DETACHED_SIGNATURE_TYPE = "file";
export const CONTAINER_SIGNATURE_TYPE = "container-image";
const PUBLIC_KEY_ID_PATTERN = /^[A-Za-z0-9][A-Za-z0-9._-]*$/;
const SHA256_PATTERN = /^[0-9a-f]{64}$/;
const CONTAINER_DIGEST_PATTERN = /^sha256:[0-9a-f]{64}$/;

export function validatePublicKeyId(publicKeyId) {
  if (typeof publicKeyId !== "string" || !PUBLIC_KEY_ID_PATTERN.test(publicKeyId)) {
    throw new Error("A stable public key id is required (letters, digits, dot, dash, underscore).");
  }
  return publicKeyId;
}

/**
 * Resolves injected private key material. Accepts PEM content, an existing file path, or a
 * value read from `RADPLAN_RELEASE_SIGNING_KEY` (file path or PEM content). Refuses to sign
 * when no key is configured — callers decide whether an unsigned candidate is allowed.
 */
export function resolveSigningKey({ signingKey, signingKeyFile, env = process.env } = {}) {
  let material = null;
  if (signingKeyFile) {
    if (!existsSync(signingKeyFile)) throw new Error(`Signing key file not found: ${signingKeyFile}`);
    material = readFileSync(signingKeyFile, "utf8");
  } else if (signingKey) {
    material = existsSync(signingKey) ? readFileSync(signingKey, "utf8") : signingKey;
  } else if (env.RADPLAN_RELEASE_SIGNING_KEY) {
    const configured = env.RADPLAN_RELEASE_SIGNING_KEY;
    material = configured.includes("BEGIN") ? configured : existsSync(configured) ? readFileSync(configured, "utf8") : configured;
  }
  if (!material) return null;
  try {
    createPrivateKey(material);
  } catch (error) {
    throw new Error(`Invalid signing key material: ${error.message}`);
  }
  return material;
}

export function detachedSignaturePayload({ type = DETACHED_SIGNATURE_TYPE, fileName, bytes, sha256 }) {
  return `radplan-detached-signature-v1\n${type}\n${fileName}\n${bytes}\n${sha256}\n`;
}

export function containerSignaturePayload({ reference, digest }) {
  return `radplan-container-signature-v1\n${reference}\n${digest}\n`;
}

function signText(payload, signingKey) {
  return cryptoSign(null, Buffer.from(payload, "utf8"), signingKey).toString("base64");
}

function verifyText(payload, signatureValue, publicKey) {
  try {
    return cryptoVerify(null, Buffer.from(payload, "utf8"), publicKey, Buffer.from(signatureValue, "base64"));
  } catch {
    return false;
  }
}

/** Builds a detached signature record for a file without writing anything. */
export function createDetachedFileSignature(targetPath, { signingKey, publicKeyId }) {
  validatePublicKeyId(publicKeyId);
  if (!signingKey) throw new Error("A signing key is required to create a detached signature.");
  if (!existsSync(targetPath)) throw new Error(`Signature target not found: ${targetPath}`);
  const bytes = statSync(targetPath).size;
  const sha256 = sha256FileStreaming(targetPath);
  const fileName = basename(targetPath);
  const payload = detachedSignaturePayload({ type: DETACHED_SIGNATURE_TYPE, fileName, bytes, sha256 });
  return {
    schemaVersion: RELEASE_SIGNATURE_SCHEMA_VERSION,
    type: DETACHED_SIGNATURE_TYPE,
    algorithm: RELEASE_SIGNATURE_ALGORITHM,
    publicKeyId,
    target: { fileName, bytes, sha256 },
    signature: signText(payload, signingKey),
  };
}

export function validateDetachedSignatureRecord(record) {
  if (!record || typeof record !== "object" || Array.isArray(record)) {
    throw new Error("Detached signature must be a JSON object");
  }
  if (record.schemaVersion !== RELEASE_SIGNATURE_SCHEMA_VERSION) {
    throw new Error(`Detached signature schemaVersion must be ${RELEASE_SIGNATURE_SCHEMA_VERSION}`);
  }
  if (record.type !== DETACHED_SIGNATURE_TYPE) throw new Error("Detached signature type must be 'file'");
  if (record.algorithm !== RELEASE_SIGNATURE_ALGORITHM) {
    throw new Error(`Detached signature algorithm must be '${RELEASE_SIGNATURE_ALGORITHM}'`);
  }
  validatePublicKeyId(record.publicKeyId);
  if (!record.target || typeof record.target !== "object") throw new Error("Detached signature target is required");
  if (typeof record.target.fileName !== "string" || record.target.fileName.length === 0) {
    throw new Error("Detached signature target.fileName is required");
  }
  if (!Number.isInteger(record.target.bytes) || record.target.bytes < 0) {
    throw new Error("Detached signature target.bytes must be a non-negative integer");
  }
  if (!SHA256_PATTERN.test(record.target.sha256 ?? "")) {
    throw new Error("Detached signature target.sha256 must be a lowercase SHA-256");
  }
  if (typeof record.signature !== "string" || record.signature.length === 0) {
    throw new Error("Detached signature value is required");
  }
  return record;
}

export function writeDetachedSignatureFile(targetPath, outputPath, options) {
  const record = createDetachedFileSignature(targetPath, options);
  validateDetachedSignatureRecord(record);
  mkdirSync(dirname(outputPath), { recursive: true });
  const temporaryPath = `${outputPath}.${process.pid}.tmp`;
  writeFileSync(temporaryPath, `${JSON.stringify(record, null, 2)}\n`, "utf8");
  renameSync(temporaryPath, outputPath);
  return record;
}

/**
 * Verifies a detached signature record against the trusted public key store
 * (`<publicKeyId>.pub` PEM). Fails closed on missing key store, unknown key, tampered file
 * metadata or invalid signature.
 */
export function verifyDetachedFileSignature(targetPath, record, trustedKeysDirectory) {
  validateDetachedSignatureRecord(record);
  if (!trustedKeysDirectory) {
    throw new Error("A trusted key store is required to verify a detached signature.");
  }
  if (!existsSync(targetPath)) throw new Error(`Signed target not found: ${targetPath}`);
  const keyPath = `${trustedKeysDirectory}/${record.publicKeyId}.pub`;
  if (!existsSync(keyPath)) {
    throw new Error(`Signing key '${record.publicKeyId}' is not pinned in the trusted key store (${trustedKeysDirectory}).`);
  }
  const bytes = statSync(targetPath).size;
  const sha256 = sha256FileStreaming(targetPath);
  if (bytes !== record.target.bytes) {
    throw new Error(`Detached signature target byte length mismatch for ${basename(targetPath)}: record says ${record.target.bytes}, actual ${bytes}`);
  }
  if (sha256 !== record.target.sha256) {
    throw new Error(`Detached signature target SHA-256 mismatch for ${basename(targetPath)}: record says ${record.target.sha256}, actual ${sha256}`);
  }
  if (basename(targetPath) !== record.target.fileName) {
    throw new Error(`Detached signature target file name mismatch: record says ${record.target.fileName}, actual ${basename(targetPath)}`);
  }
  const publicKey = createPublicKey(readFileSync(keyPath));
  const payload = detachedSignaturePayload({
    type: DETACHED_SIGNATURE_TYPE,
    fileName: record.target.fileName,
    bytes: record.target.bytes,
    sha256: record.target.sha256,
  });
  if (!verifyText(payload, record.signature, publicKey)) {
    throw new Error(`Detached signature for ${record.target.fileName} does not match its content or approved key '${record.publicKeyId}'.`);
  }
  return { publicKeyId: record.publicKeyId, fileName: record.target.fileName, sha256: record.target.sha256 };
}

/** Container image signing hook record over the image reference and immutable digest. */
export function signContainerImage({ imageReference, imageDigest, signingKey, publicKeyId, signedAt = new Date().toISOString() }) {
  if (typeof imageReference !== "string" || imageReference.trim().length === 0) {
    throw new Error("Container image reference is required for signing.");
  }
  if (typeof imageDigest !== "string" || !CONTAINER_DIGEST_PATTERN.test(imageDigest)) {
    throw new Error("Container image digest must be an immutable sha256:<64 hex> digest.");
  }
  validatePublicKeyId(publicKeyId);
  if (!signingKey) {
    throw new Error("Container image signing requires injected release credentials; no key is stored in the repository.");
  }
  const payload = containerSignaturePayload({ reference: imageReference, digest: imageDigest });
  return {
    schemaVersion: RELEASE_SIGNATURE_SCHEMA_VERSION,
    type: CONTAINER_SIGNATURE_TYPE,
    algorithm: RELEASE_SIGNATURE_ALGORITHM,
    publicKeyId,
    image: { reference: imageReference, digest: imageDigest },
    signedAt: new Date(signedAt).toISOString(),
    signature: signText(payload, signingKey),
  };
}

export function validateContainerSignatureRecord(record) {
  if (!record || typeof record !== "object" || Array.isArray(record)) {
    throw new Error("Container signature must be a JSON object");
  }
  if (record.schemaVersion !== RELEASE_SIGNATURE_SCHEMA_VERSION) {
    throw new Error(`Container signature schemaVersion must be ${RELEASE_SIGNATURE_SCHEMA_VERSION}`);
  }
  if (record.type !== CONTAINER_SIGNATURE_TYPE) throw new Error("Container signature type must be 'container-image'");
  if (record.algorithm !== RELEASE_SIGNATURE_ALGORITHM) {
    throw new Error(`Container signature algorithm must be '${RELEASE_SIGNATURE_ALGORITHM}'`);
  }
  validatePublicKeyId(record.publicKeyId);
  if (!record.image || typeof record.image !== "object") throw new Error("Container signature image is required");
  if (typeof record.image.reference !== "string" || record.image.reference.trim().length === 0) {
    throw new Error("Container signature image.reference is required");
  }
  if (!CONTAINER_DIGEST_PATTERN.test(record.image.digest ?? "")) {
    throw new Error("Container signature image.digest must be a sha256 digest");
  }
  if (typeof record.signature !== "string" || record.signature.length === 0) {
    throw new Error("Container signature value is required");
  }
  return record;
}

export function verifyContainerImageSignature(record, trustedKeysDirectory) {
  validateContainerSignatureRecord(record);
  if (!trustedKeysDirectory) throw new Error("A trusted key store is required to verify a container signature.");
  const keyPath = `${trustedKeysDirectory}/${record.publicKeyId}.pub`;
  if (!existsSync(keyPath)) {
    throw new Error(`Signing key '${record.publicKeyId}' is not pinned in the trusted key store (${trustedKeysDirectory}).`);
  }
  const publicKey = createPublicKey(readFileSync(keyPath));
  const payload = containerSignaturePayload({ reference: record.image.reference, digest: record.image.digest });
  if (!verifyText(payload, record.signature, publicKey)) {
    throw new Error("Container image signature does not match the image reference/digest or approved key.");
  }
  return { publicKeyId: record.publicKeyId, imageReference: record.image.reference, imageDigest: record.image.digest };
}
