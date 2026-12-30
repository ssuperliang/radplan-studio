# RadPlan.Server

Single ASP.NET Core host for the RadPlan Studio modular monolith (`apps/server`).

## Run locally

```bash
dotnet run --project apps/server/RadPlan.Server.csproj
# http://localhost:5080
```

## Endpoints

| Path | Purpose | Notes |
|---|---|---|
| `GET /health/live` | Liveness probe | Always `200` once the host is running; no dependency checks. |
| `GET /health/ready` | Readiness probe | Runs checks tagged `ready`; currently the `self` check (host booted, configuration valid). Returns `503` when a check is unhealthy. |

Both endpoints return a small JSON document:

```json
{
  "status": "Healthy",
  "service": "RadPlan.Server",
  "checks": [
    { "name": "self", "status": "Healthy", "description": "…", "durationMilliseconds": 0.12 }
  ],
  "totalDurationMilliseconds": 0.3
}
```

Unhandled errors and empty status-code responses are returned as RFC 9110 `ProblemDetails` (`application/problem+json`) with a `traceId`.

## Configuration layers

Applied in order, later sources override earlier ones (standard ASP.NET Core precedence):

1. `apps/server/appsettings.json`
2. `apps/server/appsettings.{ASPNETCORE_ENVIRONMENT}.json`
3. User secrets in `Development`
4. Environment variables — `Section__Key` (for example `Server__Name=RadPlan.Server` or `Logging__LogLevel__Default=Debug`)
5. Command-line arguments (for example `--Server:Name=RadPlan.Server`)

Bound section — **`Server`** (`ServerOptions`):

| Key | Required | Default | Validation |
|---|---|---|---|
| `Server:Name` | yes | `RadPlan.Server` | non-empty, max 128 chars |
| `Server:PublicBaseUrl` | no | — | absolute URL when set |

Options are validated at startup (`ValidateOnStart`): an invalid configuration fails the boot with an `OptionsValidationException` naming the offending member, instead of serving traffic in a bad state.

## Dependency injection

- `IOptions<ServerOptions>` — validated host options.
- `AddProblemDetails()` — uniform error responses.
- `AddHealthChecks()` + `SelfHealthCheck` (`self`, tag `ready`) — baseline readiness; infrastructure checks (PostgreSQL, object storage, workers) are added in later tasks (T1.3.x, T4.2.x).
