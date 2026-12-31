# Authentication and session security

**Status:** Implemented by [T1.3.3](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.3-persistence-identity-and-security/T1.3.3-integrate-enterprise-authentication.md) (2026-12-31, in review); role permissions, scoped grants and endpoint/UI gates in [T1.3.4](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.3-persistence-identity-and-security/T1.3.4-enforce-contextual-authorization.md) ([authorization](authorization.md)); secrets, encryption, certificates, artifact access tokens, no-store cache policy and the threat model in [T1.3.5](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.3-persistence-identity-and-security/T1.3.5-establish-secrets-and-encryption.md) ([secrets and encryption](secrets-and-encryption.md), [threat model](../security/threat-model.md)).  
**Sources:** Architecture v0.3 §5, §6, §11, §18–19; TPS-FR-163/164, 183–185; [F1.3 entry review](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.3-persistence-identity-and-security/entry-review.md).  
**Implementation:** [src/BuildingBlocks/RadPlan.Security](../../src/BuildingBlocks/RadPlan.Security) and [apps/server/Security](../../apps/server/Security).  
**Contracts:** [RadPlanRoleKeys](../../src/Contracts/RadPlan.Contracts/Security/Roles.cs), [SessionInfo](../../src/Contracts/RadPlan.Contracts/Security/SessionInfo.cs).

## Purpose

Every API route except the bootstrap endpoints requires an authenticated user. Identity comes from an
enterprise OIDC provider; RadPlan verifies the access token, provisions a local user account keyed by
`(issuer, subject)`, and exposes the resulting session at `/api/v1/session`. The design is
**secure by default and fail-closed**: unknown roles are ignored, disabled accounts are rejected,
a production deployment cannot fall back to test signing keys, and provisioning failures deny the
request instead of admitting an unverified identity.

## Authentication modes

`Authentication` section (`RadPlanAuthenticationOptions`) selects one of two modes:

| Mode | Use | Validation |
|---|---|---|
| `Oidc` (default) | Production | `Authority` must be an absolute **HTTPS** URL. JwtBearer discovers signing keys and issuer from the authority's OIDC metadata (`RequireHttpsMetadata` defaults to `true`). |
| `Development` | Non-production tests and local evaluation only | Symmetric `HmacSha256` key (`SigningKey`, minimum 32 characters) and an absolute `DevelopmentIssuer`. **Startup validation rejects this mode when the environment is `Production`.** |

Validation runs at startup (`ValidateOnStart` + `RadPlanAuthenticationOptionsValidator`): invalid
mode, missing audience/role claim type, non-HTTPS authority, short signing key, out-of-range clock
skew (0–300 s) or `Development` mode in `Production` fail the boot with an actionable message.

Token validation parameters (both modes): issuer, audience, lifetime and signing key are validated;
expiration and signed tokens are required; `ClockSkew` comes from `ClockSkewSeconds` (default 30 s);
`MapInboundClaims` is disabled and `RoleClaimType` defaults to `role` so raw OIDC claims are read
directly. The `name` claim (falling back to `preferred_username`, `email`, then `sub`) becomes the
display name.

## User provisioning

`UserProvisioner` runs in the JwtBearer `OnTokenValidated` event, before any endpoint executes:

- Accounts live in `platform.users` with roles in `platform.user_roles` (schema `1.2.0`,
  migration `20261231021541_AddUsersAndRoles`), unique on `(issuer, subject)`.
- Known role claims are normalized to the four contract role keys in `RadPlanRoleKeys`
  (`planner`, `physicist`, `physician`, `admin`); unknown role values are ignored (fail closed).
- On login the display name and role set are updated in place only when they actually changed; no duplicate account is created. `last_seen_at` is persisted at most once per `UserProvisioner.LastSeenWriteInterval` (5 minutes), so routine API traffic does not cause a row update and lock on every request. Concurrent first requests for the same identity are safe: a unique `(issuer, subject)` violation from a racing insert is caught, the existing account is reloaded and the request proceeds.
- A disabled account (`is_active = false`) fails authentication with `401 unauthorized` and an
  actionable "account is disabled" detail.
- If persistence is not configured or the user store is unreachable, the request is rejected
  (`401` / `503 service_unavailable`) rather than admitting the token without a local account.

The provisioned account and token expiry are exposed to handlers through `ICurrentUser`
(`RadPlan.Security.Identity`).

## Endpoints and bootstrap surface

| Endpoint | Access | Notes |
|---|---|---|
| `GET /api/v1/session` | Authenticated | Returns `SessionInfo` (`userId`, `issuer`, `subject`, `displayName`, `roles`, `expiresAt`, `permissions`). `permissions` is the sorted role-derived global permission list from [authorization](authorization.md); scoped grants are evaluated per resource. |
| `GET /api/v1/system/schema` | Authenticated + `system.schema.read` | Schema status; admin-only permission gate (`403 forbidden` with `permission` extension otherwise). |
| `POST /api/v1/artifacts/{sha256}/access-tokens` | Authenticated + `artifact.read` | Issues a short-lived user- and artifact-scoped `ArtifactAccessGrant`; `admin` lacks `artifact.read`. See [secrets and encryption](secrets-and-encryption.md). |
| `GET /api/v1/artifacts/{sha256}` | Authenticated + `artifact.read` + `X-RadPlan-Artifact-Token` | Streams verified bytes as `application/octet-stream`; token must match the current user and requested hash and be unexpired. Unknown artifacts `404 artifact_not_found`, corrupt artifacts `409 artifact_integrity_failed`. |
| `GET /health/live`, `GET /health/ready`, `GET /api/v1/version`, `GET /api/v1/capabilities`, `GET /api/v1/capabilities/{key}`, `GET /openapi/v1.json` | Anonymous (`.AllowAnonymous()`) | Probes and client bootstrap data must work before a user signs in. New endpoints are authenticated by default and must opt out explicitly. |

All `/api` responses (including errors and authentication challenges) carry `Cache-Control: no-store`, `Pragma: no-cache` and `X-Content-Type-Options: nosniff` via `UseNoStoreApiCachePolicy()`, registered before authentication, so PHI-bearing payloads are never cached by browsers or proxies.

The OpenAPI v1 document declares the `bearerAuth` HTTP bearer/JWT security scheme and records security per operation from endpoint metadata: `.AllowAnonymous()` bootstrap operations declare an empty `security` list, every other operation requires `bearerAuth`. This mirrors the host's secure-by-default authorization without a hand-maintained path allowlist.

### Authorization pipeline rules

`AddRadPlanSecurity` registers JWT bearer authentication, `AddAuthorization` with a
`FallbackPolicy` requiring an authenticated user, and problem-details challenge/forbid responses.
The host pipeline is:

1. `UseNoStoreApiCachePolicy()` — marks `/api` responses `no-store`/`nosniff`.
2. `UseAuthentication()` — validates the bearer token and provisions the user.
3. A small gate middleware — unmatched paths return the stable `404 not_found` problem and
   unsupported methods on matched paths return `405 method_not_allowed`, both **without** an
   authentication challenge; routing's synthetic method-not-allowed endpoint is a non-route
   endpoint and is bypassed for the same reason.
4. `UseAuthorization()` — enforces the fallback policy and per-endpoint policies on matched routes.

`UseAuthorization()` must be called directly on the main application pipeline (not only inside a
`UseWhen` branch): the ASP.NET Core host otherwise inserts an implicit authorization middleware at
the very start of the pipeline, before authentication runs, and valid tokens are rejected with
`401`. This ordering is covered by host and contract tests (unknown route `404`, wrong method
`405`, unauthenticated `/api/v1/session` `401`, valid token `200`).

### Problem responses

- Missing/invalid token: `401 application/problem+json`, `code: unauthorized`, `WWW-Authenticate: Bearer`.
- Expired token: `401`, `code: session_expired`, `WWW-Authenticate: Bearer error="invalid_token"`, detail asks the user to sign in again; no user is provisioned.
- Disabled account: `401`, `code: unauthorized`, detail names the disabled account.
- User store unavailable: `503`, `code: service_unavailable`, actionable retry detail.
- Authenticated but lacking permission: `403`, `code: forbidden`, with a `permission` extension naming the required key; see [authorization](authorization.md).
- Artifact access: missing/malformed/tampered/expired token `401 unauthorized`; token issued to another user or for another artifact `403 forbidden`; missing artifact `404 artifact_not_found`; corrupt artifact `409 artifact_integrity_failed`; unavailable signing key `503 service_unavailable`; see [secrets and encryption](secrets-and-encryption.md).
- Token error details are not echoed to clients (`IncludeErrorDetails = false`); the `traceId`
  correlates with server logs.

## Configuration

| Key | Default | Notes |
|---|---|---|
| `Authentication:Mode` | `Oidc` | `Oidc` or `Development` (rejected in `Production`). |
| `Authentication:Authority` | sample placeholder in `appsettings.json` | Required in `Oidc`; absolute HTTPS URL. |
| `Authentication:Audience` | `radplan-api` | Required; must match the access-token audience. |
| `Authentication:RequireHttpsMetadata` | `true` | Keep `true` except for isolated local evaluation. |
| `Authentication:ClockSkewSeconds` | `30` | 0–300. |
| `Authentication:RoleClaimType` | `role` | Claim carrying role values; repeatable. |
| `Authentication:SigningKey` | unset | `Development` only; minimum 32 characters; supply via environment variable/secret, never commit a real value. |
| `Authentication:DevelopmentIssuer` | `https://radplan.local/dev` | `Development` only; must be an absolute URL. |

Deployment guidance: set `Authentication__Mode=Oidc`, `Authentication__Authority` and
`Authentication__Audience` from site configuration; keep signing keys only in the IdP. The sample
authority in `appsettings.json` is a `.invalid` placeholder and cannot validate tokens until the
site overrides it. Real IdP interoperability remains a release gate recorded in the F1.3 entry
review.

## Tests

- [AuthenticationOptionsValidatorTests](../../tests/integration/RadPlan.Security.Tests/AuthenticationOptionsValidatorTests.cs) — development mode rejected in Production, HTTPS authority, signing-key length, valid configurations, role catalog normalization.
- [AuthenticationRegistrationTests](../../tests/integration/RadPlan.Security.Tests/AuthenticationRegistrationTests.cs) — JwtBearer options for both modes (authority discovery, symmetric key, issuer/audience/lifetime/clock skew, events).
- [UserProvisionerTests](../../tests/integration/RadPlan.Security.Tests/UserProvisionerTests.cs) — JIT provisioning/update keyed by issuer+subject, unknown-role ignore, disabled account rejection, write throttling/no-op saves and concurrent first-request convergence (PostgreSQL; skipped without `RADPLAN_TEST_POSTGRES`).
- [SecurityOptionsValidatorTests](../../tests/integration/RadPlan.Security.Tests/SecurityOptionsValidatorTests.cs) — startup validation of artifact access and certificate options.
- Authorization tests in [RolePermissionCatalogTests](../../tests/integration/RadPlan.Security.Tests/RolePermissionCatalogTests.cs) and [ClinicalAuthorizationTests](../../tests/integration/RadPlan.Security.Tests/ClinicalAuthorizationTests.cs) — see [authorization](authorization.md).
- [SecretResolverTests](../../tests/integration/RadPlan.Security.Tests/SecretResolverTests.cs), [FieldEncryptionServiceTests](../../tests/integration/RadPlan.Security.Tests/FieldEncryptionServiceTests.cs), [CertificateServiceTests](../../tests/integration/RadPlan.Security.Tests/CertificateServiceTests.cs) and [ArtifactAccessTokenServiceTests](../../tests/integration/RadPlan.Security.Tests/ArtifactAccessTokenServiceTests.cs) — see [secrets and encryption](secrets-and-encryption.md).
- [AuthenticationHostTests](../../tests/integration/RadPlan.Server.Tests/AuthenticationHostTests.cs) — unauthenticated `401` problem, valid token provisions and returns session with role permissions, second login updates in place, expired token `session_expired`, disabled/invalid-signature denial, anonymous bootstrap vs protected schema endpoint.
- [AuthorizationHostTests](../../tests/integration/RadPlan.Server.Tests/AuthorizationHostTests.cs) — permission-gated schema endpoint: planner `403 forbidden` with `permission`, admin `200`, scoped grant does not elevate a platform permission.
- [SecretAndArtifactHostTests](../../tests/integration/RadPlan.Server.Tests/SecretAndArtifactHostTests.cs) — no-store/nosniff headers on API and error responses, artifact token issuance/download round trip with a file-based signing key, admin `403`, missing/tampered/mismatched token, unknown/invalid artifacts, missing signing key `503` and startup rejection of invalid security options.
- Contract tests assert `SessionInfo`, `ArtifactAccessGrant` and the session/schema/artifact routes in the OpenAPI snapshot, verify the `bearerAuth` scheme and per-operation `security` (anonymous bootstrap vs protected), and verify live response conformance (including the `X-RadPlan-Artifact-Token` header parameter).

Test tokens use the `Development` mode key `radplan-test-signing-key-0123456789abcdef` and are
constructed in `TestAuthentication` (duplicated in the Server and Contract test projects because no
test-utility project is referenced by production code).
