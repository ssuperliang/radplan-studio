# Container deployments

Container build entry points. The server image is a **stateless application host**: PostgreSQL and
object storage remain external managed services, and all environment-specific settings, credentials
and secrets are supplied at runtime (environment variables or mounted secret files); nothing secret
is baked into the image.

## Server image (T1.4.1)

`server/Dockerfile` builds `RadPlan.Server` in two stages from the repository root:

```bash
docker build --file deployment/containers/server/Dockerfile --tag radplan-server:local .
bash deployment/containers/smoke-test.sh radplan-server:local
```

- **Build stage** uses `mcr.microsoft.com/dotnet/sdk:10.0`, restores with the pinned SDK/lock state
  (`global.json`) and publishes `apps/server/RadPlan.Server.csproj` in Release mode without an
  apphost.
- **Runtime stage** uses `mcr.microsoft.com/dotnet/aspnet:10.0`, runs as the non-root `$APP_UID`
  user, listens on `http://+:8080`, and exposes `dotnet RadPlan.Server.dll`. `/app/data/artifacts` is
  writable for the local filesystem artifact backend; mount a persistent volume there or configure
  the S3-compatible backend for production.
- **Smoke check** runs the container on `127.0.0.1:18080` (override with a second argument), polls
  `GET /health/live` for up to 30 seconds and fails if the host never reports `Healthy`. The
  readiness probe `/health/ready` additionally requires a configured, compatible PostgreSQL schema.

Example runtime configuration:

```bash
docker run --rm -p 8080:8080 \
  -e Persistence__ConnectionString="Host=postgres;Database=radplan;Username=radplan;Password=..." \
  -e Authentication__Authority="https://identity.example.org/realms/radplan" \
  -e ArtifactAccess__SigningKeyReference="env:RADPLAN_ARTIFACT_ACCESS_KEY" \
  radplan-server:local
```

Never place passwords, signing keys or patient data in the Dockerfile or image layers. Registry
push and production image signing require release credentials and are recorded as release gates in
`docs/architecture/release-pipeline.md`.

The release-candidate `container` job builds `radplan-server:<version>`, runs the liveness smoke
and records `container-evidence.json` with the immutable image digest and base image digest
resolved by `docker image inspect` (via `deployment/release/container-evidence.mjs`). The
`assemble` job generates `sbom-container.cdx.json` (CycloneDX 1.5) from that evidence: the
`radplan-server` root component's purl is pinned to the recorded image digest, properties carry
the image/base digests, and the NuGet inventory is attached. The release manifest and provenance
carry the same `container` binding, and `verify-release.mjs` re-checks it. For production OCI image
signing, `deployment/release/container-signing-hook.mjs` produces a detached Ed25519 signature
record over an immutable image digest supplied by the release agent; it holds no keys/credentials
itself and fails closed when they are absent. Pushing the image, resolving its registry digest and
OCI signing remain release-agent gates (see [release tooling](../release/README.md)).

## Monitoring wiring (T1.5.4)

The server container exposes `GET /metrics` (Prometheus scrape format, anonymous like the health
probes; aggregate counters/gauges only — no PHI) and `GET /api/v1/diagnostics/operations` (admin
permission). Sample Prometheus/Grafana provisioning lives in
[`deployment/observability`](../observability/prometheus/prometheus.yml); wiring a real collector,
dashboards and alert routing at a site is an operations task (F5.5), not a container-image concern.

## Placeholders

`on-prem/` and other orchestration/deployment assets belong to later tasks (F5.5 operational
readiness). Kubernetes is intentionally not required by the architecture.
