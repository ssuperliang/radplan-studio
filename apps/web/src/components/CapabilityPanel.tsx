import { useCallback, useEffect, useState } from "react";
import {
  createRadPlanClient,
  RadPlanApiError,
  toProblemError,
  type CapabilityAvailability,
  type CapabilityBlocker,
  type CapabilityOverview,
} from "@radplan/contracts-client";
import { useLocalization } from "../app/localization";
import { DiagnosticNotice } from "./DiagnosticNotice";

interface CapabilityPanelProps {
  serverUrl?: string;
  fetch?: typeof globalThis.fetch;
}

/** Read-only capability projection. Optional workflows fail closed on any load/parse failure. */
export function CapabilityPanel({ serverUrl = "", fetch }: CapabilityPanelProps) {
  const { t } = useLocalization();
  const [attempt, setAttempt] = useState(0);
  const [state, setState] = useState<
    { kind: "loading" } | { kind: "ready"; overview: CapabilityOverview } | { kind: "error"; traceId?: string }
  >({ kind: "loading" });

  const load = useCallback(
    async (signal: AbortSignal) => {
      setState({ kind: "loading" });
      try {
        const client = createRadPlanClient({ baseUrl: serverUrl, fetch });
        const response = await client.GET("/api/v1/capabilities", { signal });
        if (response.data) {
          setState({ kind: "ready", overview: response.data });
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
    [fetch, serverUrl],
  );

  useEffect(() => {
    const controller = new AbortController();
    void load(controller.signal);
    return () => controller.abort();
  }, [attempt, load]);

  if (state.kind === "loading") return <p role="status">{t("capability.loading")}</p>;
  if (state.kind === "error") {
    return (
      <DiagnosticNotice
        title={t("capability.errorTitle")}
        consequence={t("capability.errorConsequence")}
        action={t("capability.errorAction")}
        traceId={state.traceId}
        onRetry={() => setAttempt((value) => value + 1)}
        retryLabel={t("common.retry")}
      />
    );
  }

  return (
    <div className="capability-panel">
      <p>
        {state.overview.siteName} · {state.overview.region}
      </p>
      <ul aria-label={t("workspace.capabilities")}>
        {state.overview.capabilities.map((capability: CapabilityAvailability) => (
          <li key={capability.key} className={capability.enabled ? "enabled" : "blocked"}>
            <code>{capability.key}</code>
            <span>
              {capability.enabled ? `✓ ${t("capability.enabled")}` : `⊘ ${t("capability.blocked")}`}
            </span>
            {!capability.enabled && capability.blockers.length > 0 ? (
              <details>
                <summary>{capability.blockers.map((blocker: CapabilityBlocker) => blocker.code).join(", ")}</summary>
                <ul>
                  {capability.blockers.map((blocker: CapabilityBlocker) => (
                    <li key={`${capability.key}-${blocker.code}`}>{blocker.message}</li>
                  ))}
                </ul>
              </details>
            ) : null}
          </li>
        ))}
      </ul>
    </div>
  );
}
