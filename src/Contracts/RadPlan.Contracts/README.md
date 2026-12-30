# RadPlan.Contracts

Shared, versioned contracts for RadPlan Studio.

This project is the single place for cross-module and client/backend contract
building blocks: stable identifiers, units and frame-of-reference descriptors,
error envelopes, pagination primitives, and the module boundary markers
(`IModule`, `ModuleDescriptor`) introduced by `T1.1.3`.

Module-specific contracts live with their module under
`src/Modules/<Name>/RadPlan.Modules.<Name>.Contracts` and may reference only
this project and the contracts of modules declared in
[docs/architecture/module-boundaries.md](../../../docs/architecture/module-boundaries.md).
The OpenAPI -> TypeScript generation baseline is established by `T1.1.4`.

It intentionally contains no business logic.
