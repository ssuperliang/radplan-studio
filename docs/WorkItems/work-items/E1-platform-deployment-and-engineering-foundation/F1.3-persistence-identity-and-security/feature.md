# Feature F1.3: Persistence, identity and security

**Status:** Done  
**Progress:** T1.3.1–T1.3.5 Done — all tasks implemented and accepted 2026-12-31 (review fixes merged via PR #135)  
**Epic:** E1  
**Requirements:** TPS-FR-163-164,183-185  
**Architecture baseline:** v0.3, proposed  
**Entry review:** [entry-review.md](entry-review.md) (2026-12-31, accepted by @ssuperliang)

## Objective and scope

Establish the platform persistence and security primitives that later clinical features build on: PostgreSQL schema provisioning and migrations with fail-closed version checks, an immutable content-addressed artifact store, enterprise OIDC authentication with user provisioning and session expiry handling, contextual RBAC authorization shared between API and UI, and secrets/encryption/artifact-access/cache controls backed by a documented threat model.

Per the [entry review](entry-review.md), F1.3 creates **platform** schema and tables only; clinical tables belong to F2.1/F2.5. All protected behaviour fails closed, treats patient information as PHI, and leaves external platform qualification (enterprise IdP, HSM/KMS, production TLS termination, site S3/MinIO) as explicit release gates.

## Deliverables and interfaces

- `RadPlan.Persistence` — EF Core/Npgsql context, platform schema and the eight module schemas, migrations with rehearsed rollback, schema compatibility guard, PostgreSQL readiness check, schema status endpoint.
- `RadPlan.Artifacts` — storage abstraction with filesystem and S3-compatible backends, SHA-256 content-addressed keys, staged atomic publication, corrupt/partial quarantine, artifact metadata.
- `RadPlan.Security` — OIDC/JWT authentication, user provisioning, `/api/v1/session`, role/permission catalog with site/patient/course scope grants, `RequirePermission` endpoint filter, secret resolver, AES-GCM field encryption, certificate loading checks, short-lived artifact access tokens and no-store PHI cache policy.
- Shared contracts in `RadPlan.Contracts` and generated TypeScript client helpers (`@radplan/contracts-client`) for session and permission gating; OpenAPI v1 updated additively.
- Architecture/security docs: `docs/architecture/persistence.md`, `docs/architecture/security.md`, `docs/security/threat-model.md`.

## Dependencies and risks

- Depends on F1.1 (host, contracts, capabilities) and F1.2 (shell/connection/version gates).
- Risks: data integrity and corruption; credential/secret leakage; privilege escalation or role confusion; PHI exposure through caches or artifact URLs; schema drift or failed migrations. Controls and tests are mapped in [entry-review.md](entry-review.md) and the [threat model](../../../../security/threat-model.md).
- Release gates (not claimed as done here): real enterprise IdP interoperability, HSM/KMS key custody, production TLS certificates/reverse-proxy policy, S3-compatible site qualification, independent penetration test, clinical retention approval.

## Feature entry review

Completed 2026-12-31 before T1.3.1: see [entry-review.md](entry-review.md). Design, requirement and task decisions are recorded there; no existing ADR is superseded.

## Tasks (5)

- [T1.3.1: Provision PostgreSQL and migrations](T1.3.1-provision-postgresql-and-migrations.md)
- [T1.3.2: Implement immutable artifact store](T1.3.2-implement-immutable-artifact-store.md)
- [T1.3.3: Integrate enterprise authentication](T1.3.3-integrate-enterprise-authentication.md)
- [T1.3.4: Enforce contextual authorization](T1.3.4-enforce-contextual-authorization.md)
- [T1.3.5: Establish secrets and encryption](T1.3.5-establish-secrets-and-encryption.md)

## Feature acceptance and evidence

- All child tasks Done with evidence links and reviewed exceptions. — T1.3.1–T1.3.5 are Done (approved by @ssuperliang, 2026-12-31); review fixes merged in PR #135 (`e67a6a7`).
- Feature-level integration and negative-path tests pass against PostgreSQL, including migration/rollback, corrupt/partial artifact rejection, unauthorized/expired sessions, role and scope separation, and short-lived/tampered artifact access denial. — Full solution passes with `RADPLAN_TEST_POSTGRES` (Persistence 8, Artifacts 11, Security 37, Server 35, Contract 16, Contracts 21, Capabilities 20, Architecture 12) plus workspace suites (contracts client 19, web 38, updater 26); `pnpm --filter @radplan/web build` succeeds. Negative paths are enumerated in the task files, `docs/architecture/security.md`, `authorization.md`, `secrets-and-encryption.md` and `docs/security/threat-model.md`.
- Requirements, risk controls and architecture/interface traceability reviewed; threat model controls map to passing tests and release gates are explicit. — TPS-FR-163/164/183/184/185 traced in task files; controls T-01…T-16 mapped to tests in `docs/security/threat-model.md`; external IdP, HSM/KMS, production TLS, site S3 qualification and penetration testing remain release gates.

**Known limits carried as release gates:** real enterprise IdP interoperability, HSM/KMS key custody, production TLS certificate lifecycle, S3 site qualification, grant-administration UX/API, clinical-table ownership (F2.1/F2.5) and penetration testing are not claimed; they are recorded as release gates or follow-ups in the entry review, task files and threat model.

## Reviewer and approval

- Owner: @ssuperliang
- Engineering/clinical reviewers: @ssuperliang (engineering, 2026-12-31); clinical/physics review deferred to clinical deployment milestones (F4.1/F5.4)
- Approval record: Accepted as Done on 2026-12-31 with the understanding that architecture, APIs and UI are not final and will evolve; security/review fixes merged in PR #135. Real IdP interoperability, HSM/KMS custody, production TLS, S3 qualification, grant administration and penetration testing remain tracked release gates. See [design change tolerance](../../../../engineering/design-change-tolerance.md).
