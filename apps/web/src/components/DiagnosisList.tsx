import type { ConnectionDiagnosis } from "../connection/diagnostics";

export function DiagnosisList({ diagnosis }: { diagnosis: ConnectionDiagnosis }) {
  return (
    <section className="diagnosis" aria-labelledby="diagnosis-title" aria-live="polite">
      <h2 id="diagnosis-title">{diagnosis.ok ? "Connection successful" : "Connection needs attention"}</h2>
      <ol>
        {diagnosis.checks.map((check) => (
          <li key={check.id} className={`check-${check.status}`} data-check={check.id}>
            <strong>
              {check.status === "pass" ? "✓" : check.status === "fail" ? "✕" : "ⓘ"} {check.label}
            </strong>
            <p>{check.detail}</p>
            {check.remediation ? (
              <p className="remediation">
                <strong>Fix:</strong> {check.remediation}
              </p>
            ) : null}
            {check.traceId ? <code>Trace: {check.traceId}</code> : null}
          </li>
        ))}
      </ol>
    </section>
  );
}
