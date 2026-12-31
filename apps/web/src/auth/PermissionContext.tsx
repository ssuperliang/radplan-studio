import { createContext, useContext, useMemo, type ReactNode } from "react";
import { createPermissionGate, type PermissionGate, type SessionInfo } from "@radplan/contracts-client";
import { useLocalization } from "../app/localization";

/** Fail-closed default: components used without a provider see no granted permissions. */
const denyAll = createPermissionGate(null);
const PermissionContext = createContext<PermissionGate>(denyAll);

interface PermissionProviderProps {
  session: Pick<SessionInfo, "permissions"> | null;
  children: ReactNode;
}

/**
 * Provides the server-issued permission gate for the current session. The gate is built from
 * `SessionInfo.permissions` (`GET /api/v1/session`), so the UI branches on the same decisions the
 * server enforces with `RequirePermission`; no role rules are duplicated in the browser
 * (TPS-FR-163/164). A missing session denies everything.
 */
export function PermissionProvider({ session, children }: PermissionProviderProps) {
  const gate = useMemo(() => createPermissionGate(session), [session]);
  return <PermissionContext.Provider value={gate}>{children}</PermissionContext.Provider>;
}

export function usePermissionGate(): PermissionGate {
  return useContext(PermissionContext);
}

export function useHasPermission(permission: string): boolean {
  return usePermissionGate().has(permission);
}

interface RequirePermissionProps {
  permission: string;
  fallback?: ReactNode;
  children: ReactNode;
}

/** Renders children only when the server-issued session grants the permission; otherwise a fail-closed notice. */
export function RequirePermission({ permission, fallback, children }: RequirePermissionProps) {
  const allowed = useHasPermission(permission);
  if (allowed) return <>{children}</>;
  return <>{fallback ?? <PermissionDeniedNotice permission={permission} />}</>;
}

/** Inline denial notice that names the missing permission and states that nothing changed. */
export function PermissionDeniedNotice({ permission }: { permission: string }) {
  const { t } = useLocalization();
  return (
    <section className="diagnostic-notice" role="status" data-testid="permission-denied">
      <strong>{t("permission.denied.title")}</strong>
      <p>
        {t("permission.denied.body")} <code>{permission}</code>
      </p>
      <p>{t("permission.denied.action")}</p>
    </section>
  );
}
