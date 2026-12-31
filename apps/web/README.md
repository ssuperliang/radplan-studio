# @radplan/web

Shared React + TypeScript shell for browser and desktop delivery. This package owns presentation and client-local interaction only; server contracts and clinical safety rules remain in `@radplan/contracts-client` and the ASP.NET Core host.

## Run

Prerequisites: Node.js 22+, pnpm 12, and optionally the server host on `http://localhost:5080`.

```bash
pnpm install --frozen-lockfile
pnpm --filter @radplan/contracts-client build
pnpm --filter @radplan/web dev       # http://localhost:5173, API proxy to :5080
pnpm --filter @radplan/web test
pnpm --filter @radplan/web build     # static dist/ used by browser and desktop hosts
```

Copy `.env.example` to `.env.local` to use a non-default development server. Do not place credentials in Vite environment variables: they are embedded in the client bundle.

## Shell conventions

- Routes: `/`, `/patients`, `/contour`, `/plan`, `/review`, `/settings`; `Alt+1`–`Alt+6` navigate without intercepting editable controls.
- Patient/course/prescription/revision/approval/machine context stays above task content, including while the help dialog is open. The current context is explicitly demonstration data.
- View/read-only state uses text and symbols, never color alone. Controls have keyboard focus indicators and 44 px minimum targets; a skip link and native dialog provide accessible navigation.
- English and 简体中文 dictionaries share typed keys. Clinical numbers use explicit units and a locale-independent decimal separator.
- The capability panel consumes `GET /api/v1/capabilities`; failed or malformed loads fail closed and provide consequence, corrective action, `traceId` and retry.
- Permission gate (`src/auth/PermissionContext.tsx`) and session access panel (`src/components/SessionAccessPanel.tsx`) consume `GET /api/v1/session` permissions through `@radplan/contracts-client` `PermissionGate`; without a session or bearer token everything stays denied, and gated actions call APIs that enforce the same permission (see [authorization](../../docs/architecture/authorization.md)).
- The build has no desktop-specific imports. The desktop host loads the same `dist/` output and supplies connection configuration through the boundary introduced by T1.2.2/T1.2.4.

The component structure, visual design and routes are provisional; see [design change tolerance](../../docs/engineering/design-change-tolerance.md).

## First-run connection

With no saved profile, workspace routes redirect to `/connect` (T1.2.4). The wizard validates a managed server origin, optionally records a proxy origin, checks `/health/live`, `/health/ready` and `/api/v1/capabilities`, and shows TLS/proxy/readiness remediation. It never stores credentials or bypasses certificate validation. The version check also blocks incompatible client/server combinations and is repeated before every workspace entry. The explicitly labelled demonstration bypass is session-only. See [connection setup](../../docs/architecture/connection-setup.md) and [version compatibility](../../docs/architecture/versioning-and-upgrades.md).
