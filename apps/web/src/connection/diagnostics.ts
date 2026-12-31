import { evaluateCompatibility, type ServiceVersion } from "@radplan/contracts-client";
import { APP_VERSION, EXPECTED_API_VERSION } from "../app/version";
import { normalizeProxyUrl, normalizeServerUrl, type ConnectionProfile } from "./connection-profile";

export type CheckStatus = "pass" | "fail" | "info";

export interface DiagnosticCheck {
  id: "address" | "proxy" | "network" | "tls" | "liveness" | "readiness" | "version" | "capabilities";
  label: string;
  status: CheckStatus;
  detail: string;
  remediation?: string;
  traceId?: string;
}

export interface ConnectionDiagnosis {
  ok: boolean;
  checks: DiagnosticCheck[];
  server?: { siteId: string; siteName: string; region: string; enabledCapabilities: number; blockedCapabilities: number };
}

const timeoutMs = 8000;

async function fetchJson(
  url: string,
  fetchImpl: typeof globalThis.fetch,
  signal: AbortSignal,
): Promise<{ response: Response; body: unknown }> {
  const response = await fetchImpl(url, { method: "GET", headers: { Accept: "application/json" }, signal });
  let body: unknown = undefined;
  try {
    body = await response.json();
  } catch {
    body = undefined;
  }
  return { response, body };
}

function traceIdOf(body: unknown): string | undefined {
  return typeof body === "object" && body !== null && "traceId" in body && typeof body.traceId === "string"
    ? body.traceId
    : undefined;
}

function failure(id: DiagnosticCheck["id"], label: string, detail: string, remediation: string, traceId?: string): DiagnosticCheck {
  return { id, label, status: "fail", detail, remediation, ...(traceId ? { traceId } : {}) };
}

/**
 * Produces ordered, actionable checks for a managed server. TLS is never bypassed: browser/OS trust
 * store validation stays enabled, and opaque fetch failures report the possible certificate/proxy causes.
 */
export async function diagnoseConnection(
  input: Pick<ConnectionProfile, "serverUrl" | "proxyUrl" | "mode">,
  fetchImpl: typeof globalThis.fetch = globalThis.fetch,
  clientVersion = APP_VERSION,
): Promise<ConnectionDiagnosis> {
  const checks: DiagnosticCheck[] = [];

  if (input.mode === "standalone") {
    checks.push(
      failure(
        "address",
        "Connection mode",
        "Standalone workspace is not installed by this connected-client package.",
        "Select Managed server. Standalone requires a separately installed and validated local service bundle.",
      ),
    );
    return { ok: false, checks };
  }

  const normalized = normalizeServerUrl(input.serverUrl);
  if (!normalized.ok) {
    checks.push(failure("address", "Server address", normalized.message, "Correct the server address and test again."));
    return { ok: false, checks };
  }
  checks.push({ id: "address", label: "Server address", status: "pass", detail: `Using ${normalized.url}.` });

  const proxy = normalizeProxyUrl(input.proxyUrl);
  if (!proxy.ok) {
    checks.push(failure("proxy", "Proxy configuration", proxy.message, "Correct the proxy address or leave it empty to use the OS proxy."));
    return { ok: false, checks };
  }
  checks.push({
    id: "proxy",
    label: "Proxy configuration",
    status: "info",
    detail: proxy.url
      ? `Explicit proxy profile: ${proxy.url}. Confirm the OS/app proxy allows this origin.`
      : "No explicit proxy configured; the browser or desktop host uses the OS trust store and proxy settings.",
  });

  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), timeoutMs);
  const origin = normalized.url;

  try {
    const live = await fetchJson(`${origin}/health/live`, fetchImpl, controller.signal);
    if (!live.response.ok) {
      checks.push(
        failure(
          "liveness",
          "Server liveness",
          `The server answered HTTP ${live.response.status}.`,
          "Confirm the address points to a RadPlan Studio server and that a reverse proxy does not block /health/live.",
          traceIdOf(live.body),
        ),
      );
      return { ok: false, checks };
    }
    if (typeof live.body !== "object" || live.body === null) {
      checks.push(failure("liveness", "Server liveness", "The liveness response was not valid JSON.", "Check that the address is the RadPlan Studio server, not a login or proxy page."));
      return { ok: false, checks };
    }
    checks.push({ id: "liveness", label: "Server liveness", status: "pass", detail: "Server responded." });

    const ready = await fetchJson(`${origin}/health/ready`, fetchImpl, controller.signal);
    if (!ready.response.ok) {
      checks.push(
        failure(
          "readiness",
          "Server readiness",
          ready.response.status === 503 ? "The server is running but not ready to accept work." : `Readiness check returned HTTP ${ready.response.status}.`,
          "Retry after the server finishes starting or maintenance. If it persists, contact the site administrator with the trace identifier.",
          traceIdOf(ready.body),
        ),
      );
      return { ok: false, checks };
    }
    checks.push({ id: "readiness", label: "Server readiness", status: "pass", detail: "Server is ready." });

    const versionResponse = await fetchJson(`${origin}/api/v1/version`, fetchImpl, controller.signal);
    const versionBody = versionResponse.body as Partial<ServiceVersion> | undefined;
    if (
      !versionResponse.response.ok ||
      !versionBody ||
      typeof versionBody.product !== "string" ||
      typeof versionBody.serverVersion !== "string" ||
      typeof versionBody.apiVersion !== "string" ||
      typeof versionBody.minimumClientVersion !== "string" ||
      typeof versionBody.minimumServerVersion !== "string"
    ) {
      checks.push(
        failure(
          "version",
          "Client/server compatibility",
          `The server version could not be read (HTTP ${versionResponse.response.status}).`,
          "Upgrade the server to a release that exposes /api/v1/version, or install a client matching this server. Do not bypass version checking.",
          traceIdOf(versionBody),
        ),
      );
      return { ok: false, checks };
    }
    const compatibility = evaluateCompatibility(clientVersion, versionBody as ServiceVersion, EXPECTED_API_VERSION);
    if (!compatibility.compatible) {
      checks.push(
        failure(
          "version",
          "Client/server compatibility",
          compatibility.message ?? "The client and server versions are incompatible.",
          compatibility.remediation ?? "Install a matching client/server release pair.",
        ),
      );
      return { ok: false, checks };
    }
    checks.push({
      id: "version",
      label: "Client/server compatibility",
      status: "pass",
      detail: `Client ${clientVersion} · server ${versionBody.serverVersion} · API ${versionBody.apiVersion}.`,
    });

    const capabilities = await fetchJson(`${origin}/api/v1/capabilities`, fetchImpl, controller.signal);
    const body = capabilities.body;
    if (
      !capabilities.response.ok ||
      typeof body !== "object" ||
      body === null ||
      !("siteId" in body) ||
      typeof body.siteId !== "string" ||
      !("siteName" in body) ||
      typeof body.siteName !== "string" ||
      !("region" in body) ||
      typeof body.region !== "string" ||
      !("capabilities" in body) ||
      !Array.isArray(body.capabilities)
    ) {
      checks.push(
        failure(
          "capabilities",
          "Site capabilities",
          `Site capabilities could not be read (HTTP ${capabilities.response.status}).`,
          "Confirm the server version supports /api/v1/capabilities and that your account may read it.",
          traceIdOf(body),
        ),
      );
      return { ok: false, checks };
    }

    const itemList = body.capabilities as Array<{ enabled?: unknown }>;
    const enabled = itemList.filter((item) => item.enabled === true).length;
    const blocked = itemList.length - enabled;
    checks.push({
      id: "capabilities",
      label: "Site capabilities",
      status: "pass",
      detail: `${body.siteName} (${body.region}): ${enabled} enabled, ${blocked} blocked. Blocked workflows remain unavailable.`,
    });

    return {
      ok: true,
      checks,
      server: { siteId: body.siteId, siteName: body.siteName, region: body.region, enabledCapabilities: enabled, blockedCapabilities: blocked },
    };
  } catch (error) {
    const aborted = error instanceof DOMException && error.name === "AbortError";
    if (aborted) {
      checks.push(
        failure(
          "network",
          "Server connection",
          `No response within ${timeoutMs / 1000} seconds.`,
          "Check the network/VPN and server address, then retry. If the server is starting, retry shortly.",
        ),
      );
    } else {
      checks.push(
        failure(
          "tls",
          "Network and TLS validation",
          "The secure connection could not be established; the certificate or proxy may be untrusted.",
          "Ensure the server certificate is trusted by the OS trust store and matches the server name. Check enterprise proxy/firewall settings. Certificate validation is never bypassed here; contact your administrator with the server address and time of failure.",
        ),
      );
    }
    return { ok: false, checks };
  } finally {
    clearTimeout(timer);
  }
}
