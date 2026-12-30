# RadPlan.Contracts

Shared, versioned contracts for RadPlan Studio.

This project is the single place for cross-module and client/backend contract
building blocks: stable identifiers, units and frame-of-reference descriptors,
error envelopes and pagination primitives. Module-specific contracts
(patient, imaging, structures, planning, dose, approval, interoperability,
workspace) are added by `T1.1.3`, and the OpenAPI -> TypeScript generation
baseline is established by `T1.1.4`.

It intentionally contains no business logic.
