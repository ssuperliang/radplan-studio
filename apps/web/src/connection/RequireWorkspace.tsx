import type { ReactNode } from "react";
import { Navigate } from "react-router-dom";
import { useConnection, useDemoMode } from "./ConnectionContext";

/** First-run gate: no stored profile and no explicit demo mode routes to connection setup. */
export function RequireWorkspace({ children }: { children: ReactNode }) {
  const { profile } = useConnection();
  const { demoMode } = useDemoMode();
  if (!profile && !demoMode) return <Navigate to="/connect" replace />;
  return <>{children}</>;
}
