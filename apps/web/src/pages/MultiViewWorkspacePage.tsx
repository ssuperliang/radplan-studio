import { useEffect, useState } from "react";
import { Link, useParams } from "react-router-dom";
import {
  RadPlanApiError,
  toProblemError,
  type RadPlanClient,
  type components,
} from "@radplan/contracts-client";
import { useLocalization } from "../app/localization";
import { ClinicalSessionGate } from "../auth/ClinicalSessionGate";
import { DiagnosticNotice } from "../components/DiagnosticNotice";
import { MultiViewWorkspace } from "../components/MultiViewWorkspace";
import { useConnection } from "../connection/ConnectionContext";

type PatientExplorerView = components["schemas"]["PatientExplorerView"];

interface MultiViewWorkspaceViewProps {
  serverUrl?: string;
  /** Bearer token; falls back to the shared AccessTokenProvider token. */
  accessToken?: string;
  fetch?: typeof globalThis.fetch;
}

/** Routed multi-view workspace (F2.4 T2.4.3) seeded by the patient explorer projection. */
export function MultiViewWorkspacePage() {
  const { profile } = useConnection();
  const serverUrl = profile?.serverUrl ?? import.meta.env.VITE_RADPLAN_SERVER_URL ?? "";
  return <MultiViewWorkspaceView serverUrl={serverUrl} />;
}

export function MultiViewWorkspaceView({ serverUrl = "", accessToken, fetch }: MultiViewWorkspaceViewProps) {
  const { t } = useLocalization();
  const { patientId = "" } = useParams<{ patientId: string }>();
  return (
    <ClinicalSessionGate
      serverUrl={serverUrl}
      accessToken={accessToken}
      fetch={fetch}
      permissions={["patient.read", "plan.read"]}
      signInTestId="multiview-sign-in-required"
      loadingLabelKey="object.loading"
    >
      {(client) => (
        <div className="page-stack">
          <section className="page-heading">
            <p className="eyebrow">TPS-FR-014/015/095</p>
            <h1>{t("multiview.title")}</h1>
            <p>{t("multiview.subtitle")}</p>
            <p>
              <Link to={`/patients?patient=${encodeURIComponent(patientId)}`}>{t("object.backToExplorer")}</Link>
            </p>
          </section>
          {patientId ? (
            <WorkspaceLoader client={client} patientId={patientId} />
          ) : (
            <p>{t("multiview.missingPatient")}</p>
          )}
        </div>
      )}
    </ClinicalSessionGate>
  );
}

function WorkspaceLoader({ client, patientId }: { client: RadPlanClient; patientId: string }) {
  const { t } = useLocalization();
  const [view, setView] = useState<PatientExplorerView | null>(null);
  const [error, setError] = useState<{ traceId?: string; detail?: string } | null>(null);
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    const load = async () => {
      setView(null);
      setError(null);
      try {
        const response = await client.GET("/api/v1/explorer/patients/{patientId}", {
          params: { path: { patientId } },
          signal: controller.signal,
        });
        if (response.data) {
          setView(response.data as PatientExplorerView);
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
  }, [attempt, client, patientId]);

  if (error) {
    return (
      <DiagnosticNotice
        title={t("multiview.errorTitle")}
        consequence={t("multiview.errorConsequence")}
        action={error.detail ?? t("multiview.errorAction")}
        traceId={error.traceId}
        onRetry={() => setAttempt((value) => value + 1)}
        retryLabel={t("common.retry")}
      />
    );
  }
  if (view === null) {
    return <p role="status">{t("multiview.loading")}</p>;
  }
  return <MultiViewWorkspace view={view} />;
}
