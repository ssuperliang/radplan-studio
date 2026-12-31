import { createContext, useCallback, useContext, useMemo, useState, type ReactNode } from "react";
import {
  clearStoredProfile,
  loadStoredProfile,
  saveProfile,
  type ConnectionProfile,
  type ProfileLoadResult,
} from "./connection-profile";

interface ConnectionValue {
  profile: ConnectionProfile | null;
  problem: ProfileLoadResult["problem"];
  connect: (profile: ConnectionProfile) => string | null;
  disconnect: () => void;
  dismissProblem: () => void;
}

const ConnectionContext = createContext<ConnectionValue | null>(null);
const DEMO_KEY = "radplan.workspace.demo";

export function ConnectionProvider({ children }: { children: ReactNode }) {
  const initial = useMemo(() => loadStoredProfile(), []);
  const [profile, setProfile] = useState<ConnectionProfile | null>(initial.profile);
  const [problem, setProblem] = useState(initial.problem);
  const [demoMode, setDemoMode] = useState(() => {
    try {
      return window.sessionStorage.getItem(DEMO_KEY) === "1";
    } catch {
      return false;
    }
  });

  const connect = useCallback((next: ConnectionProfile) => {
    const failure = saveProfile(next);
    if (failure) return failure;
    setProfile(next);
    setProblem(undefined);
    return null;
  }, []);

  const disconnect = useCallback(() => {
    clearStoredProfile();
    setProfile(null);
  }, []);

  const value = useMemo<ConnectionValue>(
    () => ({
      profile,
      problem,
      connect,
      disconnect,
      dismissProblem: () => setProblem(undefined),
    }),
    [profile, problem, connect, disconnect],
  );

  return (
    <ConnectionContext.Provider value={value}>
      <DemoModeContext.Provider value={{ demoMode, setDemoMode: (enabled: boolean) => {
        try {
          if (enabled) window.sessionStorage.setItem(DEMO_KEY, "1");
          else window.sessionStorage.removeItem(DEMO_KEY);
        } catch {
          // Session storage is optional; the current in-memory choice still applies.
        }
        setDemoMode(enabled);
      } }}>
        {children}
      </DemoModeContext.Provider>
    </ConnectionContext.Provider>
  );
}

const DemoModeContext = createContext<{ demoMode: boolean; setDemoMode: (enabled: boolean) => void } | null>(null);

export function useConnection(): ConnectionValue {
  const value = useContext(ConnectionContext);
  if (!value) throw new Error("useConnection must be used inside ConnectionProvider");
  return value;
}

export function useDemoMode() {
  const value = useContext(DemoModeContext);
  if (!value) throw new Error("useDemoMode must be used inside ConnectionProvider");
  return value;
}

export function resetDemoModeForTests(): void {
  try {
    window.sessionStorage.clear();
    window.localStorage.removeItem("radplan.connection.v1");
  } catch {
    // Ignore storage failures in test environments.
  }
}
