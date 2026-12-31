# Authorization and scoped permissions

**Status:** Implemented by [T1.3.4](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.3-persistence-identity-and-security/T1.3.4-enforce-contextual-authorization.md) (2026-12-31, in review); depends on authentication from [T1.3.3](security.md).  
**Sources:** Architecture v0.3 §5, §6, §11, §18–19; TPS-FR-163 (enterprise identity, least privilege, role separation), TPS-FR-164 (feature availability enforced identically by UI and APIs), TPS-FR-184 (access control); [F1.3 entry review](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.3-persistence-identity-and-security/entry-review.md).  
**Implementation:** [RadPlan.Security/Authorization](../../src/BuildingBlocks/RadPlan.Security/Authorization), [PermissionKeys](../../src/Contracts/RadPlan.Contracts/Security/Permissions.cs), [@radplan/contracts-client permissions](../../src/Contracts/RadPlan.Contracts.Client/src/permissions.ts), [apps/web/src/auth](../../apps/web/src/auth).

## Roles, permissions and separation of duties

Authentication maps external identity claims to the four stable role keys in `RadPlanRoleKeys` (`planner`, `physicist`, `physician`, `admin`). Authorization decisions use **permissions**, never roles directly. `PermissionKeys` (contract) and `PermissionCatalog` (server) define the closed permission set; unknown permissions always deny.

| Permission | Planner | Physicist | Physician | Admin |
|---|:---:|:---:|:---:|:---:|
| `artifact.read` | ✓ | ✓ | ✓ | — |
| `patient.read` | ✓ | ✓ | ✓ | — |
| `structure.read` | ✓ | ✓ | ✓ | — |
| `structure.edit` | ✓ | — | — | — |
| `plan.read` | ✓ | ✓ | ✓ | — |
| `plan.edit` | ✓ | — | — | — |
| `plan.review` | — | — | ✓ | — |
| `plan.approve` | — | — | ✓ | — |
| `dose.read` | — | ✓ | — | — |
| `dose.compute` | — | ✓ | — | — |
| `machine.manage` | — | ✓ | — | — |
| `user.manage` | — | — | — | ✓ |
| `system.schema.read` | — | — | — | ✓ |
| `system.settings.manage` | — | — | — | ✓ |
| `audit.read` | — | — | — | ✓ |

Least-privilege and separation-of-duties invariants (enforced by tests in `RolePermissionCatalogTests`):

- Plan authoring (`plan.edit`) and plan approval (`plan.approve`) never overlap; the planner cannot approve and the physician cannot edit.
- Dose computation (`dose.compute`) and machine management belong to the physicist; structure editing belongs to the planner.
- Administration permissions (`user.manage`, `system.schema.read`, `system.settings.manage`, `audit.read`) are only granted to `admin`, which holds no clinical permissions; clinical roles hold no administration permissions.
- Artifact download (`artifact.read`) is granted to the three clinical roles only; `admin` has no clinical artifact access. Download additionally requires a short-lived user- and artifact-scoped token issued by `POST /api/v1/artifacts/{sha256}/access-tokens` ([secrets and encryption](secrets-and-encryption.md)).
- Unknown roles and unknown permission keys contribute no access (fail closed). A user with multiple roles receives the sorted union of their permissions.

New clinical permissions are added additively to `PermissionKeys`, `PermissionCatalog` and `RolePermissionCatalog` by the feature that owns the endpoint, together with tests and updated documentation.

## Scoped grants (`platform.user_scopes`)

Role permissions are the global baseline. A row in `platform.user_scopes` (`user_id`, `scope_type`, `scope_id`, `permission`, `granted_at`, PK on all four identity columns, FK to `platform.users` with cascade delete) adds one permission **only** within a site, patient or course (`AuthorizationScopeTypes`: `site`, `patient`, `course`). Schema `1.3.0` (`AddUserScopes`, T1.3.3/T1.3.4).

`IClinicalAuthorization.AuthorizeAsync(user, permission, scope)` evaluates:

1. Inactive user → deny (`user_inactive`).
2. Unknown permission key → deny (`unknown_permission`).
3. Any role grants the permission → allow (`role`); the scope is irrelevant.
4. No scope supplied (platform-wide action) → deny (`permission_not_granted`). **Scoped grants never elevate global checks.**
5. No persistence configured → deny (`scope_unavailable`).
6. Look up the user's grants for that permission:
   - any grant whose `(scope_type, scope_id)` matches a populated dimension of `AuthorizationScope` (site↔`SiteId`, patient↔`PatientId`, course↔`CourseId`) → allow (`scope_grant`);
   - grants exist for the permission but none match → deny (`scope_mismatch`);
   - no grants → deny (`permission_not_granted`).

Decision reasons are stable strings in `AuthorizationReasons`. Scope matching is exact string comparison on the supplied dimension; clinical features that own hierarchical identifiers add the explicit parent links in their own schema/contracts rather than inferring them here.

## Endpoint enforcement

`RequirePermission(permissionKey)` (`PermissionEndpointFilterExtensions`) attaches `PermissionEndpointFilter` to a minimal API endpoint:

- unknown permission keys fail **at mapping time** (`ArgumentException`), so a typo cannot leave an endpoint mistakenly gated;
- missing provisioned user → `401 unauthorized` problem;
- denied → `403 application/problem+json` with `code: forbidden`, `permission: <key>`, `type: https://radplan.example/problems/permission-denied` and `traceId`; detail names the required permission;
- allowed → handler executes.

Handlers with resource-scoped checks call `IClinicalAuthorization.AuthorizeAsync(account, permission, new AuthorizationScope(...))` directly so the same evaluation rules apply.

Current gates: `GET /api/v1/system/schema` requires `system.schema.read` (admin only) and declares `401`/`403` problems in OpenAPI v1. `POST /api/v1/artifacts/{sha256}/access-tokens` and `GET /api/v1/artifacts/{sha256}` require `artifact.read` (clinical roles only) and declare `401`/`403` (download also validates the short-lived token and returns `404`/`409` for missing/corrupt artifacts). `GET /api/v1/session` requires only authentication and returns the caller's own identity and role-derived permissions.

## Session read model and UI gate

`SessionInfo.permissions` carries the sorted, distinct **global** permissions derived from the user's roles (scoped grants are evaluated per resource and never flattened into the session). The server is the single source of truth:

- TypeScript: `PermissionGate` / `createPermissionGate(session)` in `@radplan/contracts-client` mirrors the server filter. It grants only exact entries in `SessionInfo.permissions`, fails closed for missing/empty sessions, and throws `PermissionDeniedError` from `require(permission)`. Clients must not re-derive permissions from `roles`.
- Web: `PermissionProvider`, `usePermissionGate`, `useHasPermission`, `RequirePermission` and `PermissionDeniedNotice` in `apps/web/src/auth/PermissionContext.tsx` provide the UI gate; without a provider or session every permission is denied. `SessionAccessPanel` loads `/api/v1/session` with the supplied bearer token, renders roles/permissions, and gates the schema-status action on `system.schema.read` before calling the API that enforces the same permission. Without a token it issues no request and shows a sign-in-required state.

The API remains authoritative: hiding or showing a control never replaces the server-side `RequirePermission` check.

## Tests

- `RolePermissionCatalogTests` — catalog/contract key parity (including `artifact.read` on clinical roles and not `admin`), unknown role/permission fail-closed, least-privilege and separation-of-duties invariants, unknown-key rejection at gate construction.
- `ClinicalAuthorizationTests` — role grants, inactive/unknown denial, fail-closed scope fallback without persistence, patient/site/course grants matching only their exact scope, scoped grants not elevating global checks (PostgreSQL when configured).
- `AuthorizationHostTests` — planner denied schema status with `403 forbidden` + `permission` + `traceId`, admin allowed, patient-scoped grant not elevating the global endpoint, admin session permission list.
- `SecretAndArtifactHostTests` — `artifact.read` gate on token issuance and download: clinical role allowed, admin `403 forbidden`, plus token validation failures.
- `OpenApiContractTests` — schema status conformance with an authorized token, forbidden schema problem contract, session conformance, artifact routes and `ArtifactAccessGrant` schema conformance.
- Client: `permissions.test.ts` (exact grant, denial error, fail-closed) and web `PermissionContext.test.tsx` / `SessionAccessPanel.test.tsx` (provider default deny, gated render, no-token state, allowed/denied schema action, trace and retry).

## Limits and follow-ups

- Grant administration is not exposed over HTTP yet; rows are seeded/operated directly in PostgreSQL until a user/grant management feature adds audited endpoints.
- Clinical resource endpoints and their scope checks arrive with the owning features (F2.x/F4.x); they reuse `IClinicalAuthorization` and add permission keys here. Artifact access currently gates on the global `artifact.read` permission plus the user/artifact-scoped access token; per-patient/course scoping of artifact metadata and issuance arrives with the clinical graph (F2.1).
- Interactive browser sign-in/token refresh is outside F1.3; the panel accepts a bearer token and fails closed when it is absent or expired.
