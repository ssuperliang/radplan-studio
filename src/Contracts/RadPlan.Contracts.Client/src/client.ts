import createClient, { type Client } from "openapi-fetch";
import type { components, paths } from "./schema.js";

/** Generated RFC 9457 problem envelope (schema `Problem`). */
export type Problem = components["schemas"]["Problem"];

/**
 * Generated client for the RadPlan Studio v1 HTTP contract. Resources are accessed through the
 * generated operation types (`client.GET("/health/live")`), so a server contract change surfaces
 * as a TypeScript error after regenerating the schema.
 */
export type RadPlanClient = Client<paths>;

export interface RadPlanClientOptions {
  /** Origin and optional base path of the application server, e.g. `https://radplan.example`. */
  baseUrl: string;
  /** Optional fetch implementation (tests, desktop shell or instrumentation). */
  fetch?: typeof globalThis.fetch;
  /** Default headers applied to every request (for example a correlation header). */
  headers?: Record<string, string>;
}

export function createRadPlanClient(options: RadPlanClientOptions): RadPlanClient {
  return createClient<paths>({
    baseUrl: options.baseUrl,
    fetch: options.fetch,
    headers: options.headers,
  });
}

/** Structured error surfaced by the client for any non-2xx RFC 9457 problem response. */
export class RadPlanApiError extends Error {
  readonly problem: Problem;

  constructor(problem: Problem) {
    super(`${problem.code} (${problem.status}): ${problem.detail ?? problem.title}`);
    this.name = "RadPlanApiError";
    this.problem = problem;
  }
}

/**
 * Normalizes an openapi-fetch error result (which may be `undefined` for an undeclared status or
 * an unparsable body) into a {@link RadPlanApiError}, preserving `code` and `traceId` even when the
 * server produced a bare status response.
 */
export function toProblemError(response: Response, error: unknown): RadPlanApiError {
  const candidate =
    typeof error === "object" && error !== null
      ? (error as Partial<Problem>)
      : {};

  const problem: Problem = {
    title: candidate.title ?? (response.statusText || "Request failed"),
    status: typeof candidate.status === "number" ? candidate.status : response.status,
    code: candidate.code ?? `http_${response.status}`,
    traceId: candidate.traceId ?? "",
    ...(candidate.type !== undefined ? { type: candidate.type } : {}),
    ...(candidate.detail !== undefined ? { detail: candidate.detail } : {}),
    ...(candidate.instance !== undefined ? { instance: candidate.instance } : {}),
    ...(candidate.errors !== undefined ? { errors: candidate.errors } : {}),
  };

  return new RadPlanApiError(problem);
}
