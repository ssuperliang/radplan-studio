# Security threat model and control-to-test mapping

**Status:** Baseline established by [T1.3.5](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.3-persistence-identity-and-security/T1.3.5-establish-secrets-and-encryption.md) (2026-12-31) and extended through the E1 exit review (2026-12-31); covers F1.3 platform primitives (persistence, artifacts, authentication, authorization, secrets/encryption/artifact access), F1.5 audit and operational evidence (T-17 audit-trail tampering, T-18 backup bundle integrity, T-19 database-owner trust boundary) and F1.6 internal test environment deployment (T-20 exemption boundary).  
**Requirements:** TPS-FR-163, TPS-FR-164, TPS-FR-183, TPS-FR-184, TPS-FR-185.  
**Review trigger:** any new data store, external interface, identity flow, encryption scheme, artifact delivery path or trust-boundary change; review with the owning feature entry review.

## Scope and assumptions

In scope: the ASP.NET Core host, `RadPlan.Persistence` (PostgreSQL), `RadPlan.Artifacts` (filesystem/S3-compatible store), `RadPlan.Security` (authentication, authorization, secrets, field encryption, certificates, artifact access tokens) and the shared client/UI gates.

Out of scope / not claimed: production HSM/KMS custody, real enterprise IdP integration, production TLS termination, S3 site qualification, backup/encryption-at-rest configuration, clinical workflow safety controls (owned by later features), and client OS credential storage. These are tracked as release gates below.

Assumptions: TLS terminates at a trusted reverse proxy for deployed hosts (`RequireHttpsMetadata=true`, HTTPS S3 and IdP); PostgreSQL and object storage are operated by the site with access restricted to the host; the host runs as a least-privileged service account with mounted secrets; patient data is treated as PHI and never logged.

## Assets and trust boundaries

| Asset | Protection goal |
|---|---|
| External identity tokens and local user accounts | Authenticity, freshness, least privilege, revocation of disabled accounts |
| Clinical data and PHI in API responses/artifacts | Confidentiality, integrity, minimum disclosure, no caching |
| Persistence schema and migrations | Integrity, fail-closed compatibility, no silent drift |
| Secrets and encryption keys | Confidentiality, rotation, no leakage in logs/errors/source |
| Server certificates | Authenticity, expiry visibility, private-key availability |
| Access decisions (roles/permissions/scopes) | Correct enforcement on every request; UI/API parity |

Trust boundaries: browser/desktop client ↔ API; IdP ↔ API; API ↔ PostgreSQL; API ↔ artifact store (filesystem/S3); operator/config ↔ host (mounted secrets/environment); API ↔ future worker queues (later tasks).

## Threats and controls

| ID | Threat | Control | Implementation | Tests | Residual / gate |
|---|---|---|---|---|---|
| T-01 | Forged, unsigned or tampered token | JWT signature, issuer, audience, lifetime, expiration and type validation; HTTPS discovery in OIDC mode; `IncludeErrorDetails=false` | `RadPlanAuthenticationExtensions.BuildValidationParameters`; JwtBearer options | `AuthenticationRegistrationTests`, `Disabled_user_and_invalid_signature_are_denied` | Real IdP key rollover (release gate) |
| T-02 | Test signing key reaches production | `Development` mode rejected when environment is `Production`; OIDC authority must be HTTPS; startup validation | `RadPlanAuthenticationOptionsValidator`, `ValidateOnStart` | `AuthenticationOptionsValidatorTests` (production rejection, HTTPS authority) | Site configuration audit |
| T-03 | Expired session/replay | Lifetime + clock-skew validation; `session_expired` 401 with `WWW-Authenticate: invalid_token`; short-lived access tokens are revalidated per request | JwtBearer validation; `OnChallenge` | `Expired_token_returns_session_expired_problem`, `ArtifactAccessTokenServiceTests` | Token revocation list / IdP logout (later) |
| T-04 | Privilege escalation or role confusion | Closed permission catalog; unknown roles/permissions ignored; least-privilege role matrix; plan edit/approve separation; admin has no clinical permissions; scoped grants never elevate global checks; `RequirePermission` rejects unknown keys at mapping time | `RolePermissionCatalog`, `ClinicalAuthorization`, `PermissionEndpointFilter` | `RolePermissionCatalogTests`, `ClinicalAuthorizationTests`, `AuthorizationHostTests`, `PermissionContext.test.tsx` | Grant administration endpoints/UX (future) |
| T-05 | Disabled or removed user retains access | Disabled accounts fail authentication; roles refreshed from token each login; inactive users denied authorization and token issuance | `UserProvisioner`, `ClinicalAuthorization`, `ArtifactAccessTokenService` | `UserProvisionerTests`, `Disabled_user_and_invalid_signature_are_denied`, `Rejects_invalid_hashes_inactive_users_and_inactive_tokens` | IdP deprovisioning latency/SLA |
| T-06 | Username/identity confusion across issuers | Accounts keyed by `(issuer, subject)` with unique index; issuer required | `UserProvisioner`, `platform.users` | `Provisions_user_once_normalizes_roles_and_updates_identity` | Multi-tenant issuer policy (later) |
| T-07 | PHI leaked through browser/proxy caches | `Cache-Control: no-store`, `Pragma: no-cache`, `X-Content-Type-Options: nosniff` on all `/api` responses including errors; repeated on downloads | `UseNoStoreApiCachePolicy`, `ArtifactEndpoints` | `Api_responses_are_marked_no_store_and_nosniff`, `Planner_issues_short_lived_token_and_downloads_artifact_with_no_store_headers` | CDN/proxy configuration audit |
| T-08 | Stolen artifact URL/token shared or replayed | Download requires authenticated session **and** short-lived HMAC token bound to user + artifact hash; signature compared in constant time; expiry enforced; `artifact.read` permission; admin excluded | `ArtifactAccessTokenService`, `ArtifactEndpoints` | `ArtifactAccessTokenServiceTests`, `Download_denies_missing_tampered_mismatched_tokens_and_unknown_artifacts`, `Admin_without_clinical_artifact_permission_is_denied_issuance_and_download` | Streaming throughput/rate limits (later), pen test |
| T-09 | Corrupt or tampered artifact served | Content-addressed SHA-256; staged verify-before-publish; verify-before-serve; quarantine + `409 artifact_integrity_failed` | `FileSystemArtifactStore`, `S3CompatibleArtifactStore`, `ArtifactService` | `RadPlan.Artifacts.Tests` (11 tests), `ArtifactServiceTests` | Site S3 policy/SSE (release gate) |
| T-10 | Secret disclosure via logs, errors or source | Secrets resolved from mounted files/env only; `SecretValue.ToString()` redacted; errors name references not values; redactor helper; no secret values in configuration samples or tests; file reference traversal rejected | `SecretResolver`, `SecretValue`, `SecretRedactor` | `SecretResolverTests`, `SecretAndArtifactHostTests` missing-key case | Operator log pipeline review |
| T-11 | Weak keys or broken rotation | Base64 32-byte AES-256 keys only; active key must exist; AEAD context binding; legacy ciphertext decryptable during rotation; startup validation of configured keys | `FieldEncryptionService`, `FieldEncryptionOptionsValidator` | `FieldEncryptionServiceTests` | HSM/KMS custody (release gate) |
| T-12 | Certificate expiry or missing private key causes outage/weak TLS | PFX load with secret-resolved password; private-key presence and expiry checks; expiry warning window; actionable errors without password | `CertificateService` | `CertificateServiceTests` | Automated renewal/production TLS termination (release gate) |
| T-13 | Database schema drift or downgrade | Fail-closed version/migration compatibility checks; readiness unhealthy on pending/unknown migrations; rollback rehearsed | `DatabaseSchemaService`, `SchemaCatalog`, readiness check | `RadPlan.Persistence.Tests` (8 tests), `PersistenceHostTests` | Backup/restore drills (T1.5.5) |
| T-14 | Probing/error detail leakage | Unknown routes `404`, wrong methods `405`, uniform RFC 9457 problems with stable `code` + `traceId`; token error details suppressed; unknown capabilities/permissions fail closed | Pipeline gate middleware, `RadPlanProblemDetailsConvention`, auth challenge events | `AuthenticationHostTests`, `OpenApiContractTests` (404/405/403), `AuthorizationHostTests` | Pen test |
| T-15 | Cross-site/malicious content execution from API payloads | `nosniff`; artifacts served as `application/octet-stream` without inline disposition; JSON API only | `NoStoreCachePolicyExtensions`, `ArtifactEndpoints` | `SecretAndArtifactHostTests` header assertions | Browser/desktop CSP (F1.2 shell) |
| T-16 | Unauthorized clinical actions through API bypassing UI | Server-side `RequirePermission` and `IClinicalAuthorization` on handlers; UI gate only hides controls and consumes server decisions | `PermissionEndpointFilter`, `ClinicalAuthorization`, `PermissionGate` | `AuthorizationHostTests`, `ClinicalAuthorizationTests`, web `SessionAccessPanel.test.tsx` | Clinical endpoint coverage grows with F2–F4; every new endpoint needs a permission gate |
| T-17 | Audit trail tampering (row edit/delete/insert) hides security-relevant actions | Append-only `audit.audit_events` (guard trigger rejects UPDATE/DELETE at the database level), SHA-256 hash chain over canonical JSON, chain state binds head + count so head deletion is detected; verification names the first broken sequence; `audit.read` permission gates reads and reads self-record; unknown taxonomy slugs and invalid drafts fail closed | `AuditTrail`, `AuditChain`, `AuditSchemaHealthCheck`, `AuditEndpoints` (T1.5.3) | `RadPlan.Audit.Tests` (18), `AuditTrailIntegrationTests` (tamper matrix, concurrency, permissions), `AuditEndpointTests` | WORM/external anchoring, retention enforcement and clinical event sources (F2–F4) are release gates; see [clinical audit](../architecture/clinical-audit.md) |

| T-18 | Backup bundle corruption, tampering or missing audit coverage silently restored as clinical-ready | `schemaVersion: 1` manifest with per-member and per-artifact size + SHA-256, mandatory `auditSchema` with chain head digest, `manifestDigest` over canonical JSON, extra-artifact detection, secret-reference-only configuration check, explicit safe-reactivation gate (`pending` → `confirmed` with operator/timestamp) and atomic manifest/report writes (T1.5.5) | `deployment/operations/backup-manifest-contract.mjs`, `backup-bundle.mjs`, `verify-restore.mjs` | `tools/ci/tests/backup-restore.test.mjs` (tamper/missing/extra/forged-digest matrix, gate state machine, atomic write, CLI end-to-end, chain-head cross-check) | Site backup infrastructure, encrypted off-site replication, production DR drills, RTO/RPO verification and bundle signing/authenticity remain release gates; manifest digest is not a signature; see [backup/restore runbook](../engineering/operations-backup-restore.md) |

| T-19 | **DB-owner trust boundary (audit verify is DB-self-referential):** `AuditTrail.VerifyAsync` recomputes digests only from rows stored in the same PostgreSQL database — it proves internal chain consistency, not independence from the database owner. A DB owner (or an attacker with equivalent privileges) can disable the append-only guard trigger, rewrite or delete `audit.audit_events` rows and rebuild `audit.audit_chain_state` (head digest + event count) so that the rebuilt chain passes verify again, with no signal raised by the application | Documented trust boundary: verification detects application-level tampering, not a hostile DB owner. Mitigation direction (pending release gate): external trust anchor — periodically sign the verified chain head digest and write it to WORM/external storage (outside the audited database and site backup chain); a comparison job re-verifies the chain and alerts when the current head diverges from the last externally anchored digest | `AuditTrail.VerifyAsync` (full-chain recompute, advisory-lock serialized against concurrent appends), guard trigger on `audit.audit_events`, `AuditEndpoints` (`audit.read` permission) | `AuditTrailIntegrationTests` (tamper matrix, concurrency), `AuditEndpointTests` | **Pending release gate:** external head-digest anchoring (WORM/external store + divergence alerting) is not implemented; tracked as a release gate below |
| T-20 | **Internal test environment deployment drifts into a clinical channel or exposes PHI/credentials** (F1.6): reuse of the testenv deploy workflow/tooling for clinical sites, PHI in the test VM, SSH/secret leakage or public exposure of the test host | Documented exemption boundary with enforceable anti-abuse constraints: synthetic/de-identified data only (never PHI); no registry push or release credentials; never invokes `promote.mjs`; deploys only to the single `TESTENV_*` host; workflow header marking; guard job, health-gated deploy with automatic rollback, atomic tag records | `.github/workflows/deploy-testenv.yml`, `deployment/testenv/*` (F1.6, T1.6.1–T1.6.3) | `tools/ci/tests/testenv-deploy.test.mjs` (exemption shape); `tools/ci/tests/promotion.test.mjs` (clinical promotion boundary remains in force) | Live VM hardening review, SSH key rotation, security-group audit and DNS/TLS policy remain owner/operator responsibilities; larger synthetic dataset seeding awaits the F2 clinical schema — see the detail subsection below and the exemption statements in [controlled deployment](../engineering/controlled-deployment.md) and [release pipeline](../architecture/release-pipeline.md) |

### T-20 detail: internal test environment exemption boundary

**Threat paths:** (a) the automated deploy workflow (`.github/workflows/deploy-testenv.yml`, F1.6)
or its `deployment/testenv` tooling is reused to deploy to clinical sites, bypassing the controlled
promotion state machine (`candidate → verified → approved → site_qualified → activated`, ADR-010);
(b) real patient data (PHI) is loaded into the test VM; (c) SSH credentials or database/secret
values leak through workflow logs, image layers or the repository; (d) an attacker with network
reachability reaches PostgreSQL or an unhardened server port on the public VM.

**Control and guards:** the environment is exempt from the controlled promotion flow **only
because** it holds synthetic/de-identified data and the tooling is structurally incapable of
serving as a clinical channel (no registry/release credentials, no `promote.mjs` transitions,
single host). Additional guards: guard job that skips green when secrets are absent, health-gated
deploy with automatic rollback in `deploy.sh`, compose stack with PostgreSQL exposed only on the
compose-internal network and `${VAR:?}` fail-closed required-variable expansion, host
firewall/security-group limited to SSH + server port, least-privilege SSH account, secrets only in
GitHub Secrets and the on-host `.env` (never in code, logs or job summaries), optional pinned
`TESTENV_KNOWN_HOSTS`, and atomic current/previous tag records so a failed deploy cannot leave a
broken version running. The decision is recorded twice: the [F1.6 entry
review](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.6-internal-test-environment-deployment/entry-review.md)
and the [controlled deployment](../engineering/controlled-deployment.md) exemption section.

**Residual / gate:** live VM hardening review, SSH key rotation schedule, cloud security-group
audit and DNS/TLS policy remain owner/operator responsibilities; larger synthetic dataset seeding
awaits the F2 clinical schema; clinical/site deployment automation stays owned by the controlled
promotion pipeline.


## Release gates (not satisfied by F1.3)

- Real enterprise IdP interoperability test (OIDC discovery, signing-key rollover, logout/revocation behavior).
- HSM/KMS-backed key custody and rotation drills for field encryption and artifact access signing keys.
- Production TLS certificate provisioning/renewal and reverse-proxy policy.
- Site S3-compatible storage qualification (TLS, bucket policy, SSE, object lock, retention) and site backup infrastructure/DR drills on production-scale data with RTO/RPO verification (bundle/restore verification tooling is implemented in T1.5.5; see [backup/restore runbook](../engineering/operations-backup-restore.md)).
- Independent penetration test and clinical retention/purge policy approval.
- Internal test environment (T-20, F1.6): cloud VM hardening review, SSH key rotation schedule, security-group/DNS/TLS policy audit and periodic confirmation that the test environment still contains no PHI and no clinical-release credentials.
- External audit-chain trust anchor (T-19 mitigation, pending release gate): periodic signed anchoring of the verified audit chain head digest to WORM/external storage plus a divergence-alerting comparison job, so tampering by a database owner (T-19) becomes detectable outside the database.

## Verification summary

All controls above map to automated tests that run in CI with `RADPLAN_TEST_POSTGRES` (PostgreSQL service container). The current suites are `RadPlan.Security.Tests` (37), `RadPlan.Server.Tests` (81, includes the audit tamper/permission suite), `RadPlan.Server.ContractTests` (16), `RadPlan.Persistence.Tests` (8), `RadPlan.Artifacts.Tests` (11), `RadPlan.Audit.Tests` (18), `RadPlan.Contracts.Tests` (21), `RadPlan.Capabilities.Tests` (20), `RadPlan.Architecture.Tests` (12), `@radplan/contracts-client` (22) and `@radplan/web` (38), plus `@radplan/ci-tools` (69, including 9 backup/restore tests). Test oracles are the documented contracts in [security](architecture/security.md), [authorization](architecture/authorization.md), [persistence](architecture/persistence.md), [artifacts](architecture/artifacts.md), [secrets and encryption](architecture/secrets-and-encryption.md) [clinical audit](architecture/clinical-audit.md) and the [backup/restore runbook](../engineering/operations-backup-restore.md).
