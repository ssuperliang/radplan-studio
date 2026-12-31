import { useState, type FormEvent } from "react";
import { useNavigate } from "react-router-dom";
import { useConnection, useDemoMode } from "../connection/ConnectionContext";
import { createProfile, loadStoredProfile, validateProfile } from "../connection/connection-profile";
import { diagnoseConnection, type ConnectionDiagnosis } from "../connection/diagnostics";
import { useLocalization } from "../app/localization";

export function ConnectPage({ fetchImpl = globalThis.fetch }: { fetchImpl?: typeof globalThis.fetch }) {
  const { t } = useLocalization();
  const { profile, connect, problem } = useConnection();
  const { setDemoMode } = useDemoMode();
  const navigate = useNavigate();
  const [name, setName] = useState(profile?.name ?? "Clinical server");
  const [serverUrl, setServerUrl] = useState(profile?.serverUrl ?? "");
  const [proxyUrl, setProxyUrl] = useState(profile?.proxyUrl ?? "");
  const [diagnosis, setDiagnosis] = useState<ConnectionDiagnosis | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [mode, setMode] = useState<"managed" | "standalone">("managed");
  const [corruptStorage] = useState(() => loadStoredProfile().problem ?? null);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setError(null);
    setDiagnosis(null);
    const candidate = createProfile({ name, mode, serverUrl, proxyUrl: proxyUrl || undefined });
    const problems = validateProfile(candidate);
    if (problems.length > 0) {
      setError(problems.join(" "));
      return;
    }
    setBusy(true);
    try {
      const result = await diagnoseConnection(candidate, fetchImpl);
      setDiagnosis(result);
      if (!result.ok) return;
      const saveFailure = connect(candidate);
      if (saveFailure) {
        setError(saveFailure);
        return;
      }
      setDemoMode(false);
      navigate("/", { replace: true });
    } finally {
      setBusy(false);
    }
  }

  function continueDemo() {
    setDemoMode(true);
    navigate("/", { replace: true });
  }

  return (
    <main className="connect-page" id="main-content">
      <div className="connect-card">
        <p className="eyebrow">First-run setup · T1.2.4</p>
        <h1>Connect RadPlan Studio</h1>
        <p className="connect-lede">Choose how this workstation reaches the clinical workspace. Connection profiles never store passwords or bypass certificate validation.</p>

        {problem ?? corruptStorage ? (
          <div className="diagnostic-notice" role="alert">
            <strong>{(problem ?? corruptStorage)!.message}</strong>
            <p>{(problem ?? corruptStorage)!.action}</p>
          </div>
        ) : null}

        <form onSubmit={submit} noValidate>
          <fieldset className="mode-choice">
            <legend>Workspace mode</legend>
            <label className={mode === "managed" ? "selected" : undefined}>
              <input type="radio" name="mode" checked={mode === "managed"} onChange={() => setMode("managed")} disabled={busy} />
              <span><strong>Managed server</strong><small>Connect to a site-managed RadPlan Studio server (recommended).</small></span>
            </label>
            <label className={mode === "standalone" ? "selected" : undefined}>
              <input type="radio" name="mode" checked={mode === "standalone"} onChange={() => setMode("standalone")} disabled={busy} />
              <span><strong>Standalone workspace</strong><small>Optional; requires a separately installed local service bundle. Not included in this connected-client package.</small></span>
            </label>
          </fieldset>

          <label className="field">
            <span>Profile name</span>
            <input value={name} onChange={(event) => setName(event.target.value)} disabled={busy || mode === "standalone"} autoComplete="off" />
          </label>
          <label className="field">
            <span>Managed server address</span>
            <input
              type="url"
              inputMode="url"
              value={serverUrl}
              onChange={(event) => setServerUrl(event.target.value)}
              placeholder="https://radplan.example.org"
              disabled={busy || mode === "standalone"}
              autoComplete="url"
              aria-describedby="server-help"
            />
            <small id="server-help">Enter the origin only. HTTPS is required except for localhost development.</small>
          </label>
          <details className="advanced-connect">
            <summary>Proxy and certificate options</summary>
            <label className="field">
              <span>Explicit HTTP/SOCKS proxy (optional)</span>
              <input value={proxyUrl} onChange={(event) => setProxyUrl(event.target.value)} placeholder="http://proxy.example.org:8080" disabled={busy || mode === "standalone"} />
            </label>
            <p><strong>TLS certificate validation:</strong> the browser or desktop host validates the certificate against the OS trust store and server name. Untrusted certificates are never bypassed. If your site uses an enterprise CA, install it through your managed device policy before testing.</p>
            <p><strong>Proxy diagnostics:</strong> leave the field empty to use OS proxy settings; enter an origin only (no credentials). Credentials belong in the OS credential store.</p>
          </details>

          {error ? <p className="inline-error" role="alert">{error}</p> : null}

          <div className="wizard-actions">
            <button type="submit" className="primary-button" disabled={busy}>{busy ? "Testing connection…" : "Test connection and open workspace"}</button>
            <button type="button" onClick={continueDemo} disabled={busy}>Open demonstration workspace without connecting</button>
          </div>
        </form>

        {diagnosis ? (
          <section className="diagnosis" aria-labelledby="diagnosis-title" aria-live="polite">
            <h2 id="diagnosis-title">{diagnosis.ok ? "Connection successful" : "Connection needs attention"}</h2>
            <ol>
              {diagnosis.checks.map((check) => (
                <li key={check.id} className={`check-${check.status}`} data-check={check.id}>
                  <strong>{check.status === "pass" ? "✓" : check.status === "fail" ? "✕" : "ⓘ"} {check.label}</strong>
                  <p>{check.detail}</p>
                  {check.remediation ? <p className="remediation"><strong>Fix:</strong> {check.remediation}</p> : null}
                  {check.traceId ? <code>Trace: {check.traceId}</code> : null}
                </li>
              ))}
            </ol>
          </section>
        ) : null}

        <p className="connect-footnote">Single sign-on and credential entry are provided by the enterprise authentication task (T1.3.3). {t("context.readonly")} · RadPlan Studio 0.1.0</p>
      </div>
    </main>
  );
}
