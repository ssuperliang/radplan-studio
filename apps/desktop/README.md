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
