import { useCallback, useEffect, useMemo, useState } from "react";
import { Link } from "react-router-dom";
import {
  createRadPlanClient,
  RadPlanApiError,
  toProblemError,
  type RadPlanClient,
  type components,
} from "@radplan/contracts-client";
import { useLocalization } from "../app/localization";
import { useAccessToken } from "../auth/AccessTokenContext";
import { PermissionProvider, RequirePermission } from "../auth/PermissionContext";
import { DiagnosticNotice } from "./DiagnosticNotice";

type SessionInfo = components["schemas"]["SessionInfo"];
type ExplorerPatient = components["schemas"]["ExplorerPatient"];
type PatientExplorerView = components["schemas"]["PatientExplorerView"];
type ExplorerIdentifier = components["schemas"]["ExplorerIdentifier"];
type ExplorerCourse = components["schemas"]["ExplorerCourse"];
type ExplorerSeries = components["schemas"]["ExplorerSeries"];
type ExplorerStudy = components["schemas"]["ExplorerStudy"];
type ExplorerObject = components["schemas"]["ExplorerObject"];
type ExplorerRelation = components["schemas"]["ExplorerRelation"];
type ExplorerWarning = components["schemas"]["ExplorerWarning"];

const PATIENT_READ = "patient.read";

interface PatientExplorerPanelProps {
  serverUrl?: string;
  /** Bearer token; falls back to the shared {@link AccessTokenProvider} token. */
  accessToken?: string;
  fetch?: typeof globalThis.fetch;
  /** Optional patient preselected when the explorer opens (T2.4.2 deep-link entry). */
  initialPatientId?: string;
}

type SessionState =
  | { kind: "anonymous" }
  | { kind: "loading" }
  | { kind: "ready"; session: SessionInfo }
  | { kind: "error"; traceId?: string };

/**
 * Patient/course explorer (F2.4 T2.4.1). Renders the server-side navigation projection: every
 * study, multiple series, RTSS, plans, dose, relation badges and actionable warnings, with
 * direct links to each object's revision. Similar patients stay distinguishable by identifier,
 * birth date and internal identifier. Fail-closed: no token ⇒ no request; server-issued
 * `patient.read` gates the whole panel.
 */
export function PatientExplorerPanel({
  serverUrl = "",
  accessToken,
  fetch,
  initialPatientId,
}: PatientExplorerPanelProps) {
  const { t } = useLocalization();
  const contextToken = useAccessToken();
  const token = (accessToken ?? contextToken)?.trim() ?? "";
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
        setState({ kind: "error", traceId: toProblemError(response.response, response.error).problem.traceId });
      } catch (error) {
        if (controller.signal.aborted) return;
        setState({ kind: "error", traceId: error instanceof RadPlanApiError ? error.problem.traceId : undefined });
      }
    };

    void load();
    return () => controller.abort();
  }, [attempt, client, token]);

  if (state.kind === "anonymous") {
    return <p data-testid="explorer-sign-in-required">{t("explorer.signInRequired")}</p>;
  }
  if (state.kind === "loading") {
    return <p role="status">{t("explorer.loading")}</p>;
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
      <RequirePermission permission={PATIENT_READ}>
        <ExplorerBrowser client={client} initialPatientId={initialPatientId} />
      </RequirePermission>
    </PermissionProvider>
  );
}

function ExplorerBrowser({
  client,
  initialPatientId,
}: {
  client: RadPlanClient;
  initialPatientId?: string;
}) {
  const { t } = useLocalization();
  const [patients, setPatients] = useState<ExplorerPatient[] | null>(null);
  const [selectedId, setSelectedId] = useState<string | null>(initialPatientId ?? null);
  const [listError, setListError] = useState<{ traceId?: string } | null>(null);
  const [listAttempt, setListAttempt] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    const load = async () => {
      setListError(null);
      try {
        const response = await client.GET("/api/v1/explorer/patients", { signal: controller.signal });
        if (response.data) {
          setPatients(response.data);
          setSelectedId((current) => current ?? (initialPatientId || response.data![0]?.patientId) ?? null);
          return;
        }
        setListError({ traceId: toProblemError(response.response, response.error).problem.traceId });
      } catch (error) {
        if (controller.signal.aborted) return;
        setListError({ traceId: error instanceof RadPlanApiError ? error.problem.traceId : undefined });
      }
    };
    void load();
    return () => controller.abort();
  }, [client, initialPatientId, listAttempt]);

  if (listError) {
    return (
      <DiagnosticNotice
        title={t("explorer.listErrorTitle")}
        consequence={t("explorer.listErrorConsequence")}
        action={t("explorer.listErrorAction")}
        traceId={listError.traceId}
        onRetry={() => setListAttempt((value) => value + 1)}
        retryLabel={t("common.retry")}
      />
    );
  }
  if (patients === null) {
    return <p role="status">{t("explorer.loading")}</p>;
  }
  if (patients.length === 0) {
    return (
      <div className="explorer-empty">
        <h3>{t("explorer.noPatientsTitle")}</h3>
        <p>{t("explorer.noPatientsBody")}</p>
      </div>
    );
  }

  return (
    <div className="explorer-layout">
      <nav className="explorer-patients" aria-label={t("explorer.patientListLabel")}>
        <h3>{t("explorer.patientsHeading")}</h3>
        <ul>
          {patients.map((patient) => (
            <li key={patient.patientId}>
              <button
                type="button"
                aria-pressed={selectedId === patient.patientId}
                onClick={() => setSelectedId(patient.patientId)}
              >
                <strong>{patient.displayName ?? patient.displayLabel ?? t("explorer.unidentifiedPatient")}</strong>
                {patient.birthDate || patient.sex ? (
                  <span>
                    {[patient.birthDate, patient.sex].filter(Boolean).join(" · ")}
                  </span>
                ) : null}
                <span>
                  {patient.identifiers.length > 0
                    ? patient.identifiers
                        .map((identifier: ExplorerIdentifier) =>
                          identifier.issuer ? `${identifier.issuer} / ${identifier.identifier}` : identifier.identifier,
                        )
                        .join(", ")
                    : t("explorer.noIdentifier")}
                </span>
                <code>{patient.patientId}</code>
              </button>
            </li>
          ))}
        </ul>
      </nav>
      <section className="explorer-view" aria-label={t("explorer.patientViewLabel")}>
        {selectedId ? (
          <PatientExplorerViewPanel client={client} patientId={selectedId} />
        ) : (
          <p>{t("explorer.selectPatient")}</p>
        )}
      </section>
    </div>
  );
}

function PatientExplorerViewPanel({ client, patientId }: { client: RadPlanClient; patientId: string }) {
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
          setView(response.data);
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
        title={t("explorer.errorTitle")}
        consequence={t("explorer.errorConsequence")}
        action={error.detail ?? t("explorer.errorAction")}
        traceId={error.traceId}
        onRetry={() => setAttempt((value) => value + 1)}
        retryLabel={t("common.retry")}
      />
    );
  }
  if (view === null) {
    return <p role="status">{t("explorer.loading")}</p>;
  }

  const objectsById = new Map<string, ExplorerObject>(view.objects.map((item: ExplorerObject) => [item.objectId, item]));
  const relationsByTarget = new Map<string, ExplorerRelation[]>();
  const relationsBySource = new Map<string, ExplorerRelation[]>();
  for (const relation of view.relations) {
    relationsBySource.set(relation.sourceObjectId, [...(relationsBySource.get(relation.sourceObjectId) ?? []), relation]);
    relationsByTarget.set(relation.targetObjectId, [...(relationsByTarget.get(relation.targetObjectId) ?? []), relation]);
  }
  const unlinked = new Set(view.unfiledObjectIds);

  return (
    <div className="explorer-patient" data-testid="explorer-patient">
      <header className="explorer-patient-header">
        <h3>{view.patient.displayName ?? view.patient.displayLabel ?? t("explorer.unidentifiedPatient")}</h3>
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
          <p>
            {[view.patient.birthDate, view.patient.sex].filter(Boolean).join(" · ")}
          </p>
        ) : null}
        <p>
          {view.patient.status} · <code>{view.patient.patientId}</code>
        </p>
      </header>

      <section aria-label={t("explorer.coursesHeading")}>
        <h4>{t("explorer.coursesHeading")}</h4>
        {view.courses.length === 0 ? (
          <p>{t("explorer.noCourses")}</p>
        ) : (
          <ul>
            {view.courses.map((course: ExplorerCourse) => (
              <li key={course.courseId}>
                {course.label}
                {course.intent ? ` · ${course.intent}` : ""} · {course.status} · {course.objectCount}
              </li>
            ))}
          </ul>
        )}
      </section>

      <section aria-label={t("explorer.studiesHeading")}>
        <h4>{t("explorer.studiesHeading")}</h4>
        {view.studies.length === 0 ? (
          <p>{t("explorer.noStudies")}</p>
        ) : (
          view.studies.map((study: ExplorerStudy) => (
            <article key={study.studyId} className="explorer-study">
              <header>
                <strong>{study.description ?? t("explorer.study")}</strong>
                <span>
                  {study.studyDate ?? t("explorer.unknownDate")} · <code>{study.studyInstanceUid}</code>
                </span>
              </header>
              {study.series.length === 0 ? (
                <p>{t("explorer.noSeries")}</p>
              ) : (
                study.series.map((series: ExplorerSeries) => (
                  <section key={series.seriesId} className="explorer-series">
                    <h5>
                      {series.modality} · {series.seriesInstanceUid}
                      {series.frameOfReferenceUid ? ` · FoR ${series.frameOfReferenceUid}` : ""} ·{" "}
                      {t("explorer.instances")}: {series.instanceCount}
                    </h5>
                    {series.objectIds.length === 0 ? (
                      <p>{t("explorer.seriesNoObjects")}</p>
                    ) : (
                      <ul className="explorer-objects">
                        {series.objectIds.map((objectId: string) => {
                          const object = objectsById.get(objectId);
                          return object ? (
                            <li key={objectId}>
                              <ExplorerObjectCard
                                object={object}
                                patientId={view.patient.patientId}
                                objectsById={objectsById}
                                outgoing={relationsBySource.get(objectId) ?? []}
                                incoming={relationsByTarget.get(objectId) ?? []}
                              />
                            </li>
                          ) : null;
                        })}
                      </ul>
                    )}
                  </section>
                ))
              )}
            </article>
          ))
        )}
      </section>

      {view.unfiledObjectIds.length > 0 ? (
        <section aria-label={t("explorer.unfiledHeading")}>
          <h4>{t("explorer.unfiledHeading")}</h4>
          <ul className="explorer-objects">
            {view.unfiledObjectIds.map((objectId: string) => {
              const object = objectsById.get(objectId);
              return object && unlinked.has(objectId) ? (
                <li key={objectId}>
                  <ExplorerObjectCard
                    object={object}
                    patientId={view.patient.patientId}
                    objectsById={objectsById}
                    outgoing={relationsBySource.get(objectId) ?? []}
                    incoming={relationsByTarget.get(objectId) ?? []}
                  />
                </li>
              ) : null;
            })}
          </ul>
        </section>
      ) : null}
    </div>
  );
}

function ExplorerObjectCard({
  object,
  patientId,
  objectsById,
  outgoing,
  incoming,
}: {
  object: ExplorerObject;
  patientId: string;
  objectsById: Map<string, ExplorerObject>;
  outgoing: ExplorerRelation[];
  incoming: ExplorerRelation[];
}) {
  const { t } = useLocalization();
  const openPath = object.latestRevisionId
    ? `/patients/${patientId}/objects/${object.objectId}/revisions/${object.latestRevisionId}`
    : `/patients/${patientId}/objects/${object.objectId}`;
  const warnings: ExplorerWarning[] = object.warnings;
  return (
    <div className="explorer-object-card" data-testid={`explorer-object-${object.objectId}`}>
      <div className="explorer-object-title">
        <strong>{object.logicalName ?? object.kind}</strong>
        <span className="badge">{object.kind}</span>
      </div>
      <p>
        <span className="badge">{t("explorer.approval")}: {object.approvalState}</span>{" "}
        <span className="badge">
          {object.latestRevisionNo !== null
            ? `${t("explorer.revision")} v${object.latestRevisionNo}`
            : t("explorer.noRevision")}
        </span>{" "}
        <span className="badge">{t("explorer.source")}: {object.sourceKind}</span>
      </p>
      <p>
        {object.dicomUid ? <code>{object.dicomUid}</code> : null}
        {object.frameOfReferenceUid ? (
          <>
            {" "}
            · {t("explorer.frame")}: <code>{object.frameOfReferenceUid}</code>
          </>
        ) : null}
      </p>
      {outgoing.length + incoming.length > 0 ? (
        <ul className="explorer-relations" aria-label={t("explorer.relations")}>
          {outgoing.map((relation) => (
            <li key={relation.referenceId}>
              {relation.relationType} → {objectsById.get(relation.targetObjectId)?.kind ?? relation.targetObjectId} ·{" "}
              {relation.validationState}
            </li>
          ))}
          {incoming.map((relation) => (
            <li key={`in-${relation.referenceId}`}>
              {relation.relationType} ← {objectsById.get(relation.sourceObjectId)?.kind ?? relation.sourceObjectId} ·{" "}
              {relation.validationState}
            </li>
          ))}
        </ul>
      ) : null}
      {warnings.length > 0 ? (
        <ul className="explorer-warnings" aria-label={t("explorer.warnings")}>
          {warnings.map((warning) => (
            <li key={warning.code} data-severity={warning.severity}>
              <strong>{warning.code}</strong>: {warning.message}
            </li>
          ))}
        </ul>
      ) : null}
      {object.latestRevisionId ? (
        <Link to={openPath}>{t("explorer.openObject")}</Link>
      ) : (
        <span>{t("explorer.noRevisionToOpen")}</span>
      )}
    </div>
  );
}
