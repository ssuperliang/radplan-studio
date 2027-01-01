import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { toProblemError, type RadPlanClient } from "@radplan/contracts-client";
import {
  isRevisionFreshnessItem,
  type ClinicalModeInfo,
  type ConnectivityMode,
  type RevisionFreshnessItem,
  type WatchedRevisionReference,
} from "./offline-state";

export interface ClinicalFreshnessStatus {
  connectivity: ConnectivityMode;
  downtimeReadOnly: boolean;
  accessRevoked: boolean;
  checking: boolean;
  lastCheckedAt: string | null;
  mode: ClinicalModeInfo | null;
  /** Latest server freshness items by revisionId. Cleared immediately on access revocation. */
  itemsByRevisionId: Readonly<Record<string, RevisionFreshnessItem>>;
  traceId?: string;
  refresh: () => Promise<void>;
}

function initialConnectivity(): ConnectivityMode {
  if (typeof navigator !== "undefined" && navigator.onLine === false) return "offline";
  return "unknown";
}

function isStatus(response: Response, code: number): boolean {
  return response.status === code;
}

/**
 * Keeps workspace revision freshness and downtime mode verified against the server
 * (F2.5 T2.5.4, TPS-FR-188). Refreshes on mount, on browser online/offline transitions and on a
 * bounded poll interval. A 401/403 response flips `accessRevoked` and drops cached freshness
 * evidence so previously cached data can never be presented as verified current data.
 */
export function useClinicalFreshness(
  client: RadPlanClient,
  watched: readonly WatchedRevisionReference[],
  options?: { pollIntervalMs?: number },
): ClinicalFreshnessStatus {
  const [connectivity, setConnectivity] = useState<ConnectivityMode>(initialConnectivity);
  const [downtimeReadOnly, setDowntimeReadOnly] = useState(false);
  const [accessRevoked, setAccessRevoked] = useState(false);
  const [checking, setChecking] = useState(false);
  const [lastCheckedAt, setLastCheckedAt] = useState<string | null>(null);
  const [mode, setMode] = useState<ClinicalModeInfo | null>(null);
  const [itemsByRevisionId, setItemsByRevisionId] = useState<Readonly<Record<string, RevisionFreshnessItem>>>({});
  const [traceId, setTraceId] = useState<string | undefined>(undefined);

  const watchedKey = useMemo(() => JSON.stringify(watched), [watched]);
  const watchedRef = useRef(watched);
  watchedRef.current = watched;
  const inFlightRef = useRef(false);
  const requestSeqRef = useRef(0);
  const pollIntervalMs = options?.pollIntervalMs ?? 30_000;

  const refresh = useCallback(async () => {
    if (inFlightRef.current) return;
    if (typeof navigator !== "undefined" && navigator.onLine === false) {
      requestSeqRef.current += 1;
      setConnectivity("offline");
      return;
    }

    const seq = ++requestSeqRef.current;
    inFlightRef.current = true;
    setChecking(true);
    try {
      const items = watchedRef.current.map((entry) => ({
        itemId: entry.itemId,
        objectId: entry.objectId,
        revisionId: entry.revisionId,
        expectedRevisionToken: entry.expectedRevisionToken ?? null,
      }));

      const [modeResult, freshnessResult] = await Promise.all([
        client.GET("/api/v1/clinical/mode"),
        items.length > 0
          ? client.POST("/api/v1/clinical/revisions/freshness", { body: { items } })
          : Promise.resolve(null),
      ]);

      if (seq !== requestSeqRef.current) return;

      const responses = [modeResult.response, ...(freshnessResult ? [freshnessResult.response] : [])];
      if (responses.some((response) => isStatus(response, 401) || isStatus(response, 403))) {
        // Authorization revoked: discard cached freshness evidence immediately.
        setAccessRevoked(true);
        setItemsByRevisionId({});
        const denied = modeResult.error ?? freshnessResult?.error;
        setTraceId(denied ? toProblemError(modeResult.response, denied).problem.traceId : undefined);
        return;
      }

      if (modeResult.error || !modeResult.data) {
        const problem = toProblemError(modeResult.response, modeResult.error).problem;
        setTraceId(problem.traceId || undefined);
        setConnectivity((previous) => (previous === "offline" ? "offline" : "unknown"));
        return;
      }

      const nextMode = modeResult.data as ClinicalModeInfo;
      const nextDowntime = nextMode.mode === "downtime_read_only" || nextMode.readOnly;
      setMode(nextMode);
      setDowntimeReadOnly(nextDowntime);
      setAccessRevoked(false);

      if (freshnessResult?.data && Array.isArray(freshnessResult.data.items)) {
        const valid = freshnessResult.data.items.filter(isRevisionFreshnessItem);
        const nextMap: Record<string, RevisionFreshnessItem> = {};
        for (const item of valid) {
          nextMap[item.revisionId] = item;
        }
        setItemsByRevisionId(nextMap);
        setLastCheckedAt(freshnessResult.data.checkedAt);
      } else if (!freshnessResult) {
        setItemsByRevisionId({});
        setLastCheckedAt(nextMode.checkedAt);
      }

      if (freshnessResult && (isStatus(freshnessResult.response, 503) || (freshnessResult.response.status >= 500))) {
        setConnectivity("offline");
      } else {
        setConnectivity(nextDowntime ? "degraded_read_only" : "online");
      }
      setTraceId(undefined);
    } catch {
      // Network drop / DNS / aborted connection: treat as disconnected and never trust cache as current.
      if (seq !== requestSeqRef.current) return;
      setConnectivity((previous) => (previous === "degraded_read_only" ? "degraded_read_only" : "offline"));
    } finally {
      if (seq === requestSeqRef.current) {
        inFlightRef.current = false;
        setChecking(false);
      }
    }
  }, [client]);

  useEffect(() => {
    void refresh();
    const onOnline = () => void refresh();
    const onOffline = () => {
      requestSeqRef.current += 1;
      setConnectivity("offline");
    };
    window.addEventListener("online", onOnline);
    window.addEventListener("offline", onOffline);
    const timer = pollIntervalMs > 0 ? window.setInterval(() => void refresh(), pollIntervalMs) : null;
    return () => {
      window.removeEventListener("online", onOnline);
      window.removeEventListener("offline", onOffline);
      if (timer !== null) window.clearInterval(timer);
      inFlightRef.current = false;
      requestSeqRef.current += 1;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [client, watchedKey, pollIntervalMs, refresh]);

  return {
    connectivity,
    downtimeReadOnly,
    accessRevoked,
    checking,
    lastCheckedAt,
    mode,
    itemsByRevisionId,
    traceId,
    refresh,
  };
}
