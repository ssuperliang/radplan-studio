# Capability registry and gating

**Status:** Baseline — implemented by [T1.1.5](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.1-monorepo-and-modular-backend/T1.1.5-implement-feature-capability-registry.md) (2026-12-31).  
**Sources:** [Software Architecture Design v0.3](../Software%20Architecture%20Design%20v0.3.md) §2.1 (commissioning, capability gating and configuration), §11 (security and regulatory engineering); TPS-FR-126 (gate particle capability), TPS-FR-164 (manage feature availability); AR-003/004.  
**Implementation:** [RadPlan.Contracts/Capabilities](../../src/Contracts/RadPlan.Contracts/Capabilities) (catalog, keys, read-model contracts) and [src/BuildingBlocks/RadPlan.Capabilities](../../src/BuildingBlocks/RadPlan.Capabilities) (evaluation, configuration, endpoint gate).  
**Executable evidence:** [RadPlan.Capabilities.Tests](../../tests/unit/RadPlan.Capabilities.Tests), [RadPlan.Server.Tests](../../tests/integration/RadPlan.Server.Tests), [RadPlan.Server.ContractTests](../../tests/contract/RadPlan.Server.ContractTests), [@radplan/contracts-client](../../src/Contracts/RadPlan.Contracts.Client/src/capabilities.test.ts).

## Purpose

A capability is a workflow, modality, engine or interface that may only be used when the site is
licensed, commissioned and regulatorily authorized for it. The registry evaluates that state once
and exposes it in three places that must agree:

1. **HTTP read model** (`GET /api/v1/capabilities`) — what the UI uses to hide or disable workflows.
2. **Server endpoint gate** (`RequireCapability`) — the authoritative block for every API call.
3. **Client gate** (`CapabilityGate` in `@radplan/contracts-client`) — throws before a UI action
   attempts a request, carrying the same blocker list.

Uncommissioned functionality is therefore blocked at the API even if the UI is bypassed, and the UI
can explain *why* something is unavailable instead of presenting a dead control.

## Capability catalog

Definitions are code-owned in `CapabilityCatalog` so keys, categories and regional rules cannot
drift between deployments. Keys are stable v1 contract values — never rename or reuse one.

| Key | Category | Requires regional authorization |
|---|---|---|
| `modality.photon` | Modality | no |
| `modality.electron` | Modality | no |
| `modality.proton` | Modality | yes |
| `modality.carbon` | Modality | yes |
| `engine.dose-calculation` | Engine | no |
| `engine.optimization` | Engine | no |
| `engine.registration` | Engine | no |
| `workflow.arc` | Workflow | no |
| `workflow.adaptive` | Workflow | yes |
| `interop.dimse` | Interoperability | no |
| `interop.dicomweb` | Interoperability | no |

## Site configuration

The site state is the `Capabilities` configuration section (bound to `CapabilityRegistryOptions`,
defaults in [apps/server/appsettings.json](../../apps/server/appsettings.json)):

```json
{
  "Capabilities": {
    "SiteId": "sample-site",
    "SiteName": "RadPlan Sample Site",
    "Region": "SAMPLE",
    "RegionAuthorizedCapabilities": [],
    "Licenses": [
      { "Id": "LIC-SAMPLE-001", "Capabilities": ["modality.photon", "engine.dose-calculation"], "ExpiresOn": "2027-12-31" }
    ],
    "Commissioning": [
      { "Id": "COM-SAMPLE-001", "Capability": "modality.photon", "Reference": "LINAC-SAMPLE-01 photon", "CommissionedOn": "2026-01-15", "ExpiresOn": null }
    ]
  }
}
```

- **License** — at least one entitlement must include the capability key and be valid on the
  evaluation date (`ExpiresOn` is an inclusive UTC date; omit for no expiry).
- **Commissioning** — at least one record must cover the capability, be effective
  (`CommissionedOn <= today`), and not expired (`ExpiresOn` inclusive, omit for no expiry).
  `Reference` identifies the machine, engine model/version or interface the record covers.
- **Regulatory region** — for catalog entries with `RequiresRegionalAuthorization = true`, the key
  must also be listed in `RegionAuthorizedCapabilities` for the configured `Region`.

The shipped `appsettings.json` is **sample site data** for local runs and tests. Production
deployments override `Capabilities` through environment variables, user secrets or mounted
configuration; a commissioned-site administration API and persistence replace the configuration
source in later work items without changing `ICapabilityRegistry` or any consumer.

`CapabilityRegistryOptionsValidator` runs at startup (`ValidateOnStart`): missing site identity or
region, unknown capability keys, duplicate ids, incomplete records and `ExpiresOn` before
`CommissionedOn` fail the boot with a list of actionable messages. The registry never enables a
capability on a configuration error.

## Evaluation rules

Evaluation is pure and date-based on the UTC date from `TimeProvider` (injectable for tests):

| Condition | Blocker code |
|---|---|
| Key not in `CapabilityCatalog` | `unknown_capability` |
| Regional authorization required but not listed for the region | `region_not_authorized` |
| No licence entitlement includes the key | `not_licensed` |
| Entitlements exist but none is valid on the date | `license_expired` |
| No commissioning record exists for the key | `not_commissioned` |
| Records exist but none is effective yet (future `CommissionedOn`) | `not_commissioned` (message names the effective date) |
| Records exist but all are expired | `commissioning_expired` |

A capability is `enabled` only when **zero** blockers apply. All unmet prerequisites are returned
together — an administrator sees every missing step in one pass. Unknown keys fail closed: the
gate blocks them and the catalog read model returns them disabled.

## HTTP API

| Method & path | Response | Notes |
|---|---|---|
| `GET /api/v1/capabilities` | `200` `CapabilityOverview` | Site identity, `asOf` UTC date and every catalog capability with `enabled` and `blockers`. Not itself gated. |
| `GET /api/v1/capabilities/{capabilityKey}` | `200` `CapabilityAvailability` or `404` problem `not_found` | Single capability; unknown keys return an actionable 404. |
| Any endpoint annotated `RequireCapability(...)` | `200`/normal response, or `403` problem `capability_unavailable` | Blocked before the handler runs. |

Blocked endpoint example (`application/problem+json`):

```json
{
  "type": "https://radplan.example/problems/capability-unavailable",
  "title": "Capability unavailable",
  "status": 403,
  "detail": "Region 'SAMPLE' is not authorized for 'modality.proton'. … No licence entitlement covers …",
  "code": "capability_unavailable",
  "traceId": "00-…-00",
  "capability": "modality.proton",
  "blockers": [
    { "code": "region_not_authorized", "message": "…" }
  ]
}
```

The `code` is `capability_unavailable` (distinct from generic `forbidden`, so clients can tell a
commissioning block from an authorization failure). `ProblemDocument` remains the canonical error
envelope; `capability` and `blockers` are additional extension members for this problem type.

## Enforcing in server endpoints

Add the gate when mapping a handler; the required capability is a compile-time constant and unknown
keys are rejected when the route is mapped:

```csharp
app.MapPost("/api/v1/planning/proton-plans", HandleAsync)
   .RequireCapability(CapabilityKeys.ModalityProton);
```

Handlers are not invoked when the capability is blocked. Use `ICapabilityRegistry.Evaluate(key)`
directly in deeper services when a capability must be checked inside a workflow (for example
switching a plan's modality); do not reimplement the rules.

## Enforcing in the UI

`@radplan/contracts-client` exposes a gate built from the same overview:

```ts
import { createCapabilityGate } from "@radplan/contracts-client";

const result = await client.GET("/api/v1/capabilities");
const gate = createCapabilityGate(result.data!);

if (gate.isEnabled("modality.proton")) {
  showProtonWorkflow();
} else {
  showUnavailableReason(gate.blockers("modality.proton"));
}

// Before an action that needs the capability:
gate.require("modality.proton"); // throws CapabilityUnavailableError with blockers
```

Unknown keys are treated as disabled (`isEnabled` returns `false`, `require` throws), and no UI
path can make a blocked call succeed — the server filter evaluates the same registry.

## Verification

- **Registry rules** (`RadPlan.Capabilities.Tests`, 20 tests): enabled/blocked per condition,
  inclusive expiry boundary, future commissioning, multiple blockers, regional authorization for
  proton/carbon, multiple records where one is valid, catalog key uniqueness/format, and every
  validation failure path.
- **HTTP behaviour** (`RadPlan.Server.Tests`): overview and detail payloads, unknown capability
  404, configuration override flipping a blocked capability to enabled, startup failure on invalid
  configuration, and a TestServer pipeline proving `RequireCapability` returns a 403
  `capability_unavailable` problem (with capability and blockers) without invoking the handler
  while an enabled capability reaches it; unknown keys are rejected at mapping time.
- **Contract** (`RadPlan.Server.ContractTests`): the OpenAPI snapshot declares the capability
  endpoints and schemas, the 404 response references the canonical `Problem` schema, and live
  payloads conform to `CapabilityOverview` / `CapabilityAvailability` / `CapabilityBlocker`.
- **Client** (`capabilities.test.ts`, 5 tests): gate state, blockers, `require` errors, fail-closed
  unknown keys and typed fetch of the capabilities endpoint.
- **Live check:** published server returns 11 catalog capabilities; with the sample configuration
  proton/carbon/adaptive are `enabled: false` with all three blockers while commissioned photon
  capabilities are `enabled: true`.

## Adding a capability

1. Add the key constant to `CapabilityKeys` and the definition to `CapabilityCatalog`.
2. Reference it from `RequireCapability(...)` / the UI gate where the workflow is exposed.
3. Add it to site configuration where it is licensed/commissioned (never add sample defaults to a
   clinical deployment).
4. Extend registry/contract tests when the rule shape changes; regenerate the OpenAPI snapshot and
   TypeScript schema (see [api-contract-conventions.md](api-contract-conventions.md)).
