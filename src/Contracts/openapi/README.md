# OpenAPI contract snapshots

Versioned OpenAPI documents for the RadPlan Studio HTTP API. These files are the committed
source for TypeScript client generation (`src/Contracts/RadPlan.Contracts.Client`).

| File | Document | Server endpoint |
|---|---|---|
| `radplan-api-v1.json` | v1 (`info.version` 1.0.0) | `GET /openapi/v1.json` |

## How the snapshot is produced

The server generates the document (`Microsoft.AspNetCore.OpenApi`) and customizes it in
`apps/server/OpenApi/RadPlanOpenApiDocument.cs` (info, relative server URL, `Problem` and `EntityId`
schemas, `Limit`/`Cursor` parameters). The committed snapshot must equal the server output; a
contract test (`tests/contract/RadPlan.Server.ContractTests`) fails otherwise.

```bash
# Refresh the snapshot after an intentional API change
RADPLAN_UPDATE_OPENAPI_SNAPSHOT=1 dotnet test tests/contract/RadPlan.Server.ContractTests/RadPlan.Server.ContractTests.csproj -c Release

# Regenerate the TypeScript schema
pnpm --filter @radplan/contracts-client generate
```

Conventions (errors, IDs, units, pagination, versioning) are defined in
[docs/architecture/api-contract-conventions.md](../../../docs/architecture/api-contract-conventions.md).
