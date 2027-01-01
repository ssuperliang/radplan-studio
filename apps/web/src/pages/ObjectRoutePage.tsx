import { useEffect, useRef, useState } from "react";
import { Link, useParams } from "react-router-dom";
import {
  RadPlanApiError,
  toProblemError,
  type RadPlanClient,
  type components,
} from "@radplan/contracts-client";
import { useLocalization } from "../app/localization";
import {
  displayForObjectKind,
  displayLabelKey,
  revisionPath,
} from "../app/object-routes";
import { ClinicalSessionGate } from "../auth/ClinicalSessionGate";
import { DiagnosticNotice } from "../components/DiagnosticNotice";
import { useWorkspaceNavigation } from "../workspace/WorkspaceNavigationContext";
import { useConnection } from "../connection/ConnectionContext";

type ExplorerObjectView = components["schemas"]["ExplorerObjectView"];
type ExplorerProvenance = components["schemas"]["ExplorerProvenanceEntry"];
type ExplorerRelation = components["schemas"]["ExplorerRelation"];
type ExplorerWarning = components["schemas"]["ExplorerWarning"];
type ExplorerIdentifier = components["schemas"]["ExplorerIdentifier"];

interface ObjectRouteViewProps {
  serverUrl?: string;
  /** Bearer token; falls back to the shared AccessTokenProvider token. */
  accessToken?: string;
  fetch?: typeof globalThis.fetch;
}

/** Routed entry for object/revision deep links (F2.4 T2.4.2). */
export function ObjectRoutePage() {
  const { profile } = useConnection();
  const serverUrl = profile?.serverUrl ?? import.meta.env.VITE_RADPLAN_SERVER_URL ?? "";
  return <ObjectRouteView serverUrl={serverUrl} />;
}

/**
 * Object-centric deep-link view (F2.4 T2.4.2). Resolves the patient-scoped object and, when the
 * route pins one, the exact immutable revision. Both `patient.read` and `plan.read` are enforced
 * from the server-issued session; a mismatched, stale or unknown link surfaces the server's
 * diagnostic instead of silently retargeting another object or revision.
 */
export function ObjectRouteView({ serverUrl = "", accessToken, fetch }: ObjectRouteViewProps) {
  return (
    <ClinicalSessionGate
      serverUrl={serverUrl}
      accessToken={accessToken}
      fetch={fetch}
      permissions={["patient.read", "plan.read"]}
      signInTestId="object-sign-in-required"
      loadingLabelKey="object.loading"
    >
      {(client) => <ObjectParamsResolver client={client} />}
    </ClinicalSessionGate>
  );
}

function ObjectParamsResolver({ client }: { client: RadPlanClient }) {
  const { patientId = "", objectId = "", revisionId } = useParams<{
    patientId: string;
    objectId: string;
    revisionId?: string;
  }>();
  return <ObjectResolution client={client} patientId={patientId} objectId={objectId} revisionId={revisionId} />;
}

function ObjectResolution({
  client,
  patientId,
  objectId,
  revisionId,
}: {
  client: RadPlanClient;
  patientId: string;
  objectId: string;
  revisionId?: string;
}) {
  const { t } = useLocalization();
  const { recordObjectNavigation } = useWorkspaceNavigation();
  const recordedRef = useRef<string | null>(null);
  const resolvedObjectId = objectId;
  const resolvedRevisionId = revisionId;
  const [view, setView] = useState<ExplorerObjectView | null>(null);
  const [error, setError] = useState<{ traceId?: string; detail?: string } | null>(null);
  const [attempt, setAttempt] = useState(0);

  // Deep links participate in the shared navigation history (F2.4 T2.4.5) without mutating state.
  useEffect(() => {
    if (!view) return;
    const key = `${patientId}|${view.object.objectId}|${view.revision?.revisionId ?? ""}`;
    if (recordedRef.current === key) return;
    recordedRef.current = key;
    recordObjectNavigation({
      patientId,
      objectId: view.object.objectId,
      revisionId: view.revision?.revisionId ?? null,
      routeKind: "object",
      label: view.object.logicalName ?? view.object.objectId,
    });
  }, [patientId, recordObjectNavigation, view]);

  useEffect(() => {
    const controller = new AbortController();
    const load = async () => {
      setView(null);
      setError(null);
      try {
        const response = resolvedRevisionId
          ? await client.GET("/api/v1/explorer/patients/{patientId}/objects/{objectId}/revisions/{revisionId}", {
              params: { path: { patientId, objectId: resolvedObjectId, revisionId: resolvedRevisionId } },
              signal: controller.signal,
            })
          : await client.GET("/api/v1/explorer/patients/{patientId}/objects/{objectId}", {
              params: { path: { patientId, objectId: resolvedObjectId } },
              signal: controller.signal,
            });
        if (response.data) {
          setView(response.data as ExplorerObjectView);
          return;
        }
        const problem = toProblemError(response.response, response.error).problem;
        setError({ traceId: problem.traceId, detail: problem.detail });
      } catch (caught) {
        if (controller.signal.aborted) return;
        setError({ traceId: caught instanceof RadPlanApiError ? caught.problem.traceId : undefined });
      }
    };
    void load();
    return () => controller.abort();
  }, [attempt, client, patientId, resolvedObjectId, resolvedRevisionId]);

  if (error) {
    return (
      <div className="page-stack">
        <DiagnosticNotice
          title={t("object.errorTitle")}
          consequence={t("object.errorConsequence")}
          action={error.detail ?? t("object.errorAction")}
          traceId={error.traceId}
          onRetry={() => setAttempt((value) => value + 1)}
          retryLabel={t("common.retry")}
        />
        <p>
          <Link to={`/patients?patient=${encodeURIComponent(patientId)}`}>{t("object.backToExplorer")}</Link>
        </p>
      </div>
    );
  }
  if (view === null) {
    return <p role="status">{t("object.loading")}</p>;
  }

  const display = displayForObjectKind(view.object.kind);
  const revision = view.revision;
  return (
    <div className="page-stack object-route" data-testid="object-route" data-display={display}>
      <nav>
        <Link to={`/patients?patient=${encodeURIComponent(view.patient.patientId)}`}>{t("object.backToExplorer")}</Link>
      </nav>

      <section className="page-heading">
        <p className="eyebrow">
          {t("object.heading")} · {view.object.kind}
        </p>
        <h1>{view.object.logicalName ?? view.object.kind}</h1>
        <p>
          {t("object.objectId")}: <code>{view.object.objectId}</code>
        </p>
        <p>
          <span className="badge">
            {t("explorer.approval")}: {view.object.approvalState}
          </span>{" "}
          <span className="badge">
            {t("object.latestRevision")}:{" "}
            {view.object.latestRevisionNo !== null ? `v${view.object.latestRevisionNo}` : t("explorer.noRevision")}
          </span>{" "}
          <span className="badge">
            {t("object.source")}: {view.object.sourceKind}
          </span>
          {view.object.frameOfReferenceUid ? (
            <>
              {" "}
              <span className="badge">
                {t("object.frame")}: <code>{view.object.frameOfReferenceUid}</code>
              </span>
            </>
          ) : null}
        </p>
      </section>

      <section className="content-card" aria-label={t("object.patient")} data-testid="object-patient">
        <h2>{t("object.patient")}</h2>
        <p>
          <strong>{view.patient.displayName ?? view.patient.displayLabel ?? t("explorer.unidentifiedPatient")}</strong>
        </p>
        <p>
          {t("explorer.identifiers")}:{" "}
          {view.patient.identifiers.length > 0
            ? view.patient.identifiers
                .map((identifier: ExplorerIdentifier) =>
                  identifier.issuer ? `${identifier.issuer} / ${identifier.identifier}` : identifier.identifier,
                )
                .join(" · ")
            : t("explorer.noIdentifier")}
        </p>
        {view.patient.birthDate || view.patient.sex ? (
          <p>{[view.patient.birthDate, view.patient.sex].filter(Boolean).join(" · ")}</p>
        ) : null}
        <p>
          <code>{view.patient.patientId}</code>
        </p>
      </section>

      <section
        className="content-card"
        aria-label={t("object.revisionHeading")}
        data-testid="object-revision"
        data-revision-id={revision?.revisionId ?? ""}
      >
        <h2>{t("object.revisionHeading")}</h2>
        {revision ? (
          <>
            <p>
              <strong>
                {t("object.viewingRevision")} v{revision.revisionNo}
              </strong>{" "}
              <span className="badge">
                {t("object.status")}: {revision.status}
              </span>
            </p>
            <p>
              {t("object.revisionId")}: <code>{revision.revisionId}</code>
            </p>
            <p>
              {t("object.contentHash")}: <code>{revision.contentHash}</code>
            </p>
            <p>
              {t("object.provenanceHash")}: <code>{revision.provenanceManifestHash}</code>
            </p>
            <p>
              {t("object.createdAt")}: <time dateTime={revision.createdAt}>{revision.createdAt}</time>
            </p>
            <p>{view.resolvedFrom === "exact" ? t("object.resolvedExact") : t("object.resolvedLatest")}</p>
            {view.isHistorical && view.object.latestRevisionId ? (
              <p role="note" data-testid="historical-notice">
                {t("object.historicalNotice")}{" "}
                <Link
                  to={revisionPath(view.patient.patientId, view.object.objectId, view.object.latestRevisionId)}
                >
                  {t("object.openLatest")}
                </Link>
              </p>
            ) : null}
            <h3>{t("object.provenance")}</h3>
            {revision.provenance.length === 0 ? (
              <p>{t("object.noProvenance")}</p>
            ) : (
              <ul data-testid="object-provenance">
                {revision.provenance.map((entry: ExplorerProvenance) => (
                  <li key={entry.provenanceId}>
                    <strong>{entry.entryType}</strong>
                    {entry.externalReference ? ` · ${entry.externalReference}` : ""}
                    {entry.referencedRevisionId ? ` · ${entry.referencedRevisionId}` : ""}
                    {entry.artifactSha256 ? ` · ${entry.artifactSha256}` : ""}
                    {entry.detail ? ` · ${entry.detail}` : ""}
                  </li>
                ))}
              </ul>
            )}
          </>
        ) : (
          <div role="note" data-testid="no-revision-notice">
            <strong>{t("object.noRevisionTitle")}</strong>
            <p>{t("object.noRevisionBody")}</p>
          </div>
        )}
      </section>

      <section
        className="content-card"
        aria-label={t("object.displayHeading")}
        data-testid="display-surface"
        data-display={display}
        data-revision-id={revision?.revisionId ?? ""}
      >
        <h2>{t(displayLabelKey(display))}</h2>
        <p>{revision ? t("object.display.body") : t("object.display.noRevision")}</p>
        {revision ? (
          <p>
            {t("object.viewingRevision")} v{revision.revisionNo} · <code>{revision.revisionId}</code>
          </p>
        ) : null}
      </section>

      <section className="content-card" aria-label={t("object.relations")} data-testid="object-relations">
        <h2>{t("object.relations")}</h2>
        {view.relations.length === 0 ? (
          <p>{t("object.noRelations")}</p>
        ) : (
          <ul>
            {view.relations.map((relation: ExplorerRelation) => (
              <li key={relation.referenceId}>
                {relation.sourceObjectId === view.object.objectId
                  ? `${relation.relationType} → ${relation.targetObjectId}`
                  : `${relation.relationType} ← ${relation.sourceObjectId}`}{" "}
                · {relation.validationState}
              </li>
            ))}
          </ul>
        )}
      </section>

      <section className="content-card" aria-label={t("object.warnings")} data-testid="object-warnings">
        <h2>{t("object.warnings")}</h2>
        {view.object.warnings.length === 0 ? (
          <p>{t("object.noWarnings")}</p>
        ) : (
          <ul>
            {view.object.warnings.map((warning: ExplorerWarning) => (
              <li key={warning.code} data-severity={warning.severity}>
                <strong>{warning.code}</strong>: {warning.message}
              </li>
            ))}
          </ul>
        )}
      </section>
    </div>
  );
}
