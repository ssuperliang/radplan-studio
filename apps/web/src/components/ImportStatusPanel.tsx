import { useCallback, useEffect, useMemo, useState } from "react";
import {
  createRadPlanClient,
  RadPlanApiError,
  toProblemError,
  type RadPlanClient,
  type components,
} from "@radplan/contracts-client";
import { PermissionProvider, RequirePermission } from "../auth/PermissionContext";
import { useLocalization, type MessageKey } from "../app/localization";
import { DiagnosticNotice } from "./DiagnosticNotice";
import {
  ATTENTION_STATES,
  IMPORT_PERMISSION,
  createIdempotencyKey,
  formatByteLength,
  needsAttention,
  parseDiagnostic,
  shortId,
} from "./import-status";

type SessionInfo = components["schemas"]["SessionInfo"];
type ImportBatchStatusView = components["schemas"]["ImportBatchStatusView"];
type ImportStagedInstanceView = components["schemas"]["ImportStagedInstanceView"];
type ImportPreviewWire = components["schemas"]["ImportPreviewWire"];
type ImportPreviewItemWire = components["schemas"]["ImportPreviewItemWire"];
type ImportPublishWire = components["schemas"]["ImportPublishWire"];
type ImportResolutionWire = components["schemas"]["ImportResolutionWire"];

interface ImportStatusPanelProps {
  serverUrl?: string;
  /** Bearer token obtained from the site identity provider; absent until interactive sign-in is wired. */
  accessToken?: string;
  fetch?: typeof globalThis.fetch;
  /** Maximum number of batches listed (server `GET /api/v1/import/staging/batches?limit=`). */
  limit?: number;
}

type SessionState =
  | { kind: "anonymous" }
  | { kind: "loading" }
  | { kind: "ready"; session: SessionInfo }
  | { kind: "error"; traceId?: string };

/**
 * Import status panel (F2.2 T2.2.5). Shows staged import batches with their source, per-state
 * progress counts, missing dependencies, conflicts and quarantined content, plus retry/resolution,
 * publish-with-preview and re-entry from the batch list. Without a bearer token the panel stays
 * fail closed and issues no request; with a token it loads the session so that the whole panel —
 * read-only views and actions alike — is gated on the server-issued `plan.import` permission,
 * mirroring the `RequirePermission` filter on every import endpoint.
 */
export function ImportStatusPanel({ serverUrl = "", accessToken, fetch, limit = 10 }: ImportStatusPanelProps) {
  const { t } = useLocalization();
  const token = accessToken?.trim() ?? "";
  const [attempt, setAttempt] = useState(0);
  const [state, setState] = useState<SessionState>({ kind: token ? "loading" : "anonymous" });

  const client = useMemo(
    () =>
      createRadPlanClient({
        baseUrl: serverUrl,
        fetch,
        headers: { Authorization: `Bearer ${token}` },
      }),
    [fetch, serverUrl, token],
  );

  useEffect(() => {
    if (!token) {
      setState({ kind: "anonymous" });
      return;
    }

    const controller = new AbortController();
    const load = async () => {
      setState({ kind: "loading" });
      try {
        const response = await client.GET("/api/v1/session", { signal: controller.signal });
        if (response.data) {
          setState({ kind: "ready", session: response.data });
          return;
        }
        const problem = toProblemError(response.response, response.error);
        setState({ kind: "error", traceId: problem.problem.traceId });
      } catch (error) {
        if (controller.signal.aborted) return;
        setState({
          kind: "error",
          traceId: error instanceof RadPlanApiError ? error.problem.traceId : undefined,
        });
      }
    };

    void load();
    return () => controller.abort();
  }, [attempt, client, token]);

  if (state.kind === "anonymous") {
    return <p data-testid="import-sign-in-required">{t("import.signInRequired")}</p>;
  }

  if (state.kind === "loading") {
    return <p role="status">{t("import.loading")}</p>;
  }

  if (state.kind === "error") {
    return (
      <DiagnosticNotice
        title={t("session.errorTitle")}
        consequence={t("session.errorConsequence")}
        action={t("session.errorAction")}
        traceId={state.traceId}
        onRetry={() => setAttempt((value) => value + 1)}
        retryLabel={t("common.retry")}
      />
    );
  }

  return (
    <PermissionProvider session={state.session}>
      <RequirePermission permission={IMPORT_PERMISSION}>
        <ImportBatchBrowser client={client} limit={limit} />
      </RequirePermission>
    </PermissionProvider>
  );
}

type BatchState =
  | { kind: "loading" }
  | { kind: "list"; batches: ImportBatchStatusView[] }
  | { kind: "detail"; batch: ImportBatchStatusView }
  | { kind: "error"; traceId?: string };

type ActionState =
  | { kind: "idle" }
  | { kind: "resolving" }
  | { kind: "resolved"; result: ImportResolutionWire }
  | { kind: "preview"; preview: ImportPreviewWire }
  | { kind: "publishing" }
  | { kind: "published"; result: ImportPublishWire }
  | { kind: "action-error"; traceId?: string };

const RESOLUTION_ROUTE = "/api/v1/import/staging/batches/{batchId}/resolution";
const PREVIEW_ROUTE = "/api/v1/import/staging/batches/{batchId}/preview";
const PUBLISH_ROUTE = "/api/v1/import/staging/batches/{batchId}/publish";

/**
 * Batch list / detail browser. The list endpoint already returns full batch views (instances
 * included), so opening a detail view works offline-first from cached data and refreshes from the
 * single-batch endpoint on demand — this is what makes a batch re-enterable after navigation.
 */
function ImportBatchBrowser({ client, limit }: { client: RadPlanClient; limit: number }) {
  const { t } = useLocalization();
  const [state, setState] = useState<BatchState>({ kind: "loading" });
  const [attempt, setAttempt] = useState(0);
  const [action, setAction] = useState<ActionState>({ kind: "idle" });

  const loadBatches = useCallback(
    async (signal: AbortSignal) => {
      setState({ kind: "loading" });
      setAction({ kind: "idle" });
      try {
        const response = await client.GET("/api/v1/import/staging/batches", {
          params: { query: { limit } },
          signal,
        });
        if (response.data) {
          setState({ kind: "list", batches: response.data });
          return;
        }
        const problem = toProblemError(response.response, response.error);
        setState({ kind: "error", traceId: problem.problem.traceId });
      } catch (error) {
        if (signal.aborted) return;
        setState({
          kind: "error",
          traceId: error instanceof RadPlanApiError ? error.problem.traceId : undefined,
        });
      }
    },
    [client, limit],
  );

  const loadBatch = useCallback(
    async (batchId: string, signal: AbortSignal) => {
      try {
        const response = await client.GET("/api/v1/import/staging/batches/{batchId}", {
          params: { path: { batchId } },
          signal,
        });
        if (response.data) {
          setState({ kind: "detail", batch: response.data });
          return;
        }
        const problem = toProblemError(response.response, response.error);
        setState({ kind: "error", traceId: problem.problem.traceId });
      } catch (error) {
        if (signal.aborted) return;
        setState({
          kind: "error",
          traceId: error instanceof RadPlanApiError ? error.problem.traceId : undefined,
        });
      }
    },
    [client],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadBatches(controller.signal);
    return () => controller.abort();
  }, [attempt, loadBatches]);

  const openBatch = (batch: ImportBatchStatusView) => {
    // The list view already carries every instance; show it immediately and reconcile in background.
    setState({ kind: "detail", batch });
    setAction({ kind: "idle" });
    const controller = new AbortController();
    void loadBatch(batch.batchId, controller.signal);
  };

  const refreshBatch = (batch: ImportBatchStatusView) => {
    const controller = new AbortController();
    void loadBatch(batch.batchId, controller.signal);
  };

  /** Re-runs server-side reference resolution; the batch is refreshed with the new verdict. */
  const runResolution = async (batchId: string) => {
    setAction({ kind: "resolving" });
    try {
      const response = await client.POST(RESOLUTION_ROUTE, { params: { path: { batchId } } });
      if (!response.data) throw toProblemError(response.response, response.error);
      await loadBatch(batchId, new AbortController().signal);
      setAction({ kind: "resolved", result: response.data });
    } catch (error) {
      if (error instanceof DOMException && error.name === "AbortError") return;
      setAction({
        kind: "action-error",
        traceId: error instanceof RadPlanApiError ? error.problem.traceId : undefined,
      });
    }
  };

  const openPublishPreview = async (batchId: string) => {
    setAction({ kind: "idle" });
    try {
      const response = await client.GET(PREVIEW_ROUTE, { params: { path: { batchId } } });
      if (!response.data) throw toProblemError(response.response, response.error);
      setAction({ kind: "preview", preview: response.data });
    } catch (error) {
      setAction({
        kind: "action-error",
        traceId: error instanceof RadPlanApiError ? error.problem.traceId : undefined,
      });
    }
  };

  /**
   * Confirms the publish. The idempotency key is generated per confirmation; if the request is
   * replayed (network retry, double submit) the server answers with the original result and
   * `replayed: true`, which the UI reports without claiming a new publish happened.
   */
  const confirmPublish = async (batchId: string) => {
    setAction({ kind: "publishing" });
    try {
      const response = await client.POST(PUBLISH_ROUTE, {
        params: { path: { batchId } },
        body: { instanceIds: null, idempotencyKey: createIdempotencyKey() },
      });
      if (!response.data) throw toProblemError(response.response, response.error);
      await loadBatch(batchId, new AbortController().signal);
      setAction({ kind: "published", result: response.data });
    } catch (error) {
      if (error instanceof DOMException && error.name === "AbortError") return;
      setAction({
        kind: "action-error",
        traceId: error instanceof RadPlanApiError ? error.problem.traceId : undefined,
      });
    }
  };

  if (state.kind === "loading") {
    return <p role="status">{t("import.loading")}</p>;
  }

  if (state.kind === "error") {
    return (
      <DiagnosticNotice
        title={t("import.listErrorTitle")}
        consequence={t("import.listErrorConsequence")}
        action={t("import.listErrorAction")}
        traceId={state.traceId}
        onRetry={() => setAttempt((value) => value + 1)}
        retryLabel={t("common.retry")}
      />
    );
  }

  if (state.kind === "list") {
    return <BatchList batches={state.batches} onOpen={openBatch} onReload={() => setAttempt((value) => value + 1)} />;
  }

  const batch = state.batch;
  return (
    <BatchDetail
      batch={batch}
      action={action}
      t={t}
      onBack={() => setAttempt((value) => value + 1)}
      onRefresh={() => refreshBatch(batch)}
      onRetryResolution={() => void runResolution(batch.batchId)}
      onPreview={() => void openPublishPreview(batch.batchId)}
      onPublish={() => void confirmPublish(batch.batchId)}
      onCancelAction={() => setAction({ kind: "idle" })}
    />
  );
}

interface BatchListProps {
  batches: ImportBatchStatusView[];
  onOpen: (batch: ImportBatchStatusView) => void;
  onReload: () => void;
}

function BatchList({ batches, onOpen, onReload }: BatchListProps) {
  const { t } = useLocalization();

  if (batches.length === 0) {
    return (
      <div data-testid="import-empty">
        <strong>{t("import.emptyTitle")}</strong>
        <p>{t("import.emptyBody")}</p>
        <button type="button" onClick={onReload}>
          {t("import.refresh")}
        </button>
      </div>
    );
  }

  return (
    <ul className="import-batch-list" aria-label={t("import.batchesLabel")}>
      {batches.map((batch) => (
        <li key={batch.batchId} className="import-batch-item" data-testid="import-batch-item" data-status={batch.status}>
          <p>
            <span className={`state-badge state-${batch.status}`}>{batch.status}</span>{" "}
            <strong>
              {t("import.source")}: {batch.sourceKind}
              {batch.sourceLabel ? ` · ${batch.sourceLabel}` : ""}
            </strong>
          </p>
          <p className="import-batch-meta">
            <code>{shortId(batch.batchId)}</code> · {t("import.created")}: {batch.createdAt}
          </p>
          <p className="import-batch-meta">
            {t("import.count.total")}: {batch.total} · {t("import.count.complete")}: {batch.complete} ·{" "}
            {t("import.count.unresolved")}: {batch.unresolved} · {t("import.count.conflicting")}: {batch.conflicting} ·{" "}
            {t("import.count.quarantined")}: {batch.quarantined}
            {needsAttention(batch) ? (
              <span className="state-badge state-unresolved" data-testid="import-attention-marker">
                ✕ {t("import.attentionBanner")}
              </span>
            ) : null}
          </p>
          <button type="button" onClick={() => onOpen(batch)}>
            {t("import.viewDetails")}
          </button>
        </li>
      ))}
    </ul>
  );
}

interface BatchDetailProps {
  batch: ImportBatchStatusView;
  action: ActionState;
  t: ReturnType<typeof useLocalization>["t"];
  onBack: () => void;
  onRefresh: () => void;
  onRetryResolution: () => void;
  onPreview: () => void;
  onPublish: () => void;
  onCancelAction: () => void;
}

/** Groups instances by wire state so each actionable problem gets its own diagnosis section. */
function groupByState(instances: ImportStagedInstanceView[]): Map<string, ImportStagedInstanceView[]> {
  const groups = new Map<string, ImportStagedInstanceView[]>();
  for (const instance of instances) {
    const bucket = groups.get(instance.objectState) ?? [];
    bucket.push(instance);
    groups.set(instance.objectState, bucket);
  }
  return groups;
}

function BatchDetail({ batch, action, t, onBack, onRefresh, onRetryResolution, onPreview, onPublish, onCancelAction }: BatchDetailProps) {
  const groups = groupByState(batch.instances);
  const attention = ATTENTION_STATES.flatMap((state) => groups.get(state) ?? []);

  const countEntries: ReadonlyArray<readonly [string, MessageKey, number]> = [
    ["import-count-total", "import.count.total", batch.total],
    ["import-count-complete", "import.count.complete", batch.complete],
    ["import-count-partial", "import.count.partial", batch.partial],
    ["import-count-unresolved", "import.count.unresolved", batch.unresolved],
    ["import-count-conflicting", "import.count.conflicting", batch.conflicting],
    ["import-count-quarantined", "import.count.quarantined", batch.quarantined],
    ["import-count-published", "import.count.published", batch.published],
  ];

  return (
    <div className="import-batch-detail" data-testid="import-batch-detail">
      <button type="button" onClick={onBack}>
        ← {t("import.backToList")}
      </button>
      <p>
        <span className={`state-badge state-${batch.status}`} data-testid="import-batch-status">
          {batch.status}
        </span>{" "}
        <strong>
          {t("import.source")}: {batch.sourceKind}
          {batch.sourceLabel ? ` · ${batch.sourceLabel}` : ""}
        </strong>
      </p>
      <p className="import-batch-meta">
        <code>{batch.batchId}</code> · {t("import.created")}: {batch.createdAt}
        {batch.publishedAt ? ` · ${t("import.publishedAt")}: ${batch.publishedAt}` : ""}
      </p>

      <section aria-labelledby="import-progress-title">
        <h3 id="import-progress-title">{t("import.progress")}</h3>
        <dl className="import-counts">
          {countEntries.map(([testId, labelKey, value]) => (
            <div key={testId}>
              <dt>{t(labelKey)}</dt>
              <dd data-testid={testId}>{value}</dd>
            </div>
          ))}
        </dl>
      </section>

      {needsAttention(batch) ? <p className="import-attention-banner">{t("import.attentionBanner")}</p> : null}

      <AttentionSection
        titleKey="import.unresolvedTitle"
        hintKey="import.unresolvedHint"
        instances={[...(groups.get("unresolved") ?? []), ...(groups.get("partial") ?? [])]}
        t={t}
        testId="import-unresolved"
      />
      <AttentionSection
        titleKey="import.conflictsTitle"
        hintKey="import.conflictsHint"
        instances={groups.get("conflicting") ?? []}
        t={t}
        testId="import-conflicts"
      />
      <AttentionSection
        titleKey="import.quarantinedTitle"
        hintKey="import.quarantinedHint"
        instances={groups.get("quarantined") ?? []}
        t={t}
        testId="import-quarantined"
      />
      {attention.length === 0 ? <p data-testid="import-no-attention">{t("import.noAttention")}</p> : null}

      <section className="import-actions" aria-label={t("import.progress")}>
        {batch.status !== "published" ? (
          <>
            <button type="button" onClick={onRetryResolution} disabled={action.kind === "resolving"}>
              {action.kind === "resolving" ? t("import.resolving") : t("import.retryResolution")}
            </button>
            <button type="button" onClick={onPreview} disabled={action.kind === "resolving" || action.kind === "publishing"}>
              {t("import.publishPreview")}
            </button>
          </>
        ) : null}
        <button type="button" onClick={onRefresh}>
          {t("import.refresh")}
        </button>
      </section>

      {action.kind === "resolving" ? <p role="status">{t("import.resolving")}</p> : null}
      {action.kind === "resolved" ? (
        <p role="status" data-testid="import-resolution-result">
          {t("import.resolutionDone")} {t("import.resolutionResolved")}: {action.result.resolved} · status:{" "}
          {action.result.status}
          {action.result.diagnostics.length > 0 ? (
            <DiagnosticList diagnostics={action.result.diagnostics} />
          ) : null}
        </p>
      ) : null}
      {action.kind === "publishing" ? <p role="status">{t("import.publishing")}</p> : null}
      {action.kind === "published" ? (
        <p role="status" data-testid="import-publish-result">
          {action.result.replayed ? t("import.publishReplayed") : `${t("import.publishedDone")} ${action.result.objects.length} ${t("import.publishedObjects")}`}
          {action.result.diagnostics.length > 0 ? (
            <DiagnosticList diagnostics={action.result.diagnostics} />
          ) : null}
        </p>
      ) : null}
      {action.kind === "action-error" ? (
        <DiagnosticNotice
          title={t("import.actionErrorTitle")}
          consequence={t("import.actionErrorConsequence")}
          action={t("import.actionErrorAction")}
          traceId={action.traceId}
        />
      ) : null}

      {action.kind === "preview" ? (
        <PublishPreview preview={action.preview} t={t} onPublish={onPublish} onCancel={onCancelAction} />
      ) : null}
    </div>
  );
}

interface AttentionSectionProps {
  titleKey: "import.unresolvedTitle" | "import.conflictsTitle" | "import.quarantinedTitle";
  hintKey: "import.unresolvedHint" | "import.conflictsHint" | "import.quarantinedHint";
  instances: ImportStagedInstanceView[];
  t: ReturnType<typeof useLocalization>["t"];
  testId: string;
}

/**
 * The acceptance red line: each flagged instance is listed with the structured diagnostics
 * (stable code + message) so the operator can tell what is missing, why, and what to do next.
 */
function AttentionSection({ titleKey, hintKey, instances, t, testId }: AttentionSectionProps) {
  if (instances.length === 0) return null;
  return (
    <section className="import-attention" aria-labelledby={`${testId}-title`} data-testid={testId}>
      <h3 id={`${testId}-title`}>
        {t(titleKey)} ({instances.length})
      </h3>
      <p>{t(hintKey)}</p>
      <ul>
        {instances.map((instance) => (
          <li key={instance.stagedInstanceId} className="import-instance" data-state={instance.objectState}>
            <p>
              <span className={`state-badge state-${instance.objectState}`}>{instance.objectState}</span>{" "}
              <strong>{instance.modality ?? t("import.unknownModality")}</strong> ·{" "}
              <code>{shortId(instance.stagedInstanceId)}</code>
              {instance.sopInstanceUid ? (
                <>
                  {" · "}
                  <code>SOP {instance.sopInstanceUid}</code>
                </>
              ) : null}
              {instance.sourceLocation ? (
                <>
                  {" · "}
                  <code>{instance.sourceLocation}</code>
                </>
              ) : null}{" "}
              · {formatByteLength(Number(instance.byteLength))}
            </p>
            <DiagnosticList diagnostics={instance.diagnostics} label={t("import.diagnostics")} />
          </li>
        ))}
      </ul>
    </section>
  );
}

function DiagnosticList({ diagnostics, label }: { diagnostics: readonly string[]; label?: string }) {
  if (diagnostics.length === 0) return null;
  return (
    <>
      {label ? <p className="import-diagnostics-label">{label}:</p> : null}
      <ul className="import-diagnostics">
        {diagnostics.map((raw, index) => {
          const { code, message } = parseDiagnostic(raw);
          return (
            <li key={index}>
              <code>{code}</code> {message}
            </li>
          );
        })}
      </ul>
    </>
  );
}

function PublishPreview({
  preview,
  t,
  onPublish,
  onCancel,
}: {
  preview: ImportPreviewWire;
  t: ReturnType<typeof useLocalization>["t"];
  onPublish: () => void;
  onCancel: () => void;
}) {
  return (
    <section className="import-preview" aria-labelledby="import-preview-title" data-testid="import-publish-preview">
      <h3 id="import-preview-title">{t("import.previewTitle")}</h3>
      <p>
        {preview.publishable ? t("import.previewReady") : t("import.previewBlocked")}{" "}
        <span className={`state-badge ${preview.publishable ? "state-ready" : "state-blocked"}`} data-testid="import-preview-verdict">
          {preview.publishable ? t("import.previewPublishable") : t("import.previewBlockedItem")}
        </span>
      </p>
      <ul>
        {preview.items.map((item: ImportPreviewItemWire) => (
          <li key={item.stagedInstanceId} className="import-instance" data-publishable={String(item.publishable)}>
            <p>
              <code>{shortId(item.stagedInstanceId)}</code> · {item.objectState} · {item.identityOutcome} ·{" "}
              <span className={`state-badge ${item.publishable ? "state-complete" : "state-blocked"}`}>
                {item.publishable ? t("import.previewPublishable") : t("import.previewBlockedItem")}
              </span>
            </p>
            <DiagnosticList diagnostics={item.diagnostics} />
          </li>
        ))}
      </ul>
      <div className="import-actions">
        <button type="button" onClick={onPublish} disabled={!preview.publishable} data-testid="import-confirm-publish">
          {t("import.publish")}
        </button>
        <button type="button" onClick={onCancel}>
          {t("import.cancel")}
        </button>
      </div>
    </section>
  );
}
