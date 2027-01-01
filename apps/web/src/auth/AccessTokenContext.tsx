import { createContext, useContext, type ReactNode } from "react";

const AccessTokenContext = createContext<string | undefined>(undefined);

/**
 * Shares the current bearer token with routed clinical views (F2.4 deep links). Interactive
 * sign-in is not wired in the shell yet; when no token is available the views stay fail-closed
 * and issue no requests. Tests and embedding hosts supply a token through this provider.
 */
export function AccessTokenProvider({ token, children }: { token?: string; children: ReactNode }) {
  return <AccessTokenContext.Provider value={token}>{children}</AccessTokenContext.Provider>;
}

export function useAccessToken(): string | undefined {
  return useContext(AccessTokenContext);
}
