# Shared Client Shell

**Status:** implemented by T1.2.1 (2026-12-31), provisional design
**Requirements:** AR-001/009; TPS-FR-168–178
**Related:** [design change tolerance](../engineering/design-change-tolerance.md) · [capability registry](capability-registry.md) · [authorization](authorization.md) · [API conventions](api-contract-conventions.md)

## Purpose and boundary

`@radplan/web` (`apps/web`) is one React + TypeScript application for browser and desktop delivery. Vite emits a static `dist/`; the browser uses a development proxy or deployed web server, while the Tauri 2 desktop host (T1.2.2) loads the same output. No desktop-specific API is imported by shell components, so host selection does not fork the UI.

The shell is **not** a clinical calculation or authorization boundary. Typed API access belongs to `@radplan/contracts-client`; capability and clinical authorization remain server-enforced. Patient identity and immutable revisions will come from F2.1 rather than from UI-local models.

## Task and safety context

The route table is the single source for Workspace, Patients, Contour, Plan, Review and Settings. Pointer navigation and `Alt+1`–`Alt+6` use the same table; shortcuts are ignored for editable targets. This supports movement between tasks without changing applications or reimporting data (TPS-FR-168/170).

A persistent context region exposes patient identity, course, prescription, plan revision, approval and machine (TPS-FR-169). It remains mounted when the native help dialog opens. The shell currently displays unmistakably labelled demonstration data; it does not claim a real patient selection. Read-only state is expressed with both text and a symbol, and advanced controls use progressive disclosure (TPS-FR-171/173/175).

## Diagnostics and failure behavior

`DiagnosticNotice` requires a consequence and corrective action, with an optional `traceId` and retry. The capability read model fails closed on transport, HTTP or parse failures: optional workflows cannot be inferred available. Render failures reach an error boundary that excludes clinical payloads from logs and supplies a diagnostic identifier (TPS-FR-172).

## Permissions and session gate

`PermissionProvider`/`RequirePermission` (`apps/web/src/auth/PermissionContext.tsx`) consume the server-issued `SessionInfo.permissions` through the shared `PermissionGate` from `@radplan/contracts-client`; role rules are never re-derived in the browser. With no session or provider every permission is denied, and `PermissionDeniedNotice` states that no clinical change was made. `SessionAccessPanel` loads `/api/v1/session` with a supplied bearer token (no request and a sign-in-required state without one) and gates the schema-status action on `system.schema.read`, the same permission the API enforces. The API remains the authorization boundary; see [authorization](authorization.md).

## Accessibility and localization

- Semantic landmarks, a skip link, native `dialog`, visible focus, 44 px targets and keyboard task navigation.
- Status is never color-only; the layout adapts to narrow screens and honors reduced-motion preferences.
- Typed message keys support `en` and `zh-CN`, and update the document language. Missing keys fall back to English.
- Clinical values are formatted with explicit units and invariant decimal separators; locale must not alter interpretation (TPS-FR-178).
- Contextual help names shell version 0.1.0; version-matched IFU links will replace the placeholder when product documentation is released (TPS-FR-176).

## Verification

Vitest + Testing Library cover route/shortcut mapping, editable-target exclusion, persistent safety context during a modal operation, read-only non-color cues, locale switching, locale-independent number formatting, capability blocker disclosure, problem `traceId`, fail-closed errors and retry. Production typechecking and the Vite build are additional gates.

## Deliberate follow-ups

The current patient context, routes, visual tokens and component layout are replaceable. Real patient selection arrives with F2.1/F2.4; connection profiles with T1.2.4; signed desktop packaging with T1.2.3; collaboration, rendering and clinical controls with their respective features. None requires moving server-side safety rules into this shell.
