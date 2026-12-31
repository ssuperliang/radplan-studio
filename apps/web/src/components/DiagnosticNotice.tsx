interface DiagnosticNoticeProps {
  title: string;
  consequence: string;
  action: string;
  traceId?: string;
  onRetry?: () => void;
  retryLabel?: string;
}

/** TPS-FR-172: consequence, affected operation and corrective action are always explicit. */
export function DiagnosticNotice({
  title,
  consequence,
  action,
  traceId,
  onRetry,
  retryLabel = "Retry",
}: DiagnosticNoticeProps) {
  return (
    <section className="diagnostic-notice" role="alert" aria-labelledby="diagnostic-title">
      <strong id="diagnostic-title">{title}</strong>
      <p>{consequence}</p>
      <p>{action}</p>
      {traceId ? <code>Trace: {traceId}</code> : null}
      {onRetry ? (
        <button type="button" onClick={onRetry}>
          {retryLabel}
        </button>
      ) : null}
    </section>
  );
}
