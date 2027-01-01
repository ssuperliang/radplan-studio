import { useEffect, useMemo, useState, type ReactNode } from "react";
import {
  createRadPlanClient,
  RadPlanApiError,
  toProblemError,
  type RadPlanClient,
  type SessionInfo,
} from "@radplan/contracts-client";
import { useLocalization } from "../app/localization";
import { DiagnosticNotice } from "../components/DiagnosticNotice";
import { useAccessToken } from "./AccessTokenContext";
import { PermissionProvider, RequirePermission } from "./PermissionContext";

type SessionState =
  | { kind: "anonymous" }
  | { kind: "loading" }
  | { kind: "ready"; session: SessionInfo }
  | { kind: "error"; traceId?: string };

interface ClinicalSessionGateProps {
  serverUrl?: string;
  /** Bearer token; falls back to the shared {@link AccessTokenProvider} token. */
  accessToken?: string;
  fetch?: typeof globalThis.fetch;
  /** Permissions the clinical view requires; each is enforced from the server-issued session. */
  permissions: readonly string[];
  signInTestId?: string;
  loadingLabelKey?: "explorer.loading" | "object.loading";
  children: (client: RadPlanClient, session: SessionInfo) => ReactNode;
}

/**
 * Shared fail-closed gate for authenticated clinical views (F2.4 T2.4.2): without a bearer token
 * no request is issued; the session comes from `GET /api/v1/session` and every required
 * permission is checked against the server-issued grant before the view renders.
 */
export function ClinicalSessionGate({
  serverUrl = "",
  accessToken,
  fetch,
  permissions,
  signInTestId = "sign-in-required",
  loadingLabelKey = "explorer.loading",
  children,
}: ClinicalSessionGateProps) {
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
    return <p data-testid={signInTestId}>{t("explorer.signInRequired")}</p>;
  }
  if (state.kind === "loading") {
    return <p role="status">{t(loadingLabelKey)}</p>;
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

  let gated: ReactNode = children(client, state.session);
  for (let index = permissions.length - 1; index >= 0; index -= 1) {
    const permission = permissions[index]!;
    gated = <RequirePermission permission={permission}>{gated}</RequirePermission>;
  }

  return <PermissionProvider session={state.session}>{gated}</PermissionProvider>;
}
