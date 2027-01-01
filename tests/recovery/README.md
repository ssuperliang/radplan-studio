# Recovery fault tests (`tests/recovery`)

Project: `RadPlan.Recovery.Tests/RadPlan.Recovery.Tests.csproj` (registered in `RadPlanStudio.slnx` under `/tests/recovery/` and in `tests/test-impact-map.json` so `tests/recovery/**` changes select the `dotnet` suite).

## Run locally

Requires a PostgreSQL 16 server where the configured user can `CREATE DATABASE` / `DROP DATABASE` (each test creates an isolated `radplan_fault_*` database and drops it with `FORCE` on dispose). Tests skip body execution only when `RADPLAN_TEST_POSTGRES` is unset — CI always sets it and enforces the zero-skip guard.

```bash
export RADPLAN_TEST_POSTGRES="Host=localhost;Port=5432;Database=postgres;Username=radplan;Password=radplan"
dotnet test tests/recovery/RadPlan.Recovery.Tests/RadPlan.Recovery.Tests.csproj -c Release

# Optional: append machine-readable measured RPO/RTO records to a JSONL file:
RADPLAN_RECOVERY_METRICS_OUT=/tmp/recovery-metrics.jsonl dotnet test tests/recovery/RadPlan.Recovery.Tests/RadPlan.Recovery.Tests.csproj -c Release
```

`xunit.runner.json` disables parallel collections in this project so wall-clock RTO measurements are not distorted by cross-test CPU contention.

## Scenarios covered

| Scenario | File | Simulation |
|---|---|---|
| Process crash mid-command | `RecoveryFaultMatrixTests.cs` | `pg_terminate_backend` of workload session after journal save before commit; fresh DI restart + `RecoverAsync` + idempotent retry. |
| Power loss before journal flush | `RecoveryFaultMatrixTests.cs` | `pg_terminate_backend` after clinical draft mutation before journal save; fresh DI restart + verification + retry. |
| Network drop after commit | `RecoveryFaultMatrixTests.cs` | `AfterCommitBeforeAck` hook throwing `HttpRequestException`; 4 concurrent identical retries after restart. |
| Storage write outage | `RecoveryFaultMatrixTests.cs` | PostgreSQL `BEFORE INSERT` trigger raising SQLSTATE `53100` (`disk_full` / ENOSPC) on `command_journal`; 3 failed attempts, then restore + restart. |
| Worker death mid-push | `RecoveryFaultMatrixTests.cs` | Orphan `InFlight` outbound transfers + unpublished import batch; 2 concurrent `RecoverAsync` on separate fresh DI containers. |
| Storage/network endpoint outage (HTTP) | `StorageAndDowntimeFaultTests.cs` | Live HTTP host connected to unreachable closed loopback port; readiness + fail-closed 503 writes + direct `ClinicalDowntimeGuard` DB-unreachable branch + reconnect to normal. |

Full measured RPO/RTO values and non-claims: [`docs/verification/F2.5-recovery-fault-report.md`](../../docs/verification/F2.5-recovery-fault-report.md).
