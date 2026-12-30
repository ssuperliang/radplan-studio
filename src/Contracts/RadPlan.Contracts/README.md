# RadPlan.Contracts

Shared, versioned contracts for RadPlan Studio.

This project is the single place for cross-module and client/backend contract
building blocks:

- `Modules/` — module boundary markers (`IModule`, `ModuleDescriptor`).
- `Capabilities/` — capability keys/catalog, blocker codes, status/availability read models and
  `ICapabilityRegistry` (site gating by licence, commissioning and regional authorization).
- `Errors/` — `RadPlanErrorCodes` (stable `code` values for RFC 9457 problem responses)
  and `ProblemDocument` (the wire shape mirrored by the OpenAPI `Problem` schema).
- `Pagination/` — `PageRequest` (cursor + bounded limit, default 50, max 200) and
  `PageResponse<T>` (`items` + `nextCursor`).

Module-specific contracts live with their module under
`src/Modules/<Name>/RadPlan.Modules.<Name>.Contracts` and may reference only
this project and the contracts of modules declared in
[docs/architecture/module-boundaries.md](../../../docs/architecture/module-boundaries.md).

API conventions and the OpenAPI → TypeScript generation workflow are defined in
[docs/architecture/api-contract-conventions.md](../../../docs/architecture/api-contract-conventions.md);
the generated client lives in `src/Contracts/RadPlan.Contracts.Client`.

It intentionally contains no business logic.
