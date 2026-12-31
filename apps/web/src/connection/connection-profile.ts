export type ConnectionMode = "managed" | "standalone";

export interface ConnectionProfile {
  schemaVersion: 1;
  id: string;
  name: string;
  mode: ConnectionMode;
  serverUrl: string;
  /** Optional HTTP proxy origin for environments that require an explicit proxy. Never contains credentials. */
  proxyUrl?: string;
}

export interface ProfileLoadResult {
  profile: ConnectionProfile | null;
  problem?: { code: "storage_unavailable" | "profile_corrupt"; message: string; action: string };
}

export const PROFILE_STORAGE_KEY = "radplan.connection.v1";

export function normalizeServerUrl(raw: string): { ok: true; url: string } | { ok: false; message: string } {
  const trimmed = raw.trim();
  if (!trimmed) return { ok: false, message: "Enter the managed server address, for example https://radplan.example.org." };
  let parsed: URL;
  try {
    parsed = new URL(trimmed);
  } catch {
    return { ok: false, message: "The server address is not a valid URL." };
  }
  if (parsed.protocol !== "https:" && parsed.protocol !== "http:") {
    return { ok: false, message: "Only http(s) server addresses are supported." };
  }
  if (parsed.username || parsed.password) {
    return { ok: false, message: "Do not include a username or password in the server address." };
  }
  if (parsed.search || parsed.hash) {
    return { ok: false, message: "The server address must not contain a query string or fragment." };
  }
  const loopback = ["localhost", "127.0.0.1", "[::1]"].includes(parsed.hostname);
  if (parsed.protocol === "http:" && !loopback) {
    return {
      ok: false,
      message: "Use HTTPS for a clinical server. Plain HTTP is accepted only for localhost development.",
    };
  }
  if (parsed.pathname !== "/" && parsed.pathname !== "") {
    return { ok: false, message: "Enter the server origin only; the API base path is added by the application." };
  }
  return { ok: true, url: parsed.origin };
}

export function normalizeProxyUrl(raw: string | undefined): { ok: true; url?: string } | { ok: false; message: string } {
  if (!raw || raw.trim() === "") return { ok: true };
  let parsed: URL;
  try {
    parsed = new URL(raw.trim());
  } catch {
    return { ok: false, message: "The proxy address is not a valid URL." };
  }
  if (!["http:", "https:", "socks5:"].includes(parsed.protocol)) {
    return { ok: false, message: "The proxy must use http://, https:// or socks5://." };
  }
  if (parsed.username || parsed.password) {
    return { ok: false, message: "Do not store proxy credentials in the connection profile; use the OS credential store." };
  }
  if (parsed.pathname !== "/" && parsed.pathname !== "") {
    return { ok: false, message: "The proxy address must be an origin without a path." };
  }
  return { ok: true, url: parsed.origin };
}

export function validateProfile(profile: ConnectionProfile): string[] {
  const problems: string[] = [];
  if (profile.schemaVersion !== 1) problems.push("Unsupported profile schema version.");
  if (!profile.name.trim()) problems.push("Profile name is required.");
  if (profile.mode === "standalone") {
    problems.push("Standalone mode requires a managed local service and is not available in this connected-client release.");
  }
  const server = normalizeServerUrl(profile.serverUrl);
  if (!server.ok) problems.push(server.message);
  const proxy = normalizeProxyUrl(profile.proxyUrl);
  if (!proxy.ok) problems.push(proxy.message);
  return problems;
}

export function createProfile(input: Omit<ConnectionProfile, "schemaVersion" | "id">): ConnectionProfile {
  return {
    schemaVersion: 1,
    id: crypto.randomUUID(),
    ...input,
    name: input.name.trim(),
    serverUrl: input.serverUrl.trim(),
    ...(input.proxyUrl?.trim() ? { proxyUrl: input.proxyUrl.trim() } : {}),
  };
}

function storage(): Storage | null {
  try {
    return window.localStorage;
  } catch {
    return null;
  }
}

export function loadStoredProfile(): ProfileLoadResult {
  const store = storage();
  if (!store) {
    return {
      profile: null,
      problem: {
        code: "storage_unavailable",
        message: "Local profile storage is unavailable.",
        action: "Enable site storage for this app or ask your administrator to repair the profile.",
      },
    };
  }
  const raw = store.getItem(PROFILE_STORAGE_KEY);
  if (!raw) return { profile: null };
  try {
    const parsed = JSON.parse(raw) as Partial<ConnectionProfile>;
    if (
      parsed.schemaVersion !== 1 ||
      typeof parsed.id !== "string" ||
      typeof parsed.name !== "string" ||
      (parsed.mode !== "managed" && parsed.mode !== "standalone") ||
      typeof parsed.serverUrl !== "string"
    ) {
      throw new Error("shape");
    }
    return { profile: parsed as ConnectionProfile };
  } catch {
    return {
      profile: null,
      problem: {
        code: "profile_corrupt",
        message: "The saved connection profile cannot be read and was not used.",
        action: "Re-enter the managed server address; the invalid profile will be replaced after a successful test.",
      },
    };
  }
}

export function saveProfile(profile: ConnectionProfile): string | null {
  const store = storage();
  if (!store) return "Local profile storage is unavailable; the connection was not saved.";
  try {
    store.setItem(PROFILE_STORAGE_KEY, JSON.stringify(profile));
    return null;
  } catch {
    return "The connection profile could not be saved; check available storage and retry.";
  }
}

export function clearStoredProfile(): void {
  storage()?.removeItem(PROFILE_STORAGE_KEY);
}
