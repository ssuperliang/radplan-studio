import { createHash } from "node:crypto";
import { openSync, readdirSync, readSync, statSync, closeSync } from "node:fs";
import { join, posix } from "node:path";

export const BACKUP_MANIFEST_SCHEMA_VERSION = 1;
export const BACKUP_MANIFEST_FILE = "backup-manifest.json";
export const BACKUP_TOOL_VERSION = "1.0.0";
export const SHA256_PATTERN = /^[0-9a-f]{64}$/;

/** Members a complete bundle must carry; the audit schema is mandatory (T1.5.5). */
export const REQUIRED_MEMBERS = ["databaseDump", "auditSchema", "artifactStore", "configuration"];

/** Patterns that must never appear in a configuration snapshot (secret material fails closed). */
export const SECRET_MATERIAL_PATTERN =
  /(^|[^a-z])(password|passwd|pwd|secret|api[_-]?key|private[_-]?key|connection[_-]?string|authorization|bearer)[^a-z]/i;

const SECRET_KEY_TOKEN = /(password|passwd|pwd|secret|api[_-]?key|private[_-]?key|connection[_-]?string|authorization|bearer)/i;
const SAFE_REFERENCE_SUFFIX = /(reference|ref|name|path|uri|provider)$/i;

/**
 * Scans configuration text for secret-like keys. Keys suffixed with reference/ref/name/path/uri
 * carry secret REFERENCES (allowed); any other key naming a secret token fails closed.
 */
export function containsSecretMaterial(text) {
  if (SECRET_MATERIAL_PATTERN.test(text)) {
    return true;
  }
  // Leaf assignments only: container keys such as {"Secrets": {...}} are not values themselves.
  const keyPattern = /(?:^|[{,\[])\s*["']?([A-Za-z0-9_][A-Za-z0-9_.-]*)["']?\s*[:=]\s*([^\s,\]}\n]*)/gm;
  let match;
  while ((match = keyPattern.exec(text)) !== null) {
    const key = match[1];
    const value = match[2];
    if (value.startsWith("{") || value.startsWith("[")) {
      continue;
    }
    if (SECRET_KEY_TOKEN.test(key) && !SAFE_REFERENCE_SUFFIX.test(key)) {
      return true;
    }
  }
  return false;
}

export function sha256FileStreaming(filePath) {
  const hash = createHash("sha256");
  // Read in chunks via a FileHandle to avoid loading large dumps into memory.
  const fd = openSync(filePath, "r");
  try {
    const buffer = Buffer.alloc(1024 * 1024);
    let read = 0;
    while ((read = readSync(fd, buffer, 0, buffer.length, null)) > 0) {
      hash.update(buffer.subarray(0, read));
    }
  } finally {
    closeSync(fd);
  }
  return hash.digest("hex");
}

export function sha256Text(text) {
  return createHash("sha256").update(text, "utf8").digest("hex");
}

/**
 * Extracts the audit chain head digest from a PostgreSQL audit-schema dump (review fix, T1.5.5):
 * the manifest's `chainHeadDigest` must be cross-checked against the actual dump contents instead
 * of trusting the caller's `--audit-chain-head` claim. The dump must be plain SQL (`pg_dump`
 * without `-Fc`) that includes the `audit.audit_chain_state` row WITH data. Recognized forms
 * (scanned line-by-line over a streaming read, so large dumps are never fully buffered):
 *   COPY data row:  `audit-chain\t<64-hex>\t<count>\t<timestamp>`
 *   INSERT row:     `INSERT INTO ... audit_chain_state ... VALUES ('audit-chain', '<64-hex>', ...)`
 * Returns null when the dump carries no chain state row (e.g. a schema-only dump) — callers must
 * fail closed in that case, because the head cannot be cross-checked.
 */
export function extractAuditChainHeadDigest(filePath) {
  const fd = openSync(filePath, "r");
  try {
    const buffer = Buffer.alloc(1024 * 1024);
    let remainder = "";
    let read = 0;
    while ((read = readSync(fd, buffer, 0, buffer.length, null)) > 0) {
      remainder += buffer.subarray(0, read).toString("utf8");
      let newline;
      while ((newline = remainder.indexOf("\n")) !== -1) {
        const line = remainder.slice(0, newline);
        remainder = remainder.slice(newline + 1);
        const digest = parseChainStateLine(line);
        if (digest) {
          return digest;
        }
      }
    }
    // Trailing line without a final newline.
    return parseChainStateLine(remainder);
  } finally {
    closeSync(fd);
  }
}

function parseChainStateLine(line) {
  const copyMatch = /^audit-chain\t([0-9a-f]{64})\t/.exec(line);
  if (copyMatch) {
    return copyMatch[1];
  }
  if (/INSERT\s+INTO/i.test(line) && /audit_chain_state/i.test(line)) {
    const insertMatch = /VALUES\s*\(\s*'audit-chain'\s*,\s*'([0-9a-f]{64})'/i.exec(line);
    if (insertMatch) {
      return insertMatch[1];
    }
  }
  return null;
}

/** Canonical JSON: ordinal-sorted object keys, no whitespace (same convention as the release/promotion tooling). */
export function canonicalJson(value) {
  if (value === null || typeof value !== "object") {
    return JSON.stringify(value);
  }
  if (Array.isArray(value)) {
    return `[${value.map(canonicalJson).join(",")}]`;
  }
  const keys = Object.keys(value).filter((key) => value[key] !== undefined).sort((a, b) => (a < b ? -1 : a > b ? 1 : 0));
  return `{${keys.map((key) => `${JSON.stringify(key)}:${canonicalJson(value[key])}`).join(",")}}`;
}

export function manifestDigest(manifest) {
  const { manifestDigest: _ignored, ...payload } = manifest;
  return sha256Text(canonicalJson(payload));
}

/** Posix-relative paths of every regular file below `root`, sorted; artifacts are content-addressed snapshots. */
export function listArtifactFiles(root, directory = root) {
  const entries = [];
  for (const name of readdirSync(directory).sort()) {
    const fullPath = join(directory, name);
    const stats = statSync(fullPath);
    if (stats.isDirectory()) {
      entries.push(...listArtifactFiles(root, fullPath));
    } else if (stats.isFile()) {
      entries.push({
        path: posix.join(posix.relative(root, directory).replaceAll("\\", "/"), name).replace(/^\/+/, ""),
        size: stats.size,
        sha256: sha256FileStreaming(fullPath),
      });
    }
  }
  return entries;
}

export function validateBackupManifest(manifest) {
  const problems = [];
  if (manifest === null || typeof manifest !== "object" || Array.isArray(manifest)) {
    return ["Manifest must be a JSON object."];
  }
  if (manifest.schemaVersion !== BACKUP_MANIFEST_SCHEMA_VERSION) {
    problems.push(`Manifest schemaVersion must be ${BACKUP_MANIFEST_SCHEMA_VERSION}.`);
  }
  if (manifest.application !== "radplan") {
    problems.push('Manifest application must be "radplan".');
  }
  if (typeof manifest.generatedAt !== "string" || Number.isNaN(Date.parse(manifest.generatedAt))) {
    problems.push("Manifest generatedAt must be an ISO-8601 timestamp.");
  }
  if (manifest.restorePoint === null || typeof manifest.restorePoint !== "object") {
    problems.push("Manifest restorePoint is required.");
  } else {
    if (typeof manifest.restorePoint.timestamp !== "string" || Number.isNaN(Date.parse(manifest.restorePoint.timestamp))) {
      problems.push("restorePoint.timestamp must be an ISO-8601 timestamp.");
    }
    if (!manifest.restorePoint.sourceSystem || typeof manifest.restorePoint.sourceSystem !== "string") {
      problems.push("restorePoint.sourceSystem is required (non-identifying system label).");
    }
  }
  if (manifest.members === null || typeof manifest.members !== "object") {
    problems.push("Manifest members are required.");
  } else {
    for (const member of REQUIRED_MEMBERS) {
      if (manifest.members[member] === undefined) {
        problems.push(`Bundle member '${member}' is missing; the audit schema is mandatory coverage (T1.5.5).`);
      }
    }
    for (const [name, member] of Object.entries(manifest.members)) {
      if (typeof member?.path !== "string" || member.path.startsWith("/") || member.path.includes("..")) {
        problems.push(`Member '${name}' path must be a bundle-relative path without traversal.`);
      }
      if (name === "artifactStore") {
        if (!Array.isArray(member.files) || member.files.length === 0) {
          problems.push("Member 'artifactStore' must list its files (path/size/sha256).");
        } else {
          member.files.forEach((file, index) => {
            if (typeof file?.path !== "string" || file.path.startsWith("/") || file.path.includes("..")) {
              problems.push(`artifactStore.files[${index}].path must be a snapshot-relative path without traversal.`);
            }
            if (!Number.isInteger(file?.size) || file.size < 0) {
              problems.push(`artifactStore.files[${index}].size must be a non-negative integer.`);
            }
            if (!SHA256_PATTERN.test(file?.sha256 ?? "")) {
              problems.push(`artifactStore.files[${index}].sha256 must be a lowercase hex SHA-256 digest.`);
            }
          });
        }
        if (!Number.isInteger(member.fileCount) || member.fileCount !== member.files?.length) {
          problems.push("Member 'artifactStore' fileCount must equal the number of listed files.");
        }
        continue;
      }
      if (!Number.isInteger(member?.size) || member.size < 0) {
        problems.push(`Member '${name}' size must be a non-negative integer.`);
      }
      if (!SHA256_PATTERN.test(member?.sha256 ?? "")) {
        problems.push(`Member '${name}' sha256 must be a lowercase hex SHA-256 digest.`);
      }
    }
    if (manifest.members.auditSchema && !SHA256_PATTERN.test(manifest.members.auditSchema.chainHeadDigest ?? "")) {
      problems.push("Member 'auditSchema' must record the audit chain head digest (lowercase hex SHA-256).");
    }
  }
  if (manifest.reactivationGate === null || typeof manifest.reactivationGate !== "object") {
    problems.push("Manifest reactivationGate is required.");
  } else {
    const gate = manifest.reactivationGate;
    if (!["pending", "confirmed"].includes(gate.state)) {
      problems.push('reactivationGate.state must be "pending" or "confirmed".');
    }
    if (gate.state === "confirmed") {
      if (!gate.confirmedBy || typeof gate.confirmedBy !== "string") {
        problems.push('reactivationGate.state "confirmed" requires confirmedBy (operator identity).');
      }
      if (typeof gate.confirmedAt !== "string" || Number.isNaN(Date.parse(gate.confirmedAt))) {
        problems.push('reactivationGate.state "confirmed" requires a confirmedAt ISO-8601 timestamp.');
      }
    } else if (gate.confirmedBy !== null || gate.confirmedAt !== null) {
      problems.push('reactivationGate.state "pending" must not carry confirmation identity/timestamp.');
    }
  }
  if (typeof manifest.manifestDigest !== "string" || !SHA256_PATTERN.test(manifest.manifestDigest)) {
    problems.push("Manifest manifestDigest must be a lowercase hex SHA-256 over the canonical manifest payload.");
  }
  return problems;
}
