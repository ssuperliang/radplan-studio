# Epic E4: Planning, Computation and Clinical Decision Workflow

**Status:** Ready  
**Architecture baseline:** v0.3  
**Functional baseline:** TPS-FR-001–189 (applicability by module)

## Outcome and scope

Deliver the planning, computation and clinical decision workflow workstream as part of the Modern TPS product architecture. Clinical deployment is conditional on risk control, verification and approved release evidence.

## Features (5)

- [F4.1: Prescription, protocols and machine commissioning](F4.1-prescription-protocols-and-machine-commissioning/feature.md)
- [F4.2: Compute worker and durable orchestration](F4.2-compute-worker-and-durable-orchestration/feature.md)
- [F4.3: Dose calculation and physical modeling](F4.3-dose-calculation-and-physical-modeling/feature.md)
- [F4.4: Optimization and automated planning](F4.4-optimization-and-automated-planning/feature.md)
- [F4.5: Plan evaluation and clinical safety gates](F4.5-plan-evaluation-and-clinical-safety-gates/feature.md)

## Cross-epic dependencies and risks

- Integrate with common domain contracts, immutable clinical revisions, authorization and CI evidence.
- Track unresolved cross-epic dependencies and interface changes in the central status register.
- Optional modalities remain independently commissioned and capability-gated.

## Epic acceptance and release evidence

- Every feature Done, reviewed and integrated.
- End-to-end demonstrator, regression results, risk traceability and deployment/operation evidence accepted.
- No outstanding critical patient safety or data integrity defect.

## Reviewer and approval

- Epic owner: TBD
- Architecture/clinical/quality approval: TBD
