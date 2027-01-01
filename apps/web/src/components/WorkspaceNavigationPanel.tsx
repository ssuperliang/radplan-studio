import { useState } from "react";
import { useLocalization, type MessageKey } from "../app/localization";
import { canGoBack, canGoForward, type WorkspaceSnapshotState } from "../workspace/navigation-state";
import type { WorkspaceSnapshotSync } from "../workspace/useWorkspaceSnapshotSync";
import type { ExplorerObject, ExplorerView } from "../workspace/multi-view";
import { DiagnosticNotice } from "./DiagnosticNotice";

interface WorkspaceNavigationPanelProps {
  view: ExplorerView;
  state: WorkspaceSnapshotState;
  sync: WorkspaceSnapshotSync;
}

const STATUS_KEYS: Record<WorkspaceSnapshotSync["status"], MessageKey> = {
  idle: "workspace.status.idle",
  loading: "workspace.status.loading",
  saving: "workspace.status.saving",
  saved: "workspace.status.saved",
  conflict: "workspace.status.conflict",
  error: "workspace.status.error",
};

/** Navigation state controls (F2.4 T2.4.5): plan switching, saved views, back/forward and versioned snapshots. */
export function WorkspaceNavigationPanel({
  view,
  state,
  sync,
}: WorkspaceNavigationPanelProps) {
  const { t } = useLocalization();
  const [label, setLabel] = useState("");
  const plans = view.objects.filter((object: ExplorerObject) => object.kind === "Plan");

  const handlePlanChange = (value: string) => {
    if (!value) return;
    const plan = plans.find((item: ExplorerObject) => item.objectId === value);
    sync.switchPlan(value, {
      revisionId: plan?.latestRevisionId ?? null,
      label: plan?.logicalName ?? value,
    });
  };

  const handleSaveNamedView = () => {
    const trimmed = label.trim();
    if (!trimmed) return;
    sync.saveNamedView(trimmed);
    setLabel("");
  };

  return (
    <section className="content-card" aria-label={t("workspace.heading")} data-testid="navigation-state-panel">
      <h2>{t("workspace.heading")}</h2>
      <div className="workspace-nav-controls">
        <label>
          {t("workspace.activePlan")}
          <select
            aria-label={t("workspace.activePlan")}
            value={state.activePlanObjectId ?? ""}
            onChange={(event) => handlePlanChange(event.target.value)}
          >
            <option value="">{t("workspace.noPlan")}</option>
            {plans.map((plan: ExplorerObject) => (
              <option key={plan.objectId} value={plan.objectId}>
                {plan.logicalName ?? plan.objectId}
                {plan.latestRevisionNo !== null ? ` · v${plan.latestRevisionNo} (${plan.approvalState})` : ""}
              </option>
            ))}
          </select>
        </label>
        <button type="button" onClick={sync.back} disabled={!canGoBack(state)}>
          {t("workspace.back")}
        </button>
        <button type="button" onClick={sync.forward} disabled={!canGoForward(state)}>
          {t("workspace.forward")}
        </button>
      </div>

      {state.activePlanObjectId && <p data-testid="plan-restored-note">{t("workspace.planRestored")}</p>}

      <div className="workspace-nav-controls">
        <label>
          {t("workspace.saveViewLabel")}
          <input
            aria-label={t("workspace.saveViewLabel")}
            value={label}
            onChange={(event) => setLabel(event.target.value)}
            placeholder={t("workspace.saveViewLabel")}
          />
        </label>
        <button type="button" onClick={handleSaveNamedView} disabled={!label.trim()}>
          {t("workspace.saveView")}
        </button>
      </div>

      <h3>{t("workspace.savedViews")}</h3>
      {state.savedViews.length === 0 ? (
        <p>{t("workspace.noSavedViews")}</p>
      ) : (
        <ul>
          {state.savedViews.map((saved) => (
            <li key={saved.viewId}>
              <span>{saved.label}</span>
              <button type="button" onClick={() => sync.restoreNamedView(saved.viewId)}>
                {t("workspace.restoreView")}
              </button>
            </li>
          ))}
        </ul>
      )}

      <div className="workspace-nav-controls" data-testid="workspace-sync-status" data-status={sync.status}>
        <span>{t(STATUS_KEYS[sync.status])}</span>
        {sync.version > 0 && (
          <span data-testid="workspace-version">
            {t("workspace.version")}: {sync.version}
          </span>
        )}
        <button type="button" onClick={() => void sync.saveNow()}>
          {t("workspace.saveSnapshot")}
        </button>
        <button type="button" onClick={() => void sync.reload()}>
          {t("workspace.reloadSnapshot")}
        </button>
        <button
          type="button"
          data-testid="recover-workspace-button"
          disabled={sync.recovering || !sync.workspaceId}
          onClick={() => void sync.recover()}
        >
          {t(sync.recovering ? "workspace.recovering" : "workspace.recoverAfterCrash")}
        </button>
      </div>

      {sync.recoveryReport && (
        <div data-testid="recovery-summary" data-has-draft={String(sync.recoveryReport.hasDraftWork)}>
          <p>{t("workspace.recoverySummary")}: {sync.recoveryReport.summaryMessage}</p>
          {sync.recoveryReport.hasDraftWork && <p>{t("workspace.recoveryDraftNotice")}</p>}
        </div>
      )}

      {sync.diagnostic && (
        <DiagnosticNotice
          title={t(sync.diagnostic.titleKey as MessageKey)}
          consequence={t(sync.diagnostic.consequenceKey as MessageKey)}
          action={sync.diagnostic.detail ?? t(sync.diagnostic.actionKey as MessageKey)}
          traceId={sync.diagnostic.traceId}
          onRetry={() => void sync.reload()}
          retryLabel={t("workspace.reloadSnapshot")}
        />
      )}
    </section>
  );
}
