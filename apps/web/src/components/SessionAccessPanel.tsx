import { useCallback, useEffect, useState } from "react";
import {
  createRadPlanClient,
  RadPlanApiError,
  toProblemError,
  type SchemaStatus,
  type SessionInfo,
} from "@radplan/contracts-client";
import { PermissionProvider, RequirePermission } from "../auth/PermissionContext";
import { useLocalization } from "../app/localization";
import { DiagnosticNotice } from "./DiagnosticNotice";

interface SessionAccessPanelProps {
  serverUrl?: string;
  /** Bearer token obtained from the site identity provider; absent until interactive sign-in is wired. */
  accessToken?: string;
  fetch?: typeof globalThis.fetch;
}

type SessionState =
  | { kind: "anonymous" }
  | { kind: "loading" }
  | { kind: "ready"; session: SessionInfo }
  | { kind: "error"; traceId?: string };

type SchemaState =
  | { kind: "idle" }
  | { kind: "loading" }
  | { kind: "ready"; status: SchemaStatus }
  | { kind: "error"; traceId?: string };

/** Permission required by the API endpoint `GET /api/v1/system/schema`. */
const SCHEMA_PERMISSION = "system.schema.read";

/**
 * Loads the current session from the server and renders role-gated actions from the server-issued
 * permission list. Without a bearer token it stays in the sign-in-required state and issues no
 * requests (fail closed). The schema action calls the API endpoint that enforces the same
 * permission, so UI and API branch on the same server decision.
 */
export function SessionAccessPanel({ serverUrl = "", accessToken, fetch }: SessionAccessPanelProps) {
  const { t } = useLocalization();
  const token = accessToken?.trim() ?? "";
  const [attempt, setAttempt] = useState(0);
  const [state, setState] = useState<SessionState>({ kind: token ? "loading" : "anonymous" });
  const [schemaState, setSchemaState] = useState<SchemaState>({ kind: "idle" });

  const createClient = useCallback(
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
        const response = await createClient().GET("/api/v1/session", { signal: controller.signal });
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
  }, [attempt, createClient, token]);

  const checkSchema = useCallback(async () => {
    setSchemaState({ kind: "loading" });
    try {
      const response = await createClient().GET("/api/v1/system/schema");
      if (response.data) {
        setSchemaState({ kind: "ready", status: response.data });
        return;
      }

      const problem = toProblemError(response.response, response.error);
      setSchemaState({ kind: "error", traceId: problem.problem.traceId });
    } catch (error) {
      setSchemaState({
        kind: "error",
        traceId: error instanceof RadPlanApiError ? error.problem.traceId : undefined,
      });
    }
  }, [createClient]);

  if (state.kind === "anonymous") {
    return <p data-testid="session-sign-in-required">{t("session.signInRequired")}</p>;
  }

  if (state.kind === "loading") {
    return <p role="status">{t("session.loading")}</p>;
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

  const session = state.session;
  return (
    <PermissionProvider session={session}>
      <div className="session-panel">
        <p>
          {session.displayName} · {session.issuer} · <code>{session.subject}</code>
        </p>
        <p>
          {t("session.roles")}: {session.roles.length > 0 ? session.roles.join(", ") : t("common.notSelected")}
        </p>
        <p>
          {t("session.permissions")}:{" "}
          <code>{session.permissions.length > 0 ? session.permissions.join(", ") : t("common.notSelected")}</code>
        </p>
        <RequirePermission
          permission={SCHEMA_PERMISSION}
          fallback={
            <p data-testid="schema-permission-denied">
              {t("session.schemaUnavailable")} <code>{SCHEMA_PERMISSION}</code>
            </p>
          }
        >
          <button type="button" onClick={() => void checkSchema()}>
            {t("session.schemaAction")}
          </button>
          {schemaState.kind === "loading" ? <p role="status">{t("session.loading")}</p> : null}
          {schemaState.kind === "error" ? (
            <DiagnosticNotice
              title={t("session.schemaErrorTitle")}
              consequence={t("session.schemaErrorConsequence")}
              action={t("session.schemaErrorAction")}
              traceId={schemaState.traceId}
            />
          ) : null}
          {schemaState.kind === "ready" ? (
            <p data-testid="schema-status">
              {t("session.schemaVersion")}: {schemaState.status.currentVersion ?? "—"} ·{" "}
              {schemaState.status.compatible ? t("session.schemaCompatible") : t("session.schemaIncompatible")}
            </p>
          ) : null}
        </RequirePermission>
      </div>
    </PermissionProvider>
  );
}
