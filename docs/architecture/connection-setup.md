# First-run Connection Setup

**Status:** implemented by T1.2.4 (2026-12-31), provisional design
**Requirements:** AR-009; TPS-FR-165,168–173; T1.2.4
**Related:** [client shell](client-shell.md) · [design change tolerance](../engineering/design-change-tolerance.md)

## First-run flow

A workstation with no stored connection profile is routed to `/connect` before any workspace route. The wizard offers:

1. **Managed server** (default): profile name, server origin and optional explicit proxy origin.
2. **Standalone workspace**: shown but disabled in this connected-client release. It requires a separately installed, licensed and validated local service bundle; selecting it explains why the fields are unavailable and cannot save a profile.
3. **Demonstration workspace**: explicitly labelled, session-only bypass for reviewing the shell without a clinical connection. It never saves a profile or claims clinical connectivity.

A successful connection test saves the profile and opens the workspace. A failed test saves nothing, retains the form values and displays per-check remediation.

## Profile rules and storage

| Rule | Behaviour |
|---|---|
| Server address | Origin only, no path/query/fragment; must be HTTPS except `localhost`, `127.0.0.1` or `[::1]` for development |
| Credentials | Rejected in server and proxy URLs; never stored in the profile. SSO/credentials arrive with T1.3.3 |
| Proxy | Optional `http://`, `https://` or `socks5://` origin without credentials; empty uses OS proxy settings |
| Storage | Versioned browser profile key `radplan.connection.v1`; malformed data fails closed with a named problem and remediation |
| Standalone | Rejected while local service packaging is absent; no hidden fallback to a local database |

## Diagnostics

`diagnoseConnection` runs ordered checks: address, proxy configuration, `/health/live`, `/health/ready`, and `/api/v1/capabilities`. Network and certificate failures are reported together with proxy checks because browser/WebView fetch errors are intentionally opaque.

- TLS validation is **never bypassed**. Guidance directs users to the OS trust store, server certificate name and enterprise proxy/firewall policy.
- A `503` readiness response reports retry guidance and the server `traceId` (RFC 9457).
- An unreadable capability payload fails the connection instead of assuming optional workflows are available.
- Each failed check includes consequence/status, corrective action and, where available, a trace identifier.
- Requests use an 8-second abort timeout; a timeout is presented as a network/retry condition distinct from certificate guidance.

The connection diagnosis is advisory for site capabilities: blocked capabilities remain blocked and are displayed with their counts after a successful connection. Server/client version compatibility is enforced in T1.2.5 — see [version compatibility and upgrades](versioning-and-upgrades.md).

## Boundaries and follow-ups

Profile storage is local and non-clinical. Desktop credential/keychain storage, multiple profiles, certificates as managed-device configuration and SSO are follow-ups; none changes the server-side authorization or capability gates. The wizard layout and diagnostic wording are provisional UI.
