import type { RadPlanClient } from "@radplan/contracts-client";
import { useLocalization, type MessageKey } from "../app/localization";
import {
  evaluateCachedReference,
  type CachedReferenceAssessment,
  type RevisionFreshnessItem,
  type WatchedRevisionReference,
} from "../workspace/offline-state";
import { useClinicalFreshness, type ClinicalFreshnessStatus } from "../workspace/useClinicalFreshness";

export interface ClinicalFreshnessNoticeData {
  status: ClinicalFreshnessStatus;
  watched: readonly WatchedRevisionReference[];
  hasUnsyncedChanges?: boolean;
}

function actionLabelKey(assessment: CachedReferenceAssessment): MessageKey {
  switch (assessment.cacheAction) {
    case "purge_local_cache":
      return "offline.actionPurgeCache";
    case "do_not_use_stale":
      return "offline.actionDoNotUseStale";
    case "refresh_from_server":
      return "offline.actionRefreshFromServer";
    case "reuse_online_verified":
      return "offline.actionReuseVerified";
    case "reuse_read_only_labelled":
    default:
      return "offline.actionLabelReadOnly";
  }
}

/**
 * Safety status strip (F2.5 T2.5.4): disconnected, downtime read-only, access-revoked, stale and
 * unsynced states are always explicit, with consequence and corrective action (TPS-FR-172/188).
 */
export function ClinicalFreshnessBannerView({ status, watched, hasUnsyncedChanges = false }: ClinicalFreshnessNoticeData) {
  const { t } = useLocalization();
  const assessments = watched.map((entry) =>
    evaluateCachedReference({
      connectivity: status.connectivity,
      downtimeReadOnly: status.downtimeReadOnly,
      server: status.itemsByRevisionId[entry.revisionId] ?? null,
      accessRevoked: status.accessRevoked,
    }));

  const nonCurrent = assessments.filter((entry) => !entry.isUsableAsCurrent);
  const refresh = () => void status.refresh();

  return (
    <div className="clinical-freshness-strip" data-testid="clinical-freshness-strip">
      {status.accessRevoked ? (
        <section className="diagnostic-notice" role="alert" data-testid="clinical-access-revoked-banner">
          <strong>{t("offline.revokedTitle")}</strong>
          <p>{t("offline.revokedConsequence")}</p>
          <p>{t("offline.revokedAction")}</p>
          {status.traceId ? <code>Trace: {status.traceId}</code> : null}
        </section>
      ) : null}

      {status.connectivity === "offline" ? (
        <section className="diagnostic-notice" role="status" data-testid="clinical-offline-banner" data-can-approve="false">
          <strong>{t("offline.offlineTitle")}</strong>
          <p>{t("offline.offlineConsequence")}</p>
          <p>{t("offline.offlineAction")}</p>
          <button type="button" onClick={refresh} disabled={status.checking}>{t("common.retry")}</button>
        </section>
      ) : null}

      {status.downtimeReadOnly && !status.accessRevoked ? (
        <section className="diagnostic-notice" role="status" data-testid="clinical-downtime-banner" data-can-approve="false">
          <strong>{t("offline.downtimeTitle")}</strong>
          <p>{status.mode?.reason ?? t("offline.downtimeConsequence")}</p>
          <p>{t("offline.downtimeAction")}</p>
        </section>
      ) : null}

      {hasUnsyncedChanges ? (
        <section className="diagnostic-notice" role="status" data-testid="clinical-unsynced-changes">
          <strong>{t("offline.unsyncedTitle")}</strong>
          <p>{t("offline.unsyncedConsequence")}</p>
          <p>{t("offline.unsyncedAction")}</p>
        </section>
      ) : null}

      {!status.accessRevoked && assessments.length > 0 ? (
        <ul data-testid="clinical-reference-assessments">
          {watched.map((entry, index) => {
            const assessment = assessments[index]!;
            const item: RevisionFreshnessItem | undefined = status.itemsByRevisionId[entry.revisionId];
            return (
              <li
                key={`${entry.itemId}-${entry.revisionId}`}
                data-testid={`clinical-reference-${entry.itemId}`}
                data-classification={assessment.classification}
                data-usable-as-current={String(assessment.isUsableAsCurrent)}
              >
                <strong>{t(assessment.labelKey as MessageKey)}</strong>
                {item ? <span> — {item.diagnostic}</span> : null}
                <span> {t(actionLabelKey(assessment))}</span>
              </li>
            );
          })}
        </ul>
      ) : null}

      {!status.accessRevoked && nonCurrent.length === 0 && !hasUnsyncedChanges && assessments.length > 0 ? (
        <output data-testid="clinical-freshness-all-current" data-usable-as-current="true">
          {t("offline.allCurrent")}
        </output>
      ) : null}
    </div>
  );
}

export function ClinicalFreshnessBanner({
  client,
  watched,
  hasUnsyncedChanges = false,
  pollIntervalMs,
}: {
  client: RadPlanClient;
  watched: readonly WatchedRevisionReference[];
  hasUnsyncedChanges?: boolean;
  pollIntervalMs?: number;
}) {
  const status = useClinicalFreshness(client, watched, { pollIntervalMs });
  return <ClinicalFreshnessBannerView status={status} watched={watched} hasUnsyncedChanges={hasUnsyncedChanges} />;
}
