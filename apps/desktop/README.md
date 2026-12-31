# RadPlan Studio desktop host prototype

Tauri 2 shell for the **same** `@radplan/web` bundle used in the browser. The prototype is a connected client only: it does not install PostgreSQL, launch a local clinical backend or store credentials.

## Prerequisite validation

The prototype requires the per-OS prerequisites in [ADR-023](../../docs/adr/ADR-023-desktop-host-prototype.md): Rust, Tauri platform dependencies, WebView2 on Windows and WKWebView/Xcode tools on macOS. These are build-host prerequisites, not clinical user prerequisites; T1.2.3 packages the runtime for end users.

```bash
pnpm install --frozen-lockfile
pnpm --filter @radplan/web build
pnpm --filter @radplan/desktop test
pnpm --filter @radplan/desktop dev       # native debug window
pnpm --filter @radplan/desktop package   # signed packaging gates land in T1.2.3
```

`pnpm --filter @radplan/desktop build` validates host configuration without compiling Rust; the real native build is `package`. A Linux build host additionally needs the Tauri WebKitGTK system packages. Windows/macOS builds and GPU validation must run on their target OS.

## Security boundary

- Production loads bundled `apps/web/dist`, not a remote application origin.
- CSP disables objects, forms, framing and arbitrary default content; HTTPS server connections are explicit.
- The only granted WebView permission is `core:default`; no filesystem, shell, dialog or plugin permissions.
- `get_host_info` is a versioned, non-clinical IPC command. It exposes host/version/OS/architecture and `localBackend: not-installed`; it never carries patient data or credentials.

The host choice is a qualified prototype decision, not final platform qualification. See the ADR and platform matrix before changing host technology.

## Upgrade, rollback and repair

The upgrade controller (`updater/update-controller.mjs`, exposed through `scripts/upgrade.mjs`) verifies release manifests/hashes, stages packages outside the active pointer, switches versions atomically with rollback on failure, recovers interrupted operations, and repairs corrupt active packages from a verified previous version. User data under `data/` is never modified.

```bash
node apps/desktop/scripts/upgrade.mjs status --root <install-root>
node apps/desktop/scripts/upgrade.mjs stage --root <install-root> --version 0.2.0 \
  --artifact <package> --manifest <package>.manifest.json --platform windows-x64
node apps/desktop/scripts/upgrade.mjs activate --root <install-root> --version 0.2.0 --platform windows-x64
node apps/desktop/scripts/upgrade.mjs rollback --root <install-root>
node apps/desktop/scripts/upgrade.mjs repair --root <install-root>
```

See [version compatibility, upgrade, rollback and repair](../../docs/architecture/versioning-and-upgrades.md). Background self-update wiring and target-OS signed-update validation remain release-pipeline work (T1.4.3/F5.5).
