# Version Compatibility, Upgrade, Rollback and Repair

**Status:** implemented by T1.2.5 (2026-12-31), provisional design
**Requirements:** AR-009; TPS-FR-165; T1.2.5
**Related:** [first-run connection](connection-setup.md) · [signed installers](../../deployment/desktop-installers/README.md) · [ADR-023](../adr/ADR-023-desktop-host-prototype.md)

## Version contract

`GET /api/v1/version` is a non-clinical v1 endpoint returning `ServiceVersion`:

| Field | Meaning |
|---|---|
| `product` | `RadPlan Studio` |
| `serverVersion` | Running server release, semver `major.minor.patch` |
| `apiVersion` | HTTP contract version; this client expects `v1` |
| `minimumClientVersion` | Oldest client allowed to open a workspace against this server |
| `minimumServerVersion` | Oldest server build the deployment declares valid |

Server values come from `Server:Version`, `Server:MinimumClientVersion` and `Server:MinimumServerVersion`; invalid formats fail startup. The contract snapshot and generated TypeScript schema include the endpoint.

`evaluateCompatibility` in `@radplan/contracts-client` fails closed on malformed versions, API-version mismatch, outdated client and outdated server. Remediation names the upgrade/rollback action and states that clinical data is preserved. The connection wizard runs it before saving a profile, and the workspace gate re-runs health/version/capability checks on every entry — an incompatible pair never opens the workspace. The server remains authoritative for every request.

## Desktop install layout

```text
<install-root>/
  state/current.json       # active + previous + last-good pointers
  state/journal.json       # in-flight activation/rollback + outcome
  versions/<version>/      # staged, hash-verified package (package.bin + manifest.json)
  data/                    # user settings, connection profile and clinical workspace data
```

`data/` is **never written or rewritten by update operations**. Settings and clinical data live outside versioned directories, so upgrade, rollback and repair cannot remove them. (Clinical data storage itself is implemented by F1.3/F2.1; the invariant is enforced from this task onward.)

## Operations (`apps/desktop/updater/update-controller.mjs`)

| Operation | Behaviour |
|---|---|
| `stage` | Validates manifest identity/platform/signature evidence, package SHA-256/size and absence of SDK/database prerequisites; copies to `versions/<version>` atomically. Does not change the active version or `data/`. |
| `activate` | Requires staged verification; blocks downgrades as upgrades; stops service, atomically updates `current.json`, runs activation hook, starts service. Any hook failure restores the prior pointer and reports whether restoration succeeded. |
| `rollback` | Explicitly switches to verified previous version using the same stop/pointer/start sequence; failure restores the original active pointer. |
| `repair` | Recovers interrupted journals, validates active package, and falls back to verified previous version when active is corrupt. Otherwise fails with reinstall guidance that states `data/` is preserved. |
| `recover` | Restores the last stable pointer from an `activating`/`rolling_back` journal after process interruption. |

CLI wrapper: `node apps/desktop/scripts/upgrade.mjs <status|stage|activate|rollback|repair|recover> --root <install-root> ...`. It requires an explicit root and prints machine-readable results; failures emit code, remediation and rollback status.

## Failure model

- **Unsigned/tampered/wrong platform/downgrade/path traversal** — rejected before state changes.
- **Activation hook or service start fails** — active pointer restores, `journal.json` records `failed`, error includes `rolledBack` and next action.
- **Rollback fails** — original pointer restores; failure includes recovery instruction.
- **Process interrupted mid-activation** — journal identifies `fromVersion`; `recover`/`repair` restores it after verifying its package. Without a restorable version, repair fails closed with reinstall guidance.
- **Active package corruption** — repair verifies previous version and switches to it, retaining the corrupt version for diagnosis.
- **No valid version remains** — no data deletion, explicit reinstall action; workspace remains unusable until repaired.

## Current scope and follow-ups

The controller and CLI are exercised with deterministic filesystem fixtures covering data preservation, hook failure, interrupted journal, corruption and input rejection. Wiring automatic background update checks and UI prompts into the Tauri host, producing signed updater artifacts, and target-OS end-to-end upgrade testing belong to the release pipeline (T1.4.3/F5.5) and require target-OS agents. No updater signing keys or release artifacts exist in the repository.
