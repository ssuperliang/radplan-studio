# Controlled Deployment and Release Promotion

**Status:** Implemented by T1.4.5 (2026-12-31; F1.4 accepted as Done). Tooling and state machine live in
`deployment/release/promote.mjs`; tests in `tools/ci/tests/promotion.test.mjs`.
**Requirements:** TPS-FR-165, TPS-FR-182, TPS-FR-186 — trace links via [ADR-010](../adr/ADR-010-validated-release-pipeline.md) and the [release pipeline](../architecture/release-pipeline.md).
**Related:** [release pipeline](../architecture/release-pipeline.md) · [release tooling](../../deployment/release/README.md) · [versioning and upgrades](../architecture/versioning-and-upgrades.md) · [test dataset governance](test-dataset-governance.md)

## Purpose and boundaries

RadPlan Studio separates **building and proving a release candidate** from **authorising and
activating it at a clinical site**. CI and the release-candidate workflow may build artifacts,
run gates and assemble a signed evidence bundle, but they never approve, site-qualify or activate
a release. Promotion is a controlled, human-run sequence of transitions, each recorded as an
append-only, hash-chained record bound to the exact release manifest digest, the acting identity
and role, a timestamp and an evidence reference.

This document is the independent specification used by the state-machine tests: it defines the
states, allowed transitions, roles, separation-of-duties rules, evidence shapes, record/ledger
schema, tamper/replay checks, atomic write semantics, CLI surface, CI permission boundary and the
relationship to updater rollback (T1.2.5), site acceptance (F5.5) and audit ingestion (F1.5/T1.5.3).

**Non-goals / not claimed here:** real clinical site acceptance or periodic checks (F5.5),
production credentials for operators/approvers, an approval UI or workflow service, production
HSM/KMS-backed signing, target-OS deployment/activation automation, durable/WORM archive storage,
independent audit/penetration testing, and any claim that a real site has been qualified.
Records contain no PHI and no secrets.

## Roles

| Role key | Persona | Stages they may perform | Separation rule (new identity must differ from) |
|---|---|---|---|
| `builder` | Build/release engineer | `candidate` (`init`) | — (first record) |
| `verifier` | Independent verifier | `verified` (`verify`), `rejected` (`reject`) | builder |
| `approver` | Clinical/quality approver | `approved` (`approve`), `rejected` (`reject`) | builder, verifier |
| `site_qualifier` | Site qualification lead | `site_qualified` (`site-qualify`), `rejected` (`reject`) | builder, verifier, approver |
| `operator` | Site operator executing activation/rollback | `activated` (`activate`), `rolled_back` (`rollback`), `rejected` (`reject`) | builder, verifier, approver, site_qualifier |

- Allowed roles per stage are enforced by the state machine **and** re-validated structurally by
  `validateLedger()`.
- Separation of duties compares recorded actor **identities**, not role labels: an identity that
  acted as builder cannot act as verifier, an approver cannot be the builder or verifier, a site
  qualifier cannot be any earlier actor, and the activating/rolling-back operator cannot be any of
  the earlier four roles. Rejection is only forbidden for the builder identity.
- A rejection record requires an explicit role flag (`--role verifier|approver|operator`).

## State machine

```text
candidate ──verify──▶ verified ──approve──▶ approved ──site-qualify──▶ site_qualified ──activate──▶ activated ──rollback──▶ rolled_back
   │                     │                      │                          │
   └─────────────────────┴──────────────────────┴──────────────────────────┴──reject──▶ rejected
```

| Transition | CLI command | From state | Actor role | Preconditions (all fail closed) | Evidence record (`evidence.*`) |
|---|---|---|---|---|---|
| register candidate | `init` | none (record must not exist) | `builder` | `release-manifest.json` exists, parses and passes `validateReleaseManifest`; actor non-empty; state directory has no `promotion-record.json` | `{ type: "release-bundle", reference }` (`reference` defaults to the release directory basename) |
| verify | `verify` | `candidate` | `verifier` | manifest digest equals the pinned `release.manifestSha256`; `verifyRelease()` passes with a trusted key store; bundle must be signed and `releaseReady=true` — unsigned candidates are rejected | `{ type: "verification-report", reference: "verify-release", verified: true, releaseReady: true, signatureState: "signed" }` |
| approve | `approve` | `verified` | `approver` | non-empty `--evidence` reference; approver identity distinct from builder and verifier | `{ type: "approval", reference }` |
| site-qualify | `site-qualify` | `approved` | `site_qualifier` | `--site` matches `^[a-z0-9][a-z0-9-]{1,63}$`; non-empty `--evidence`; identity distinct from builder/verifier/approver | `{ type: "site-qualification", siteId, reference }` |
| activate | `activate` | `site_qualified` | `operator` | manifest digest still matches; ledger release is `signed` and `releaseReady=true`; `verifyRelease()` with `requireReleaseReady: true` passes again against the bundle at activation time; identity distinct from all four prior roles | `{ type: "activation", reference: "operator-activation", verified: true, releaseReady: true, signatureState: "signed" }` |
| rollback | `rollback` | `activated` | `operator` | non-empty `--reason`; `--previous-known-good` optional (non-empty string, default `null`); identity distinct from all four prior roles | `{ type: "rollback", reason, reference: previousKnownGood ?? "previous-known-good", previousKnownGood }` |
| reject | `reject` | `candidate`, `verified`, `approved`, `site_qualified` only | `verifier`, `approver` or `operator` via `--role` | non-empty `--reason`; identity distinct from builder; not allowed from `activated`/terminal states | `{ type: "rejection", reason }` |

`rejected` and `rolled_back` are terminal (`allowedNextStates` is empty). `activated` can only move
to `rolled_back`.

## Transition record and ledger schema

The ledger is stored as `promotion-record.json` in the operator-chosen `--state-dir`:

```json
{
  "schemaVersion": 1,
  "promotionId": "prom-<first 16 hex of release.manifestSha256>",
  "application": "RadPlan Studio",
  "release": {
    "version": "0.1.0",
    "manifestSha256": "<SHA-256 of release-manifest.json bytes>",
    "signatureState": "signed",
    "releaseReady": true
  },
  "currentState": "activated",
  "history": [
    {
      "sequence": 1,
      "stage": "candidate",
      "fromState": null,
      "actor": { "identity": "builder-1", "role": "builder" },
      "timestamp": "2026-12-31T00:00:00.000Z",
      "manifestSha256": "<same digest>",
      "evidence": { "type": "release-bundle", "reference": "release-bundle-v0.1.0" },
      "previousRecordSha256": null,
      "recordSha256": "<SHA-256 of canonical JSON of the record without recordSha256>"
    }
  ],
  "ledgerSha256": "<SHA-256 of canonical JSON of the ledger without ledgerSha256>"
}
```

- `manifestSha256` is the SHA-256 over the **raw bytes** of `release-manifest.json`, computed
  independently at `init` and re-read at `verify` and `activate`.
- `recordSha256` and `ledgerSha256` use the shared `canonicalJson()` from the desktop updater
  signing module (deterministic key ordering), so independent verifiers can recompute them.
- `history[].sequence` is contiguous from 1; `fromState` must equal the previous stage and the
  transition must be allowed by the state table; the first record must be `candidate`;
  `currentState` must equal the last recorded stage.
- `history[].manifestSha256` must equal `release.manifestSha256`; timestamps must be valid
  ISO-8601 and non-decreasing.
- Once any `verified` or `activated` record exists, `validateLedger()` requires
  `release.signatureState === "signed"` and `release.releaseReady === true`. A rehashed ledger
  claiming a confirmed stage for an unsigned release is structurally invalid.
- Evidence objects are validated per stage against the table above (required type, reference,
  flags, site slug, reason, rollback `previousKnownGood` type).

## Tamper, replay and conflict detection

- **Tampered record/ledger:** changing any field without recomputing digests fails
  `recordSha256`/`ledgerSha256` validation; editing the `ledgerSha256` field fails the ledger
  digest; editing an earlier record breaks both its own digest and the next record's
  `previousRecordSha256` link.
- **Skipped stages:** the transition table is checked against the recorded `fromState`/previous
  stage; e.g. removing `approved` yields
  `history[2].stage 'site_qualified' is not allowed from state 'verified'` even if all digests are
  recomputed.
- **Replayed or swapped bundle:** `verify` and `activate` re-read the release manifest and reject a
  digest that differs from the pinned `release.manifestSha256` (`release manifest digest mismatch:
  promotion record pins … supplied bundle has …`). A different release cannot be promoted under an
  existing record; register a new state directory/promotion for the new manifest.
- **Tampering after verification:** the bundle is re-verified (digests, checksums, signatures,
  trusted keys, `releaseReady`) at activation; a modified artifact, removed signature or changed
  manifest fails activation and leaves the ledger at `site_qualified`.
- **Unsigned or non-release-ready bundle:** allowed to be registered as an unsigned candidate, but
  `verify` rejects it and no path exists to `verified`/`activated`; `validateLedger` also rejects a
  forged unsigned confirmed-stage record.
- **Skipped/missing preconditions:** rejected with a message naming the current state, allowed next
  states and the stage that must be reached first; the ledger file is not modified.

## Atomic writes and interruption

- Every ledger write uses `writeFileAtomically()`: write the full JSON to
  `<record-path>.<pid>.tmp` in the same directory, then rename over the target; on any error the
  temporary file is removed best-effort and the previous `promotion-record.json` remains intact.
- All validation happens before the write; a failed transition (precondition, role/separation,
  verification or evidence error) never touches the record and leaves no temporary files.
- The state directory is created when needed. Operators must run transitions sequentially against
  one state directory; no cross-process lock or approval service is included (see release gates).

## CLI

```bash
# 1. Register a candidate (builder)
node deployment/release/promote.mjs init --state-dir /secure/promotions/v0.1.0 \
  --release-dir release --actor builder-1 --reference release-bundle-v0.1.0

# 2. Verify signatures/evidence (verifier; trusted public keys required)
node deployment/release/promote.mjs verify --state-dir /secure/promotions/v0.1.0 \
  --release-dir release --actor verifier-1 --trusted-keys /secure/trusted-keys

# 3. Approve (approver)
node deployment/release/promote.mjs approve --state-dir /secure/promotions/v0.1.0 \
  --actor approver-1 --evidence cab-approval-2026-001

# 4. Record site qualification (site qualifier; evidence owned by F5.5)
node deployment/release/promote.mjs site-qualify --state-dir /secure/promotions/v0.1.0 \
  --actor site-qualifier-1 --site site-a --evidence site-qualification-report

# 5. Activate at the site (operator, human-run; re-verifies the bundle)
node deployment/release/promote.mjs activate --state-dir /secure/promotions/v0.1.0 \
  --release-dir release --actor operator-1 --trusted-keys /secure/trusted-keys

# 6. Roll back an activated release with reason and optional previous known-good
node deployment/release/promote.mjs rollback --state-dir /secure/promotions/v0.1.0 \
  --actor operator-2 --reason "post-activation regression" --previous-known-good 0.0.9

# Reject before activation (role required)
node deployment/release/promote.mjs reject --state-dir /secure/promotions/v0.1.0 \
  --actor reviewer-1 --role verifier --reason "gate summary failed"

# Inspect
node deployment/release/promote.mjs status --state-dir /secure/promotions/v0.1.0 --json
```

- `--timestamp <ISO-8601>` is optional (defaults to now; must not precede the previous record).
  Tests and controlled evidence pass explicit timestamps.
- `--json` prints `{ promotionId, release, currentState, allowedNextStates, lastRecordSha256,
  ledger }`.
- Exit code 1 with an actionable `promote: <message>` on stderr for failed/invalid transitions.
- Signing/verification keys are supplied only via `--trusted-keys` (public keys) and operator
  credentials outside the repository; no credentials are stored in the ledger.

## CI permission boundary

- `.github/workflows/ci.yml` and `.github/workflows/release-candidate.yml` declare
  `permissions: contents: read`, never request `contents: write`, `id-token: write` or
  `actions: write`, and contain no step invoking `promote.mjs`, no `--state-dir`, no
  `promotion-record.json`, no `--trusted-keys`/`site-qualify`/`--previous-known-good` usage and no
  approval/activation credentials.
- Workflow secrets are limited to release signing/packaging inputs (`RADPLAN_RELEASE_SIGNING_KEY`,
  `RADPLAN_RELEASE_PUBLIC_KEY_ID`, desktop manifest/certificate/notarization secrets). CI can only
  produce a candidate bundle; the promotion state machine is run by humans/operators with their
  own credentials on a controlled machine.
- `tools/ci/tests/promotion.test.mjs` asserts these workflow boundaries and the allowed secret set
  so a future workflow change that adds an approval/activation path fails the test suite.

## Relationship to updater rollback, site acceptance and audit

- **T1.2.5 updater rollback** (`apps/desktop/updater`, [versioning and upgrades](../architecture/versioning-and-upgrades.md))
  performs per-machine staged install, activation, rollback, repair and recovery, and already
  handles interrupted operations locally. A promotion `rollback` records the organisational
  decision to return an activated release to `previousKnownGood`; executing the per-machine
  rollback is done by the updater tooling and should reference the same known-good version. The
  promotion ledger does not replace local updater state and the updater does not rewrite the
  ledger.
- **F5.5 site acceptance** owns the actual acceptance tests, periodic checks and the content of
  site qualification evidence. T1.4.5 records only `siteId`, an evidence reference (document/report
  identifier stored in the controlled document system) and the actor/timestamp; it does not
  perform acceptance or claim a site is qualified.
- **F1.5/T1.5.3 audit ingestion:** the ledger is append-only and hash-chained, suitable for
  ingestion as an immutable audit source. An audit service should copy the original
  `promotion-record.json` bytes (or the JSON emitted by `--json`), store its SHA-256, recompute
  `recordSha256`/`previousRecordSha256`/`ledgerSha256` independently, and map each history entry to
  an audit event (`promotionId`, `release.version`, `release.manifestSha256`, `sequence`, `stage`,
  `fromState`, `actor.identity`, `actor.role`, `timestamp`, `evidence`, `recordSha256`,
  `previousRecordSha256`). Ingestion is one-way: the audit service must never edit the promotion
  record.

## Internal test environment exemption (F1.6)

The promotion state machine above does **not** apply to the internal test environment delivered by
F1.6 (`deployment/testenv/`, `.github/workflows/deploy-testenv.yml`). The exemption is valid only
for that environment and only because its tooling is structurally incapable of serving as a
clinical channel:

- **Scope:** the F1.6 internal test environment only (single cloud VM running docker compose with
  synthetic/de-identified data, never PHI). Any future clinical/site deployment remains fully
  subject to the state machine.
- **No registry and no release credentials:** the workflow holds no container-registry push, no
  signing keys and no approval/activation credentials; images move as CI artifacts
  (`docker save`/`scp`), never through a registry.
- **Never invokes the state machine:** the workflow and `deploy.sh` never call
  `deployment/release/promote.mjs` transitions and never touch a `promotion-record.json`.
- **Single host:** deployment targets only the one host named by the `TESTENV_*` secrets.
- **Workflow header marking:** `deploy-testenv.yml` is header-marked "internal test environment
  only" so the file self-declares its non-clinical scope.
- **Tests lock the boundary:** `tools/ci/tests/testenv-deploy.test.mjs` pins the exemption shape
  (no registry, no `promote.mjs` usage, guard job) and the promotion workflow boundary tests in
  `tools/ci/tests/promotion.test.mjs` keep guarding the clinical channel.

The decision is recorded twice: the [F1.6 entry
review](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.6-internal-test-environment-deployment/entry-review.md)
and the security threat model ([T-20](../security/threat-model.md)).

## Explicit release gates not claimed by T1.4.5

- Real clinical site acceptance, periodic checks and qualification evidence content (F5.5).
- Production operator/approver credentials, MFA/SSO integration, approval UI/workflow service and
  production HSM/KMS-backed signing keys and key custody.
- Durable/WORM or backed-up storage of promotion records outside the operator state directory.
- Target-OS deployment, activation and rollback automation on clinical hardware.
- Independent audit, penetration testing and regulatory review of the promotion process.
- Serialisation/locking across concurrent operators and tamper-evident anchoring of the ledger head
  outside the record file (e.g. audit service receipt).

## Tests and evidence

- `tools/ci/tests/promotion.test.mjs` (10 tests): happy path through activation and rollback with
  independent digest-chain recomputation; skipped stages, missing evidence and invalid site slugs
  with state left unchanged and no temp files; role restrictions and separation of duties at every
  stage including structurally rehashed bypass attempts; unsigned candidate rejection, tampered
  artifact before/after verification, removed signature, bundle replay/digest mismatch; ledger
  tampering, chain breaks, timestamp regression, evidence/role violations and skipped-stage
  rehash; rejection and terminal-state rules; atomic-write interruption/cleanup using injected fs
  operations; full CLI flow and fail-closed usage errors; CI workflow permission/secret boundary.
- Local verification (2026-12-31): `node --test tools/ci/tests/promotion.test.mjs` → 10/10 pass;
  `pnpm --filter @radplan/ci-tools test` → 55 tests pass; full `node tools/ci/gates.mjs run --all`
  passes (see [release pipeline](../architecture/release-pipeline.md#tests-and-evidence)).
