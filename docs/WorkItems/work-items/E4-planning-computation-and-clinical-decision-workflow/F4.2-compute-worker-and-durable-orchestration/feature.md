# Feature F4.2: Compute worker and durable orchestration

**Status:** Ready  
**Epic:** E4  
**Requirements:** TPS-FR-065-075,086,090-091  
**Architecture baseline:** v0.3, proposed

## Objective and scope

Deliver the capability **Compute worker and durable orchestration** through the implementation tasks below, maintaining clinical safety and interoperability constraints.

## Deliverables and interfaces

- Deliverables and interface changes are detailed in the linked task files.
- Review applicable client/backend contracts IF-01–IF-16 and typed clinical data models from architecture v0.3.
- Provide versioned interfaces, tests, diagnostic events and documentation where applicable.

## Dependencies and risks

- Depends on relevant foundation, canonical clinical data model and approved clinical requirements.
- Risks: clinical data integrity, interoperability semantics, numerical reproducibility, security, and regression impacts as applicable.
- Resolve exact cross-feature blockers during refinement; record them in the status register.

## Tasks (5)

- [T4.2.1: Define native engine ABI](T4.2.1-define-native-engine-abi.md)
- [T4.2.2: Implement durable job queue](T4.2.2-implement-durable-job-queue.md)
- [T4.2.3: Implement CPU/GPU resource manager](T4.2.3-implement-cpu-gpu-resource-manager.md)
- [T4.2.4: Implement calculation input manifests](T4.2.4-implement-calculation-input-manifests.md)
- [T4.2.5: Implement checkpoint/result publication](T4.2.5-implement-checkpoint-result-publication.md)

## Feature acceptance and evidence

- All child tasks Done with evidence links and reviewed exceptions.
- Feature-level integration and negative-path tests pass.
- Requirements, risk controls and architecture/interface traceability reviewed.

## Reviewer and approval

- Owner: TBD
- Engineering/clinical reviewers: TBD
- Approval record: TBD
