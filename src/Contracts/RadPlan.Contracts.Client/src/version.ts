import type { components } from "./schema.js";

/** Generated version/compatibility payload (schema `ServiceVersion`). */
export type ServiceVersion = components["schemas"]["ServiceVersion"];

export type CompatibilityCode =
  | "client_outdated"
  | "server_outdated"
  | "api_version_unsupported"
  | "invalid_version";

export interface VersionCompatibility {
  compatible: boolean;
  code?: CompatibilityCode;
  message?: string;
  remediation?: string;
}

function parse(version: string): [number, number, number] | null {
  const match = /^(\d+)\.(\d+)\.(\d+)$/.exec(version.trim());
  if (!match) return null;
  return [Number(match[1]), Number(match[2]), Number(match[3])];
}

function compare(left: [number, number, number], right: [number, number, number]): number {
  for (let index = 0; index < 3; index += 1) {
    const difference = left[index]! - right[index]!;
    if (difference !== 0) return difference;
  }
  return 0;
}

/**
 * Fail-closed client/server compatibility decision. A missing or malformed version never passes;
 * the server remains authoritative and may reject the request independently.
 */
export function evaluateCompatibility(
  clientVersion: string,
  server: ServiceVersion,
  expectedApiVersion = "v1",
): VersionCompatibility {
  const installed = parse(clientVersion);
  const minimumClient = parse(server.minimumClientVersion);
  const runningServer = parse(server.serverVersion);
  const minimumServer = parse(server.minimumServerVersion);
  if (!installed || !minimumClient || !runningServer || !minimumServer || !server.apiVersion) {
    return {
      compatible: false,
      code: "invalid_version",
      message: "The client or server reported a version that cannot be verified.",
      remediation: "Repair the installation or update the server, then retry. Do not bypass the version check.",
    };
  }
  if (server.apiVersion !== expectedApiVersion) {
    return {
      compatible: false,
      code: "api_version_unsupported",
      message: `This client requires API ${expectedApiVersion}, but the server reports ${server.apiVersion}.`,
      remediation: "Install the matching client/server release pair; incompatible combinations are blocked.",
    };
  }
  if (compare(installed, minimumClient) < 0) {
    return {
      compatible: false,
      code: "client_outdated",
      message: `Client ${clientVersion} is older than the server's minimum supported client ${server.minimumClientVersion}.`,
      remediation: "Install the signed client update, or roll back the server to a compatible release. Clinical data is preserved.",
    };
  }
  if (compare(runningServer, minimumServer) < 0) {
    return {
      compatible: false,
      code: "server_outdated",
      message: `Server ${server.serverVersion} is older than its declared minimum ${server.minimumServerVersion}.`,
      remediation: "Upgrade the server to a supported release before connecting. Clinical data is preserved.",
    };
  }
  return { compatible: true };
}
