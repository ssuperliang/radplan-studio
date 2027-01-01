import { useState, type FormEvent } from "react";
import { Link } from "react-router-dom";
import {
  RadPlanApiError,
  toProblemError,
  type RadPlanClient,
  type components,
} from "@radplan/contracts-client";
import { useLocalization, type MessageKey } from "../app/localization";
import { objectPath, openActionKeyForKind, revisionPath } from "../app/object-routes";
import { ClinicalSessionGate } from "../auth/ClinicalSessionGate";
import { DiagnosticNotice } from "./DiagnosticNotice";

type ExplorerSearchResult = components["schemas"]["ExplorerSearchResult"];
type ExplorerSeries = components["schemas"]["ExplorerSeries"];
type ExplorerObject = components["schemas"]["ExplorerObject"];
type ExplorerIdentifier = components["schemas"]["ExplorerIdentifier"];

interface SearchFilters {
  query: string;
  identifier: string;
  modality: string;
  studyFrom: string;
  studyTo: string;
  roi: string;
  plan: string;
  approval: string;
  source: string;
}

const EMPTY_FILTERS: SearchFilters = {
  query: "",
  identifier: "",
  modality: "",
  studyFrom: "",
  studyTo: "",
  roi: "",
  plan: "",
  approval: "",
  source: "",
};

const REASON_KEYS: Record<string, MessageKey> = {
  query: "search.reason.query",
  identifier: "search.reason.identifier",
  modality: "search.reason.modality",
  studyDate: "search.reason.studyDate",
  roi: "search.reason.roi",
  plan: "search.reason.plan",
  approval: "search.reason.approval",
  source: "search.reason.source",
};

interface PatientSearchPanelProps {
  serverUrl?: string;
  /** Bearer token; falls back to the shared AccessTokenProvider token. */
  accessToken?: string;
  fetch?: typeof globalThis.fetch;
}

/**
 * Explorer search and filters (F2.4 T2.4.4). Sends the server-side search criteria (identity,
 * modality, study date range, ROI/structure set, plan, approval state, source) and renders each
 * matching patient with full identity (identifiers, birth date, internal ID) so similarly named
 * people stay distinguishable. Read-only; no clinical data is mutated.
 */
export function PatientSearchPanel({ serverUrl = "", accessToken, fetch }: PatientSearchPanelProps) {
  return (
    <ClinicalSessionGate
      serverUrl={serverUrl}
      accessToken={accessToken}
      fetch={fetch}
      permissions={["patient.read"]}
      signInTestId="search-sign-in-required"
    >
      {(client) => <SearchView client={client} />}
    </ClinicalSessionGate>
  );
}

function trimmed(value: string): string | undefined {
  const result = value.trim();
  return result.length > 0 ? result : undefined;
}

function SearchView({ client }: { client: RadPlanClient }) {
  const { t } = useLocalization();
  const [filters, setFilters] = useState<SearchFilters>({ ...EMPTY_FILTERS });
  const [results, setResults] = useState<ExplorerSearchResult[] | null>(null);
  const [error, setError] = useState<{ traceId?: string; detail?: string } | null>(null);
  const [loading, setLoading] = useState(false);

  const hasFilters = Object.values(filters).some((value) => value.trim().length > 0);
  const update = (field: keyof SearchFilters, value: string) =>
    setFilters((previous) => ({ ...previous, [field]: value }));

  const runSearch = async (criteria: SearchFilters) => {
    setLoading(true);
    setError(null);
    try {
      const response = await client.GET("/api/v1/explorer/search", {
        params: {
          query: {
            query: trimmed(criteria.query),
            identifier: trimmed(criteria.identifier),
            modality: trimmed(criteria.modality),
            studyFrom: trimmed(criteria.studyFrom),
            studyTo: trimmed(criteria.studyTo),
            roi: trimmed(criteria.roi),
            plan: trimmed(criteria.plan),
            approval: trimmed(criteria.approval),
            source: trimmed(criteria.source),
          },
        },
      });
      if (response.data) {
        setResults(response.data.results as ExplorerSearchResult[]);
        return;
      }
      const problem = toProblemError(response.response, response.error).problem;
      setResults(null);
      setError({ traceId: problem.traceId, detail: problem.detail });
    } catch (caught) {
      if (caught instanceof RadPlanApiError) {
        setResults(null);
        setError({ traceId: caught.problem.traceId, detail: caught.problem.detail });
      } else {
        setResults(null);
        setError({ traceId: undefined, detail: undefined });
      }
    } finally {
      setLoading(false);
    }
  };

  const submit = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!hasFilters || loading) return;
    void runSearch(filters);
  };

  const reset = () => {
    setFilters({ ...EMPTY_FILTERS });
    setResults(null);
    setError(null);
  };

  return (
    <div className="patient-search" data-testid="patient-search">
      <p>{t("search.hint")}</p>
      <form aria-label={t("search.heading")} onSubmit={submit} data-testid="patient-search-form">
        <label>
          {t("search.query")}{" "}
          <input type="text" value={filters.query} onChange={(event) => update("query", event.target.value)} />
        </label>
        <label>
          {t("search.identifier")}{" "}
          <input
            type="text"
            value={filters.identifier}
            onChange={(event) => update("identifier", event.target.value)}
          />
        </label>
        <label>
          {t("search.modality")}{" "}
          <input
            type="text"
            value={filters.modality}
            onChange={(event) => update("modality", event.target.value)}
          />
        </label>
        <label>
          {t("search.studyFrom")}{" "}
          <input
            type="date"
            value={filters.studyFrom}
            onChange={(event) => update("studyFrom", event.target.value)}
          />
        </label>
        <label>
          {t("search.studyTo")}{" "}
          <input
            type="date"
            value={filters.studyTo}
            onChange={(event) => update("studyTo", event.target.value)}
          />
        </label>
        <label>
          {t("search.roi")}{" "}
          <input type="text" value={filters.roi} onChange={(event) => update("roi", event.target.value)} />
        </label>
        <label>
          {t("search.plan")}{" "}
          <input type="text" value={filters.plan} onChange={(event) => update("plan", event.target.value)} />
        </label>
        <label>
          {t("search.approval")}{" "}
          <select value={filters.approval} onChange={(event) => update("approval", event.target.value)}>
            <option value="">{t("search.approvalAny")}</option>
            <option value="draft">{t("search.approvalDraft")}</option>
            <option value="in_review">{t("search.approvalInReview")}</option>
            <option value="approved">{t("search.approvalApproved")}</option>
            <option value="none">{t("search.approvalNone")}</option>
          </select>
        </label>
        <label>
          {t("search.source")}{" "}
          <select value={filters.source} onChange={(event) => update("source", event.target.value)}>
            <option value="">{t("search.sourceAny")}</option>
            <option value="folder">{t("search.sourceFolder")}</option>
            <option value="dimse">{t("search.sourceDimse")}</option>
            <option value="dicomweb">{t("search.sourceDicomWeb")}</option>
            <option value="custom-api">{t("search.sourceCustomApi")}</option>
            <option value="unknown">{t("search.sourceUnknown")}</option>
          </select>
        </label>
        <button type="submit" disabled={!hasFilters || loading}>
          {loading ? t("search.searching") : t("search.submit")}
        </button>
        <button type="button" onClick={reset}>
          {t("search.reset")}
        </button>
      </form>

      {error ? (
        <DiagnosticNotice
          title={t("search.errorTitle")}
          consequence={t("search.errorConsequence")}
          action={error.detail ?? t("search.errorAction")}
          traceId={error.traceId}
          onRetry={() => void runSearch(filters)}
          retryLabel={t("common.retry")}
        />
      ) : null}

      {results !== null ? (
        <section aria-label={t("search.resultsLabel")} data-testid="search-results">
          <h3>
            {t("search.resultCount")}: {results.length}
          </h3>
          {results.length === 0 ? (
            <p>{t("search.noResults")}</p>
          ) : (
            <ul>
              {results.map((result: ExplorerSearchResult) => (
                <li key={result.patient.patientId} data-testid={`search-result-${result.patient.patientId}`}>
                  <article>
                    <h4>
                      {result.patient.displayName ?? result.patient.displayLabel ?? t("explorer.unidentifiedPatient")}
                    </h4>
                    {result.patient.birthDate || result.patient.sex ? (
                      <p>{[result.patient.birthDate, result.patient.sex].filter(Boolean).join(" · ")}</p>
                    ) : null}
                    <p>
                      {t("explorer.identifiers")}:{" "}
                      {result.patient.identifiers.length > 0
                        ? result.patient.identifiers
                            .map((identifier: ExplorerIdentifier) =>
                              identifier.issuer
                                ? `${identifier.issuer} / ${identifier.identifier}`
                                : identifier.identifier,
                            )
                            .join(" · ")
                        : t("explorer.noIdentifier")}
                    </p>
                    <p>
                      <code>{result.patient.patientId}</code>
                    </p>
                    <p>
                      {t("search.reasons")}:{" "}
                      {result.matchReasons
                        .map((reason: string) => {
                          const key = REASON_KEYS[reason];
                          return key ? t(key) : reason;
                        })
                        .join(", ")}
                    </p>
                    <p>
                      <Link to={`/patients?patient=${encodeURIComponent(result.patient.patientId)}`}>
                        {t("search.openExplorer")}
                      </Link>
                    </p>

                    {result.matchedSeries.length > 0 ? (
                      <section>
                        <h5>{t("search.matchedSeries")}</h5>
                        <ul>
                          {result.matchedSeries.map((series: ExplorerSeries) => (
                            <li key={series.seriesId}>
                              {series.modality} · <code>{series.seriesInstanceUid}</code> · {t("explorer.frame")}:{" "}
                              {series.frameOfReferenceUid ?? t("multiview.frameUnknown")}
                            </li>
                          ))}
                        </ul>
                      </section>
                    ) : null}

                    {result.matchedObjects.length > 0 ? (
                      <section>
                        <h5>{t("search.matchedObjects")}</h5>
                        <ul>
                          {result.matchedObjects.map((object: ExplorerObject) => (
                            <li key={object.objectId} data-testid={`search-object-${object.objectId}`}>
                              {object.logicalName ?? object.kind} · {object.kind} · {t("explorer.approval")}:{" "}
                              {object.approvalState} · {t("object.source")}: {object.sourceKind} ·{" "}
                              {t("explorer.revision")}:{" "}
                              {object.latestRevisionNo !== null
                                ? `v${object.latestRevisionNo}`
                                : t("explorer.noRevision")}{" "}
                              ·{" "}
                              {object.latestRevisionId ? (
                                <Link
                                  to={revisionPath(
                                    result.patient.patientId,
                                    object.objectId,
                                    object.latestRevisionId,
                                  )}
                                >
                                  {t(openActionKeyForKind(object.kind))}
                                </Link>
                              ) : (
                                <Link
                                  to={objectPath(result.patient.patientId, object.objectId)}
                                >
                                  {t(openActionKeyForKind(object.kind))}
                                </Link>
                              )}
                            </li>
                          ))}
                        </ul>
                      </section>
                    ) : null}
                  </article>
                </li>
              ))}
            </ul>
          )}
        </section>
      ) : null}
    </div>
  );
}
