import { describe, expect, expectTypeOf, it, vi } from "vitest";
import {
  RadPlanApiError,
  createRadPlanClient,
  toProblemError,
  type components,
} from "./index.js";

function jsonResponse(body: unknown, status = 200, contentType = "application/json"): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { "content-type": contentType },
  });
}

describe("createRadPlanClient", () => {
  it("calls a generated operation and returns its typed payload", async () => {
    const fetchMock = vi.fn(async (_request: Request) =>
      jsonResponse({
        status: "Healthy",
        service: "RadPlan.Server",
        checks: [],
        totalDurationMilliseconds: 1,
      }),
    );

    const client = createRadPlanClient({
      baseUrl: "https://radplan.example",
      fetch: fetchMock as unknown as typeof fetch,
    });

    const result = await client.GET("/health/live");

    expect(result.response.status).toBe(200);
    expect(result.data?.status).toBe("Healthy");
    expect(result.data?.service).toBe("RadPlan.Server");
    expect(result.data?.checks).toEqual([]);

    const request = fetchMock.mock.calls[0]?.[0];
    expect(request).toBeInstanceOf(Request);
    expect(request?.url).toBe("https://radplan.example/health/live");
  });

  it("returns the RFC 9457 problem body as a structured error", async () => {
    const problem: components["schemas"]["Problem"] = {
      type: "https://tools.ietf.org/html/rfc9110#section-15.5.5",
      title: "Not Found",
      status: 404,
      code: "not_found",
      traceId: "trace-123",
    };
    const fetchMock = vi.fn(async (_request: Request) =>
      jsonResponse(problem, 404, "application/problem+json"),
    );

    const client = createRadPlanClient({
      baseUrl: "http://localhost:5080",
      fetch: fetchMock as unknown as typeof fetch,
    });

    const result = await client.GET("/health/live");

    expect(result.response.status).toBe(404);
    expect(result.data).toBeUndefined();

    const apiError = toProblemError(result.response, result.error);

    expect(apiError).toBeInstanceOf(RadPlanApiError);
    expect(apiError.problem.code).toBe("not_found");
    expect(apiError.problem.traceId).toBe("trace-123");
    expect(apiError.message).toContain("not_found");
  });

  it("falls back to a status-derived code when the error body is unavailable", () => {
    const response = new Response(null, { status: 503, statusText: "Service Unavailable" });

    const apiError = toProblemError(response, undefined);

    expect(apiError.problem.status).toBe(503);
    expect(apiError.problem.code).toBe("http_503");
    expect(apiError.problem.title).toBe("Service Unavailable");
    expect(apiError.problem.traceId).toBe("");
  });
});

describe("generated contract types", () => {
  it("exposes the standardized building blocks", () => {
    expectTypeOf<components["schemas"]["Problem"]["code"]>().toEqualTypeOf<string>();
    expectTypeOf<components["schemas"]["Problem"]["traceId"]>().toEqualTypeOf<string>();
    expectTypeOf<components["schemas"]["Problem"]["status"]>().toEqualTypeOf<number>();
    expectTypeOf<components["schemas"]["EntityId"]>().toEqualTypeOf<string>();
    expectTypeOf<components["parameters"]["Limit"]>().toEqualTypeOf<number>();
    expectTypeOf<components["parameters"]["Cursor"]>().toEqualTypeOf<string>();

    const problem: components["schemas"]["Problem"] = {
      title: "Not Found",
      status: 404,
      code: "not_found",
      traceId: "trace-1",
    };
    expect(problem.code).toBe("not_found");
  });
});
