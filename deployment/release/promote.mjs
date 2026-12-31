import { createHash } from "node:crypto";
import {
  existsSync,
  mkdirSync,
  readFileSync,
  renameSync,
  rmSync,
  writeFileSync,
} from "node:fs";
import { basename, dirname, join, resolve } from "node:path";
import { pathToFileURL } from "node:url";
import { canonicalJson } from "../../apps/desktop/updater/manifest-signing.mjs";
import { validateReleaseManifest } from "./release-contracts.mjs";
import { verifyRelease } from "./verify-release.mjs";

/**
 * Controlled promotion state machine (T1.4.5, ADR-010).
 *
 * States: candidate -> verified -> approved -> site_qualified -> activated, plus rejected and
 * rolled_back. Every transition is an append-only, hash-chained record bound to the release
 * manifest digest and the actor identity/role. Promotion tooling is run by humans/operators with
 * their own credentials; CI workflows may only produce candidates and evidence and never invoke
 * these transitions (enforced by a workflow boundary test).
 */
export const PROMOTION_RECORD_FILE = "promotion-record.json";
export const PROMOTION_SCHEMA_VERSION = 1;
export const PROMOTION_STATES = [
  "candidate",
  "verified",
  "approved",
  "site_qualified",
  "activated",
  "rejected",
  "rolled_back",
];
export const PROMOTION_ROLES = ["builder", "verifier", "approver", "site_qualifier", "operator"];

export const ALLOWED_TRANSITIONS = {
  candidate: ["verified", "rejected"],
  verified: ["approved", "rejected"],
  approved: ["site_qualified", "rejected"],
  site_qualified: ["activated", "rejected"],
  activated: ["rolled_back"],
  rejected: [],
  rolled_back: [],
};

const STAGE_ROLES = {
  candidate: ["builder"],
  verified: ["verifier"],
  approved: ["approver"],
  site_qualified: ["site_qualifier"],
  activated: ["operator"],
  rolled_back: ["operator"],
  rejected: ["verifier", "approver", "operator"],
};

const ROLE_LABELS = {
  builder: "builder",
  verifier: "verifier",
  approver: "approver",
  site_qualifier: "site qualifier",
  operator: "operator",
};

// A new stage actor must not equal any of these prior-stage actors (pairwise separation of duties).
const SEPARATION_FORBIDDEN_ROLES = {
  verified: ["builder"],
  approved: ["builder", "verifier"],
  site_qualified: ["builder", "verifier", "approver"],
  activated: ["builder", "verifier", "approver", "site_qualifier"],
  rolled_back: ["builder", "verifier", "approver", "site_qualifier"],
  rejected: ["builder"],
};

const ACTION_FOR_STAGE = {
  candidate: "init",
  verified: "verify",
  approved: "approve",
  site_qualified: "site-qualify",
  activated: "activate",
  rolled_back: "rollback",
  rejected: "reject",
};

const SHA256_PATTERN = /^[0-9a-f]{64}$/;
const SITE_ID_PATTERN = /^[a-z0-9][a-z0-9-]{1,63}$/;

function sha256Text(value) {
  return createHash("sha256").update(value).digest("hex");
}

function sha256Bytes(buffer) {
  return createHash("sha256").update(buffer).digest("hex");
}

function isNonEmptyString(value) {
  return typeof value === "string" && value.trim().length > 0;
}

function isIsoTimestamp(value) {
  return typeof value === "string" && !Number.isNaN(Date.parse(value));
}

export function allowedNextStates(state) {
  return ALLOWED_TRANSITIONS[state] ?? [];
}

/**
 * Atomically writes a file via temp-file + rename. `fsOps` is injectable so tests can simulate an
 * interrupted/failed write and assert that the previous state file remains intact.
 */
export function writeFileAtomically(
  filePath,
  content,
  {
    writeFile = writeFileSync,
    rename = renameSync,
    remove = rmSync,
    makeDirectory = mkdirSync,
  } = {},
) {
  const directory = dirname(filePath);
  makeDirectory(directory, { recursive: true });
  const temporaryPath = `${filePath}.${process.pid}.tmp`;
  try {
    writeFile(temporaryPath, content, "utf8");
    rename(temporaryPath, filePath);
  } catch (error) {
    try {
      remove(temporaryPath, { force: true });
    } catch {
      // best-effort cleanup; the original target file was never touched
    }
    throw error;
  }
}

function separationProblem(history, stage, identity) {
  const forbidden = SEPARATION_FORBIDDEN_ROLES[stage] ?? [];
  for (const record of history) {
    if (forbidden.includes(record.actor.role) && record.actor.identity === identity) {
      const stageLabel = ROLE_LABELS[STAGE_ROLES[stage]?.[0] ?? stage] ?? stage;
      return `${stageLabel} identity '${identity}' must differ from ${ROLE_LABELS[record.actor.role]} '${identity}' (separation of duties)`;
    }
  }
  return null;
}

function validateEvidence(stage, evidence, field, problems) {
  if (!evidence || typeof evidence !== "object" || Array.isArray(evidence)) {
    problems.push(`${field} must be an object`);
    return;
  }
  const requireReference = (label = "reference") => {
    if (!isNonEmptyString(evidence[label])) problems.push(`${field}.${label} is required`);
  };
  const requireType = (expected) => {
    if (evidence.type !== expected) problems.push(`${field}.type must be '${expected}' for stage ${stage}`);
  };

  switch (stage) {
    case "candidate":
      requireType("release-bundle");
      requireReference();
      break;
    case "verified":
      requireType("verification-report");
      requireReference();
      if (evidence.verified !== true) problems.push(`${field}.verified must be true for stage verified`);
      if (evidence.releaseReady !== true) problems.push(`${field}.releaseReady must be true for stage verified`);
      if (evidence.signatureState !== "signed") problems.push(`${field}.signatureState must be 'signed' for stage verified`);
      break;
    case "approved":
      requireType("approval");
      requireReference();
      break;
    case "site_qualified":
      requireType("site-qualification");
      requireReference();
      if (typeof evidence.siteId !== "string" || !SITE_ID_PATTERN.test(evidence.siteId)) {
        problems.push(`${field}.siteId must be a lowercase site slug`);
      }
      break;
    case "activated":
      requireType("activation");
      requireReference();
      if (evidence.verified !== true) problems.push(`${field}.verified must be true for stage activated`);
      if (evidence.releaseReady !== true) problems.push(`${field}.releaseReady must be true for stage activated`);
      if (evidence.signatureState !== "signed") problems.push(`${field}.signatureState must be 'signed' for stage activated`);
      break;
    case "rolled_back":
      requireType("rollback");
      requireReference();
      if (!isNonEmptyString(evidence.reason)) problems.push(`${field}.reason is required for rollback`);
      if (evidence.previousKnownGood !== null && !isNonEmptyString(evidence.previousKnownGood)) {
        problems.push(`${field}.previousKnownGood must be a non-empty string or null`);
      }
      break;
    case "rejected":
      requireType("rejection");
      if (!isNonEmptyString(evidence.reason)) problems.push(`${field}.reason is required for rejection`);
      break;
    default:
      problems.push(`${field} has unknown stage ${stage}`);
  }
}

function recordDigest(record) {
  const { recordSha256: _ignored, ...payload } = record;
  return sha256Text(canonicalJson(payload));
}

function ledgerDigest(ledger) {
  const { ledgerSha256: _ignored, ...payload } = ledger;
  return sha256Text(canonicalJson(payload));
}

/** Validates a promotion ledger including its hash chain, roles, separation and evidence shapes. */
export function validateLedger(ledger) {
  const problems = [];
  if (!ledger || typeof ledger !== "object" || Array.isArray(ledger)) {
    throw new Error("Invalid promotion record: ledger must be a JSON object");
  }
  if (ledger.schemaVersion !== PROMOTION_SCHEMA_VERSION) {
    problems.push(`schemaVersion must be ${PROMOTION_SCHEMA_VERSION}`);
  }
  if (ledger.application !== "RadPlan Studio") problems.push("application must be 'RadPlan Studio'");

  const release = ledger.release;
  if (!release || typeof release !== "object" || Array.isArray(release)) {
    problems.push("release is required");
  } else {
    if (!isNonEmptyString(release.version)) problems.push("release.version is required");
    if (!SHA256_PATTERN.test(release.manifestSha256 ?? "")) problems.push("release.manifestSha256 must be a lowercase SHA-256");
    if (!["signed", "unsigned"].includes(release.signatureState)) problems.push("release.signatureState must be signed or unsigned");
    if (typeof release.releaseReady !== "boolean") problems.push("release.releaseReady must be boolean");
  }

  if (!PROMOTION_STATES.includes(ledger.currentState)) {
    problems.push(`currentState must be one of ${PROMOTION_STATES.join(", ")}`);
  }
  if (ledger.promotionId !== `prom-${(release?.manifestSha256 ?? "").slice(0, 16)}`) {
    problems.push("promotionId does not match the release manifest digest");
  }

  if (!Array.isArray(ledger.history) || ledger.history.length === 0) {
    problems.push("history must be a non-empty array");
  } else {
    for (const [index, record] of ledger.history.entries()) {
      const field = `history[${index}]`;
      if (!record || typeof record !== "object" || Array.isArray(record)) {
        problems.push(`${field} must be an object`);
        continue;
      }
      const previous = ledger.history[index - 1] ?? null;
      if (record.sequence !== index + 1) problems.push(`${field}.sequence must be ${index + 1}`);
      if (!PROMOTION_STATES.includes(record.stage)) {
        problems.push(`${field}.stage is invalid: ${record.stage}`);
      }
      const expectedFrom = previous ? previous.stage : null;
      if ((record.fromState ?? null) !== expectedFrom) {
        problems.push(`${field}.fromState must be ${expectedFrom === null ? "null" : `'${expectedFrom}'`}`);
      }
      if (index === 0 && record.stage !== "candidate") {
        problems.push(`${field}.stage must be 'candidate' for the first record`);
      }
      if (previous && !(ALLOWED_TRANSITIONS[previous.stage] ?? []).includes(record.stage)) {
        problems.push(`${field}.stage '${record.stage}' is not allowed from state '${previous.stage}'`);
      }
      const actor = record.actor;
      if (!actor || typeof actor !== "object" || Array.isArray(actor)) {
        problems.push(`${field}.actor is required`);
      } else {
        if (!isNonEmptyString(actor.identity)) problems.push(`${field}.actor.identity is required`);
        if (!PROMOTION_ROLES.includes(actor.role)) problems.push(`${field}.actor.role is invalid`);
        const allowedRoles = STAGE_ROLES[record.stage] ?? [];
        if (!allowedRoles.includes(actor.role)) {
          problems.push(`${field}.actor.role '${actor.role}' is not allowed for stage ${record.stage}`);
        }
        if (isNonEmptyString(actor.identity)) {
          const separation = separationProblem(ledger.history.slice(0, index), record.stage, actor.identity);
          if (separation) problems.push(`${field}: ${separation}`);
        }
      }
      if (!isIsoTimestamp(record.timestamp)) {
        problems.push(`${field}.timestamp must be a valid ISO-8601 timestamp`);
      } else if (previous && Date.parse(record.timestamp) < Date.parse(previous.timestamp)) {
        problems.push(`${field}.timestamp must not precede the previous transition`);
      }
      if (record.manifestSha256 !== release?.manifestSha256) {
        problems.push(`${field}.manifestSha256 must match release.manifestSha256`);
      }
      validateEvidence(record.stage, record.evidence, `${field}.evidence`, problems);
      if (record.previousRecordSha256 !== (previous ? previous.recordSha256 : null)) {
        problems.push(`${field}.previousRecordSha256 does not match the previous record digest`);
      }
      if (!SHA256_PATTERN.test(record.recordSha256 ?? "")) {
        problems.push(`${field}.recordSha256 must be a lowercase SHA-256`);
      } else if (recordDigest(record) !== record.recordSha256) {
        problems.push(`${field}.recordSha256 does not match its content; the record was tampered with`);
      }
    }
    const lastStage = ledger.history.at(-1)?.stage;
    if (ledger.currentState !== lastStage) {
      problems.push(`currentState '${ledger.currentState}' does not match the last recorded stage '${lastStage}'`);
    }
  }

  if (release && typeof release === "object") {
    const confirmed = Array.isArray(ledger.history)
      ? ledger.history.some((record) => record?.stage === "verified" || record?.stage === "activated")
      : false;
    if (confirmed && (release.signatureState !== "signed" || release.releaseReady !== true)) {
      problems.push("release.signatureState must be 'signed' and releaseReady true once a verified/activated stage is recorded");
    }
  }

  if (!SHA256_PATTERN.test(ledger.ledgerSha256 ?? "")) {
    problems.push("ledgerSha256 must be a lowercase SHA-256");
  } else if (ledgerDigest(ledger) !== ledger.ledgerSha256) {
    problems.push("ledgerSha256 does not match its content; the promotion record was tampered with");
  }

  if (problems.length > 0) throw new Error(`Invalid promotion record: ${problems.join("; ")}`);
  return true;
}

export function loadLedger(stateDirectory) {
  const recordPath = join(resolve(stateDirectory), PROMOTION_RECORD_FILE);
  if (!existsSync(recordPath)) {
    throw new Error(`Promotion record not found: ${recordPath}. Run 'promote.mjs init' to register a release candidate first.`);
  }
  let ledger;
  try {
    ledger = JSON.parse(readFileSync(recordPath, "utf8"));
  } catch (error) {
    throw new Error(`Promotion record is not valid JSON (${recordPath}): ${error.message}`);
  }
  try {
    validateLedger(ledger);
  } catch (error) {
    throw new Error(`Promotion record failed integrity validation (${recordPath}): ${error.message}`);
  }
  return ledger;
}

function saveLedger(stateDirectory, ledger) {
  validateLedger(ledger);
  const recordPath = join(resolve(stateDirectory), PROMOTION_RECORD_FILE);
  writeFileAtomically(recordPath, `${JSON.stringify(ledger, null, 2)}\n`);
}

function appendRecord(ledger, stage, actor, timestamp, evidence) {
  const previous = ledger.history.at(-1) ?? null;
  const record = {
    sequence: ledger.history.length + 1,
    stage,
    fromState: previous ? previous.stage : null,
    actor,
    timestamp,
    manifestSha256: ledger.release.manifestSha256,
    evidence,
    previousRecordSha256: previous ? previous.recordSha256 : null,
  };
  record.recordSha256 = recordDigest(record);
  const next = {
    ...ledger,
    currentState: stage,
    history: [...ledger.history, record],
  };
  return { ...next, ledgerSha256: ledgerDigest(next) };
}

function normalizeTimestamp(value, previousTimestamp) {
  if (value === undefined) return new Date().toISOString();
  if (!isIsoTimestamp(value)) throw new Error(`timestamp must be a valid ISO-8601 timestamp (got ${JSON.stringify(value)})`);
  const normalized = new Date(value).toISOString();
  if (previousTimestamp && Date.parse(normalized) < Date.parse(previousTimestamp)) {
    throw new Error(`timestamp ${normalized} precedes the previous transition at ${previousTimestamp}`);
  }
  return normalized;
}

function requireState(ledger, expectedState, transition) {
  if (ledger.currentState === expectedState) return;
  const allowed = allowedNextStates(ledger.currentState);
  const allowedText = allowed.length > 0 ? allowed.join(", ") : "none (terminal state)";
  throw new Error(
    `Transition '${transition}' rejected: current state is '${ledger.currentState}'; allowed next states: ${allowedText}. Precondition failed: stage '${expectedState}' must be reached before '${transition}'.`,
  );
}

function actorForStage(ledger, stage, actorIdentity, role, transition, timestamp) {
  if (!isNonEmptyString(actorIdentity)) throw new Error("Actor identity is required (--actor <identity>).");
  const allowedRoles = STAGE_ROLES[stage] ?? [];
  if (!allowedRoles.includes(role)) {
    throw new Error(
      `Transition '${transition}' rejected: actor role '${role}' is not allowed; required role '${allowedRoles[0]}'.`,
    );
  }
  const separation = separationProblem(ledger.history, stage, actorIdentity.trim());
  if (separation) {
    throw new Error(`Transition '${transition}' rejected: ${separation}.`);
  }
  const normalizedTimestamp = normalizeTimestamp(timestamp, ledger.history.at(-1)?.timestamp);
  return { actor: { identity: actorIdentity.trim(), role }, timestamp: normalizedTimestamp };
}

function readReleaseManifest(releaseDirectory) {
  if (!isNonEmptyString(releaseDirectory)) throw new Error("Release directory is required (--release-dir <dir>).");
  const manifestPath = join(resolve(releaseDirectory), "release-manifest.json");
  if (!existsSync(manifestPath)) throw new Error(`Release manifest not found: ${manifestPath}`);
  const bytes = readFileSync(manifestPath);
  let manifest;
  try {
    manifest = JSON.parse(bytes.toString("utf8"));
  } catch (error) {
    throw new Error(`Release manifest is not valid JSON (${manifestPath}): ${error.message}`);
  }
  try {
    validateReleaseManifest(manifest);
  } catch (error) {
    throw new Error(`Release manifest is invalid: ${error.message}`);
  }
  return { manifest, manifestSha256: sha256Bytes(bytes), manifestPath };
}

function requireManifestBinding(ledger, manifestSha256, transition) {
  if (manifestSha256 !== ledger.release.manifestSha256) {
    throw new Error(
      `Transition '${transition}' rejected: release manifest digest mismatch: promotion record pins ${ledger.release.manifestSha256}, supplied bundle has ${manifestSha256}; a different release cannot be promoted under this record.`,
    );
  }
}

function requireTransitioned(ledger, previousState, nextState) {
  if (ledger.currentState !== nextState) {
    throw new Error(`Internal error: expected state '${nextState}' after transition from '${previousState}'.`);
  }
}

export async function initializePromotion({
  releaseDirectory,
  stateDirectory,
  actor,
  reference,
  timestamp,
} = {}) {
  if (!isNonEmptyString(stateDirectory)) throw new Error("State directory is required (--state-dir <dir>).");
  const recordPath = join(resolve(stateDirectory), PROMOTION_RECORD_FILE);
  if (existsSync(recordPath)) {
    throw new Error(`Promotion record already exists at ${recordPath}; use a transition command or a new state directory.`);
  }
  if (!isNonEmptyString(actor)) throw new Error("Actor identity is required (--actor <identity>).");
  const { manifest, manifestSha256 } = readReleaseManifest(releaseDirectory);
  const normalizedTimestamp = normalizeTimestamp(timestamp, null);
  const evidenceReference = isNonEmptyString(reference) ? reference.trim() : basename(resolve(releaseDirectory));
  const record = appendRecord(
    {
      schemaVersion: PROMOTION_SCHEMA_VERSION,
      promotionId: `prom-${manifestSha256.slice(0, 16)}`,
      application: "RadPlan Studio",
      release: {
        version: manifest.version,
        manifestSha256,
        signatureState: manifest.signature.state,
        releaseReady: manifest.releaseReady,
      },
      currentState: "candidate",
      history: [],
    },
    "candidate",
    { identity: actor.trim(), role: "builder" },
    normalizedTimestamp,
    { type: "release-bundle", reference: evidenceReference },
  );
  validateLedger(record);
  saveLedger(stateDirectory, record);
  return record;
}

export async function transitionVerify({
  releaseDirectory,
  stateDirectory,
  actor,
  trustedKeysDirectory,
  timestamp,
} = {}) {
  const ledger = loadLedger(stateDirectory);
  requireState(ledger, "candidate", "verify");
  const { actor: actorRecord, timestamp: normalizedTimestamp } = actorForStage(
    ledger,
    "verified",
    actor,
    "verifier",
    "verify",
    timestamp,
  );
  const { manifestSha256 } = readReleaseManifest(releaseDirectory);
  requireManifestBinding(ledger, manifestSha256, "verify");

  const verification = await verifyRelease({
    releaseDirectory,
    trustedKeysDirectory,
    requireReleaseReady: false,
  });
  if (!verification.verified) {
    throw new Error(`Transition 'verify' rejected: release verification failed: ${verification.reasons.join("; ")}.`);
  }
  if (verification.signatureState !== "signed" || !verification.releaseReady) {
    throw new Error(
      `Transition 'verify' rejected: unsigned or non-release-ready candidate cannot pass verification (signatureState=${verification.signatureState}, releaseReady=${verification.releaseReady}); sign the release bundle with a trusted key first.`,
    );
  }

  const next = appendRecord(ledger, "verified", actorRecord, normalizedTimestamp, {
    type: "verification-report",
    reference: "verify-release",
    verified: true,
    releaseReady: true,
    signatureState: "signed",
  });
  validateLedger(next);
  saveLedger(stateDirectory, next);
  requireTransitioned(next, "candidate", "verified");
  return next;
}

export function transitionApprove({ stateDirectory, actor, evidenceReference, timestamp } = {}) {
  const ledger = loadLedger(stateDirectory);
  requireState(ledger, "verified", "approve");
  const { actor: actorRecord, timestamp: normalizedTimestamp } = actorForStage(
    ledger,
    "approved",
    actor,
    "approver",
    "approve",
    timestamp,
  );
  if (!isNonEmptyString(evidenceReference)) {
    throw new Error("Transition 'approve' rejected: an approval evidence reference is required (--evidence <reference>).");
  }
  const next = appendRecord(ledger, "approved", actorRecord, normalizedTimestamp, {
    type: "approval",
    reference: evidenceReference.trim(),
  });
  validateLedger(next);
  saveLedger(stateDirectory, next);
  return next;
}

export function transitionSiteQualify({
  stateDirectory,
  actor,
  siteId,
  evidenceReference,
  timestamp,
} = {}) {
  const ledger = loadLedger(stateDirectory);
  requireState(ledger, "approved", "site-qualify");
  const { actor: actorRecord, timestamp: normalizedTimestamp } = actorForStage(
    ledger,
    "site_qualified",
    actor,
    "site_qualifier",
    "site-qualify",
    timestamp,
  );
  if (typeof siteId !== "string" || !SITE_ID_PATTERN.test(siteId)) {
    throw new Error("Transition 'site-qualify' rejected: a lowercase site identifier is required (--site <site-id>).");
  }
  if (!isNonEmptyString(evidenceReference)) {
    throw new Error(
      "Transition 'site-qualify' rejected: site qualification evidence reference is required (--evidence <reference>).",
    );
  }
  const next = appendRecord(ledger, "site_qualified", actorRecord, normalizedTimestamp, {
    type: "site-qualification",
    siteId,
    reference: evidenceReference.trim(),
  });
  validateLedger(next);
  saveLedger(stateDirectory, next);
  return next;
}

export async function transitionActivate({
  releaseDirectory,
  stateDirectory,
  actor,
  trustedKeysDirectory,
  timestamp,
} = {}) {
  const ledger = loadLedger(stateDirectory);
  requireState(ledger, "site_qualified", "activate");
  const { actor: actorRecord, timestamp: normalizedTimestamp } = actorForStage(
    ledger,
    "activated",
    actor,
    "operator",
    "activate",
    timestamp,
  );
  const { manifestSha256 } = readReleaseManifest(releaseDirectory);
  requireManifestBinding(ledger, manifestSha256, "activate");
  if (ledger.release.signatureState !== "signed" || !ledger.release.releaseReady) {
    throw new Error("Transition 'activate' rejected: release is not signed/release-ready; unsigned candidates cannot be activated.");
  }

  const verification = await verifyRelease({
    releaseDirectory,
    trustedKeysDirectory,
    requireReleaseReady: true,
  });
  if (!verification.verified || !verification.releaseReady || verification.signatureState !== "signed") {
    const detail = verification.reasons.length > 0 ? verification.reasons.join("; ") : "releaseReady=false";
    throw new Error(`Transition 'activate' rejected: activation verification failed: ${detail}.`);
  }

  const next = appendRecord(ledger, "activated", actorRecord, normalizedTimestamp, {
    type: "activation",
    reference: "operator-activation",
    verified: true,
    releaseReady: true,
    signatureState: "signed",
  });
  validateLedger(next);
  saveLedger(stateDirectory, next);
  return next;
}

export function transitionRollback({
  stateDirectory,
  actor,
  reason,
  previousKnownGood,
  timestamp,
} = {}) {
  const ledger = loadLedger(stateDirectory);
  requireState(ledger, "activated", "rollback");
  const { actor: actorRecord, timestamp: normalizedTimestamp } = actorForStage(
    ledger,
    "rolled_back",
    actor,
    "operator",
    "rollback",
    timestamp,
  );
  if (!isNonEmptyString(reason)) {
    throw new Error("Transition 'rollback' rejected: a rollback reason is required (--reason <text>).");
  }
  const previous = isNonEmptyString(previousKnownGood) ? previousKnownGood.trim() : null;
  const next = appendRecord(ledger, "rolled_back", actorRecord, normalizedTimestamp, {
    type: "rollback",
    reason: reason.trim(),
    reference: previous ?? "previous-known-good",
    previousKnownGood: previous,
  });
  validateLedger(next);
  saveLedger(stateDirectory, next);
  return next;
}

export function transitionReject({ stateDirectory, actor, role, reason, timestamp } = {}) {
  const ledger = loadLedger(stateDirectory);
  if (ledger.currentState === "activated" || ledger.currentState === "rejected" || ledger.currentState === "rolled_back") {
    const allowed = allowedNextStates(ledger.currentState);
    throw new Error(
      `Transition 'reject' rejected: current state is '${ledger.currentState}'; allowed next states: ${allowed.length > 0 ? allowed.join(", ") : "none (terminal state)"}. Rejection is only allowed before activation.`,
    );
  }
  if (!isNonEmptyString(reason)) {
    throw new Error("Transition 'reject' rejected: a rejection reason is required (--reason <text>).");
  }
  if (!isNonEmptyString(role)) {
    throw new Error("Transition 'reject' rejected: actor role is required (--role verifier|approver|operator).");
  }
  const { actor: actorRecord, timestamp: normalizedTimestamp } = actorForStage(
    ledger,
    "rejected",
    actor,
    role,
    "reject",
    timestamp,
  );
  const next = appendRecord(ledger, "rejected", actorRecord, normalizedTimestamp, {
    type: "rejection",
    reason: reason.trim(),
  });
  validateLedger(next);
  saveLedger(stateDirectory, next);
  return next;
}

function parseCliArguments(argv) {
  const command = argv[0];
  const commands = ["init", "verify", "approve", "site-qualify", "activate", "rollback", "reject", "status"];
  if (!commands.includes(command)) {
    throw new Error(`Usage: promote.mjs <${commands.join("|")}> [options]`);
  }
  const options = {};
  for (let index = 1; index < argv.length; index += 1) {
    const flag = argv[index];
    if (flag === "--json") {
      options.json = true;
      continue;
    }
    if (!flag.startsWith("--")) throw new Error(`Unexpected argument: ${flag}`);
    const value = argv[index + 1];
    if (value === undefined || value.startsWith("--")) throw new Error(`Missing value for ${flag}`);
    index += 1;
    const key = {
      "--state-dir": "stateDirectory",
      "--release-dir": "releaseDirectory",
      "--actor": "actor",
      "--trusted-keys": "trustedKeysDirectory",
      "--reference": "reference",
      "--evidence": "evidenceReference",
      "--site": "siteId",
      "--reason": "reason",
      "--previous-known-good": "previousKnownGood",
      "--role": "role",
      "--timestamp": "timestamp",
    }[flag];
    if (!key) throw new Error(`Unknown argument: ${flag}`);
    options[key] = value;
  }
  return { command, options };
}

export async function runCli(argv) {
  const { command, options } = parseCliArguments(argv);
  let ledger;
  switch (command) {
    case "init":
      ledger = await initializePromotion(options);
      break;
    case "verify":
      ledger = await transitionVerify(options);
      break;
    case "approve":
      ledger = transitionApprove(options);
      break;
    case "site-qualify":
      ledger = transitionSiteQualify(options);
      break;
    case "activate":
      ledger = await transitionActivate(options);
      break;
    case "rollback":
      ledger = transitionRollback(options);
      break;
    case "reject":
      ledger = transitionReject(options);
      break;
    case "status":
      ledger = loadLedger(options.stateDirectory);
      break;
    default:
      throw new Error(`Unknown command: ${command}`);
  }
  const output = {
    promotionId: ledger.promotionId,
    release: ledger.release,
    currentState: ledger.currentState,
    allowedNextStates: allowedNextStates(ledger.currentState),
    lastRecordSha256: ledger.history.at(-1)?.recordSha256 ?? null,
  };
  console.log(options.json ? JSON.stringify({ ...output, ledger }, null, 2) : `${ledger.release.version} ${ledger.currentState}`);
  return ledger;
}

const invokedDirectly = process.argv[1] !== undefined && import.meta.url === pathToFileURL(process.argv[1]).href;
if (invokedDirectly) {
  (async () => {
    try {
      await runCli(process.argv.slice(2));
    } catch (error) {
      console.error(`promote: ${error.message}`);
      process.exitCode = 1;
    }
  })();
}
