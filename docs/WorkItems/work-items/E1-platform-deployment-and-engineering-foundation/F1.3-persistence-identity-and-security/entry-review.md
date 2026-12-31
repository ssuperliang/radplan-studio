# Feature Entry Review: F1.3 Persistence, Identity and Security

**Date:** 2026-12-31  
**Reviewer:** @ssuperliang  
**Baseline reviewed:** commit `738c2d3`; architecture v0.3 (proposed); OpenAPI v1 snapshot; F1.1/F1.2 task evidence; capability registry and client shell docs

## Inputs reviewed

- Design docs / ADRs: [architecture v0.3](../../../../Software%20Architecture%20Design%20v0.3.md) §5, §6, §11, §18–19; [module boundaries](../../../../architecture/module-boundaries.md); [API contract conventions](../../../../architecture/api-contract-conventions.md); [capability registry](../../../../architecture/capability-registry.md); [client shell](../../../../architecture/client-shell.md); [connection setup](../../../../architecture/connection-setup.md); [versioning and upgrades](../../../../architecture/versioning-and-upgrades.md); [ADR-023](../../../../adr/ADR-023-desktop-host-prototype.md); [design change tolerance](../../../../engineering/design-change-tolerance.md); [feature entry review convention](../../../../engineering/feature-entry-review.md).
- Completed work / evidence: F1.1 (modular monolith, contracts generation, capability registry) and F1.2 (shared React shell, desktop host, installers, connection wizard, version/upgrade) task evidence; current solution layout, test suites and CI (`da8aa35`).
- Feature and task files: [F1.3 feature](feature.md), T1.3.1–T1.3.5 task files, backlog F1.3, TPS-FR-163/164/183/184/185.

## Findings

- **Goal fit:** TPS-FR-163 (enterprise identity, least privilege, role separation) and TPS-FR-184 (access control, encryption, minimum disclosure, retention) require a real persistence and identity foundation; TPS-FR-183/185 require audit-ready access outcomes and integrity checks. The five tasks match those goals. No requirement text change is needed; exact requirement trace links are fixed below.
- **Design fit:** F1.1/F1.2 deliberately left modules as boundary scaffolding, with no database, identity or security services. The host is stateless and uses configuration for capability data. F1.3 must add platform primitives without pre-empting the clinical schema, which belongs to F2.1/F2.5. Architecture §19.3 gives the conceptual storage model; platform tables and eight module schemas can be created now, while clinical tables arrive with their owning features.
- **Dependencies and reuse:** PostgreSQL, Npgsql/EF Core and the capability gate are the only baseline dependencies. Authentication must use OIDC/OAuth2 (architecture §11) rather than a custom identity store; role claims are site-configured and mapped to the shared role catalog. Artifact storage must stay behind an abstraction so local/test stores and S3-compatible stores are interchangeable. Secret material must not enter source control or appsettings; resolve from environment or mounted files.
- **Interface impact:** Existing public endpoints (`/health/live`, `/health/ready`, `/api/v1/version`, `/api/v1/capabilities`) stay anonymous because clients need them before login. New protected endpoints (`/api/v1/session`, schema status, artifact access) return RFC 9457 problems with existing codes plus a new `session_expired` code for expired tokens. OpenAPI snapshot and generated TypeScript client are refreshed in the same task commits. No breaking v1 changes.
- **Safety, security and clinical controls:** Fail closed on missing/invalid configuration, unknown roles, disabled users, corrupt artifacts, expired/tampered access tokens and schema drift. Never expose raw PostgreSQL, object-store credentials or PHI-bearing logs. Artifacts are staged, hash-verified and atomically published under content-addressed keys; partial/corrupt blobs never become addressable. Short-lived artifact URLs are user- and object-scoped, with `Cache-Control: no-store` on API responses. Threat model is recorded and mapped to tests in T1.3.5.
- **Testability and evidence:** Real PostgreSQL is exercised through Docker in development and a service container in CI; tests that need an external database read `RADPLAN_TEST_POSTGRES` and are skipped with a documented reason when it is unset so a plain `dotnet test` still works. S3-compatible storage is tested through the abstraction and a local S3-compatible endpoint when configured; filesystem storage is always tested. OIDC token validation is tested with signed test tokens in a non-production test key mode; production mode requires an HTTPS Authority and is validated at startup. Real enterprise IdP, HSM/KMS and external penetration testing remain release gates.
- **Documentation and tracking:** Add architecture docs `persistence.md` and `security.md`, a threat model (`docs/security/threat-model.md`), update server README/configuration, OpenAPI conventions (new error code/header), repository layout, trackers and feature/task files in each commit.

## Decisions

- [ ] No change
- [x] Design change — documented in [persistence](../../../../architecture/persistence.md) and [security](../../../../architecture/security.md) architecture notes and the [threat model](../../../../security/threat-model.md); no existing ADR is superseded. Platform schema is owned by a new `RadPlan.Persistence` building block; artifact storage by `RadPlan.Artifacts`; identity, authorization, secrets, encryption and artifact access by `RadPlan.Security`. Modules consume these through contracts/DI in later features.
- [x] Requirement change — none. Trace links refined: T1.3.1 → TPS-FR-184/185; T1.3.2 → TPS-FR-185; T1.3.3 → TPS-FR-163/183; T1.3.4 → TPS-FR-163/164; T1.3.5 → TPS-FR-183/184/185.
- [x] Task/scope change — task deliverables refined in each task file to concrete platform primitives; no tasks added, removed or reordered. F1.3 keeps five tasks.
- [ ] Deferral / blocker — none. External identity/HSM/S3 platform qualification is recorded as a release gate, not a blocker for the foundation.

## Resulting edits

- `entry-review.md` added and linked from `feature.md`; task files refined with concrete scope, acceptance evidence and trace links; `feature.md` objective/deliverables/dependencies updated.
- No existing design document is changed beyond links; new docs are created by the tasks that implement them.
- Follow-ups / release gates: enterprise IdP interoperability against a real provider, HSM/KMS-backed encryption keys, production TLS termination at the reverse proxy, S3/MinIO site qualification, independent penetration test and clinical retention policy approval.

## Implementation sequence

1. **T1.3.1** — EF Core/Npgsql `RadPlan.Persistence`, platform schema + eight module schemas, migration/rollback service, schema compatibility check and readiness.
2. **T1.3.2** — `RadPlan.Artifacts`: storage abstraction, content-addressed staged publication, checksum/quarantine rules, S3-compatible and filesystem backends, artifact metadata migration.
3. **T1.3.3** — `RadPlan.Security` authentication: OIDC JWT bearer validation, test-key mode for non-production, user provisioning, session endpoint and expiry handling.
4. **T1.3.4** — shared role/permission catalog, scoped patient/course/site authorization, endpoint gate, session permission read model and client/UI permission gate.
5. **T1.3.5** — secret resolver, AES-GCM field encryption/key rotation, certificate loading checks, short-lived artifact access, no-store PHI cache policy and threat model.
