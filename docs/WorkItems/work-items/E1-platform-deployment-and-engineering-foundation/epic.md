# Epic E1: Platform, Deployment and Engineering Foundation

**Status:** Done  
**Progress:** F1.1–F1.5 Done; F1.6 Deferred (2026-12-31)  
**Architecture baseline:** v0.3  
**Functional baseline:** TPS-FR-001–189 (applicability by module)  
**Exit review:** [epic-exit-review.md](epic-exit-review.md) (2026-12-31, accepted)

## Outcome and scope

Deliver the platform, deployment and engineering foundation workstream as part of the Modern TPS product architecture. Clinical deployment is conditional on risk control, verification and approved release evidence.

## Features (6)

- [F1.1: Monorepo and modular backend](F1.1-monorepo-and-modular-backend/feature.md)
- [F1.2: Cross-platform client and one-click install](F1.2-cross-platform-client-and-one-click-install/feature.md)
- [F1.3: Persistence, identity and security](F1.3-persistence-identity-and-security/feature.md)
- [F1.4: CI/CD, quality and release evidence](F1.4-ci-cd-quality-and-release-evidence/feature.md)
- [F1.5: Observability, audit and operations](F1.5-observability-audit-and-operations/feature.md)
- [F1.6: Internal test environment deployment](F1.6-internal-test-environment-deployment/feature.md)

## Cross-epic dependencies and risks

- Integrate with common domain contracts, immutable clinical revisions, authorization and CI evidence.
- Track unresolved cross-epic dependencies and interface changes in the central status register.
- Optional modalities remain independently commissioned and capability-gated.

## Epic acceptance and release evidence

- Every feature Done, or Deferred with accepted rationale and reactivation trigger, reviewed and integrated. *(Revised at the 2026-12-31 E1 exit review: F1.6 is Deferred with all engineering deliverables merged on `main`, the controlled-flow exemption boundary recorded twice — [F1.6 entry review](F1.6-internal-test-environment-deployment/entry-review.md) and threat model [T-20](../../../security/threat-model.md) — and the reactivation trigger being cloud-host provisioning plus `TESTENV_*` secrets configuration, with no code change required.)*
- End-to-end demonstrator, regression results, risk traceability and deployment/operation evidence accepted.
- No outstanding critical patient safety or data integrity defect.

## Reviewer and approval

- Epic owner: @ssuperliang
- Architecture/clinical/quality approval: @ssuperliang, approved 2026-12-31 on the basis of the E1 exit review (architecture review and acceptance-evidence review, both archived in [epic-exit-review.md](epic-exit-review.md)); the QA report's Go/No-Go conditions B1–B3 are closed by the same change set.
