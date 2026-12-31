# ADR-023: Desktop host prototype — Tauri 2 with a .NET WebView fallback

**Status:** Proposed; qualified for connected-client prototyping only, not clinical release
**Date:** 2026-12-31
**Work item:** T1.2.2 / F1.2
**Requirements:** AR-001/009; TPS-FR-165,168–178
**Supersedes:** none — elaborates architecture v0.3 §5 desktop packaging decision and proposed ADR host direction

## Context

One React/TypeScript UI must run in the browser and on Windows/macOS without creating a second clinical UI. The desktop host must render WebGL2 (with evaluated WebGPU), enforce a narrow security boundary, support signed one-click installation and updates, and optionally manage a local backend without asking users to install a database.

Architecture v0.3 proposes Tauri but explicitly requires verification of WebView2, WKWebView, GPU behavior and local-service lifecycle. A .NET host using WebView2/WKWebView is the fallback; Avalonia is rejected for this purpose because it would create a second UI implementation.

## Decision

Use **Tauri 2** for the `apps/desktop` prototype. It loads the unchanged `@radplan/web` production bundle and exposes only a versioned, non-clinical `get_host_info` IPC command. Production content is bundled, the CSP denies objects/forms/framing, and WebView permissions are limited to `core:default`.

The prototype supports **connected-client mode only**. It does not bundle PostgreSQL, object storage, credentials or a local backend. Standalone operation remains separately licensed/capability-gated and requires a reviewed managed-service design.

Retain **.NET WebView** as the fallback if target-OS validation finds a blocking graphics, enterprise-deployment, accessibility or local-service limitation. The host decision is isolated from the UI and API contracts, so changing it does not rewrite clinical screens.

## Option comparison

| Criterion | Tauri 2 prototype | .NET WebView host |
|---|---|---|
| Shared React UI | Yes; static `apps/web/dist` | Yes; same static bundle |
| Windows renderer | System WebView2/Chromium; runtime presence and GPU policy must be validated | Same WebView2 renderer; .NET controls bootstrapper behavior directly |
| macOS renderer | System WKWebView; WebGL/WebGPU behavior must be validated | Same WKWebView through a native/.NET hosting layer |
| Runtime/install size | Small native host; WebView2 evergreen runtime may require bootstrapper | Larger unless .NET runtime is shared/self-contained choices are tuned; similar WebView2 need |
| Native/local service integration | Rust commands/process supervision; .NET clinical libraries cannot be called directly | Direct in-process or child-process integration with existing .NET host |
| Security surface | Small command/permission surface; Rust + WebView supply chain | .NET + WebView supply chain; more familiar to existing backend team |
| Cross-platform build | Rust targets and Tauri bundlers on each OS | .NET plus OS-specific WebView hosting code and installers |
| Clinical release evidence | Pending target-OS/GPU/accessibility/installer evidence | Pending the same evidence; not a validated fallback today |

## Qualified platform matrix

“Prototype-qualified” means the configuration and host contract are checked, **not** that a native release has passed on that OS. Every release cell remains pending evidence from a target-OS build agent.

| Platform / architecture | Renderer and runtime | Prototype status | Release qualification required before clinical distribution |
|---|---|---|---|
| Windows 11 x64 | WebView2 evergreen, Chromium | Supported target; not executed in Linux workspace | Signed NSIS install as standard/admin user; WebView2 absent/outdated; GPU allow/blocklist; WebGL2; keyboard/screen reader; enterprise proxy/TLS; reconnect; upgrade/rollback/uninstall |
| Windows 11 arm64 | WebView2 evergreen, Chromium | Deferred — no target build or ARM native dependency evidence | Native ARM host and bundled dependency validation; otherwise explicitly unsupported |
| macOS 14+ Apple silicon | WKWebView | Supported target; not executed in Linux workspace | Signed/notarized app/PKG; WebGL2/WKWebView compatibility; camera/file entitlements absent; Keychain/profile storage; proxy/TLS; upgrade/rollback |
| macOS 14+ Intel x64 | WKWebView | Supported target; not executed | Same matrix on Intel; universal vs per-architecture artifact decision |
| Linux | WebKitGTK | Configuration/cargo metadata only; **not a supported clinical target** | No clinical release commitment; development-only builds require system WebKitGTK |
| Browser: current Edge/Chrome/Safari | Browser engine | Shared shell implemented and component-tested | Browser/GPU matrix, accessibility, CSP and deployment validation in E3/F5.4 |

### Hard release gates

1. Windows WebView2 bootstrap/offline installation and enterprise update policy are verified; no developer SDK is required.
2. WebGL2 rendering and context-loss recovery pass on every supported GPU/driver cell; WebGPU is optional and never assumed.
3. OS keyboard navigation, contrast, scaling and screen-reader smoke tests pass; browser success is not accepted as desktop evidence.
4. Local backend, if introduced, has a managed child-process lifecycle, least-privilege IPC, automated backup/restore, restart recovery and support diagnostics.
5. Signed installer, macOS notarization, staged update, failed-install recovery and data-preserving rollback pass on target OS agents.

## Consequences

- The web app remains host-neutral; desktop-specific behavior crosses a versioned IPC contract only.
- Rust and per-OS build hosts become release-build prerequisites, bundled away from end users by T1.2.3.
- The prototype cannot be used as evidence that Windows/macOS installers, graphics or standalone mode are clinically qualified.
- A fallback to .NET WebView requires updating this ADR and platform matrix, not forking `apps/web`.

## Verification in this task

Five Node host-contract tests verify the shared bundle path, no remote production origin, CSP invariants, stable identity/version, least-privilege permissions and non-clinical versioned IPC. `cargo metadata` validates the Rust manifest/dependency resolution. Native Windows/macOS execution is explicitly unverified and listed as a release gate above.
