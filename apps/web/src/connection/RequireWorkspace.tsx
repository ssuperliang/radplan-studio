import { useEffect, useState, type ReactNode } from "react";
import { Link, Navigate } from "react-router-dom";
import { useConnection, useDemoMode } from "./ConnectionContext";
import { diagnoseConnection, type ConnectionDiagnosis } from "./diagnostics";
import type { ConnectionProfile } from "./connection-profile";
import { DiagnosisList } from "../components/DiagnosisList";

/** First-run gate: no stored profile and no explicit demo mode routes to connection setup. */
export function RequireWorkspace({ children }: { children: ReactNode }) {
  const { profile } = useConnection();
  const { demoMode } = useDemoMode();
  if (!profile && !demoMode) return <Navigate to="/connect" replace />;
  if (demoMode) return <>{children}</>;
  return <CompatibleServerGate profile={profile!}>{children}</CompatibleServerGate>;
}

/**
 * Rechecks version compatibility on every workspace entry so an upgraded server or outdated
 * client cannot mix incompatible contracts. Failure blocks the workspace with remediation.
 */
function CompatibleServerGate({ profile, children }: { profile: ConnectionProfile; children: ReactNode }) {
  const [attempt, setAttempt] = useState(0);
  const [diagnosis, setDiagnosis] = useState<ConnectionDiagnosis | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    setDiagnosis(null);
    void diagnoseConnection(profile).then((result) => {
      if (!controller.signal.aborted) setDiagnosis(result);
    });
    return () => controller.abort();
  }, [attempt, profile]);

  if (!diagnosis) {
    return (
      <main className="connect-page" id="main-content">
        <p role="status" className="connect-card">Checking client/server compatibility…</p>
      </main>
    );
  }
  if (!diagnosis.ok) {
    return (
      <main className="connect-page" id="main-content">
        <div className="connect-card">
          <DiagnosisList diagnosis={diagnosis} />
          <div className="wizard-actions">
            <button type="button" className="primary-button" onClick={() => setAttempt((value) => value + 1)}>
              Retry compatibility check
            </button>
            <Link to="/connect">Connection settings</Link>
          </div>
          <p className="connect-footnote">The workspace stays closed until this server passes compatibility checks. No clinical data was changed.</p>
        </div>
      </main>
    );
  }
  return <>{children}</>;
}
