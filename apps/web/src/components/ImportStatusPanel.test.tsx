import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import type { components, SessionInfo } from "@radplan/contracts-client";
import { LocalizationProvider } from "../app/localization";
import { ImportStatusPanel } from "./ImportStatusPanel";

type ImportBatchStatusView = components["schemas"]["ImportBatchStatusView"];

const adminSession: SessionInfo = {
  userId: "4b1b6b8e-3c7a-4a9b-9f3e-1e2d3c4b5a69",
  issuer: "https://identity.example",
  subject: "import-user",
  displayName: "Import Operator",
  roles: ["planner"],
  expiresAt: "2026-12-31T12:00:00Z",
  permissions: ["plan.import", "patient.read"],
};

const noImportSession: SessionInfo = {
  ...adminSession,
  subject: "viewer-user",
  displayName: "View Only",
  roles: ["viewer"],
  permissions: ["patient.read"],
};

/** PHI-free staged instance views exactly as the wire contract returns them. */
const unresolvedInstance = {
  stagedInstanceId: "11111111-2222-3333-4444-555555555555",
  sourceKind: "folder",
  sourceLocation: "/import/ct-series/ct-0042.dcm",
  studyInstanceUid: "1.2.840.10008.5.1.4.1.1.2.1",
  seriesInstanceUid: "1.2.840.10008.5.1.4.1.1.2.2",
  sopInstanceUid: "1.2.840.10008.5.1.4.1.1.2.3",
  sopClassUid: "1.2.840.10008.5.1.4.1.1.2",
  modality: "CT",
  transferSyntaxUid: "1.2.840.10008.1.2.1",
  frameOfReferenceUid: null,
  byteLength: 524288,
  checksumSha256: "abc123def456",
  objectState: "unresolved",
  diagnostics: [
    "import.unresolved_frame_of_reference: Image instance carries no Frame of Reference UID; the reference frame is never inferred.",
  ],
  createdAt: "2026-01-01T08:00:00Z",
};

const conflictingInstance = {
  ...unresolvedInstance,
  stagedInstanceId: "22222222-2222-3333-4444-555555555555",
  objectState: "conflicting",
  diagnostics: ["import.uid_collision: Same SOP Instance UID arrived with different bytes; flagged, never overwritten."],
};

const completeInstance = {
  ...unresolvedInstance,
  stagedInstanceId: "33333333-2222-3333-4444-555555555555",
  objectState: "complete",
  diagnostics: [],
};

const batch: ImportBatchStatusView = {
  batchId: "8e2f5a30-1111-4ccc-9ddd-eeeeeeeeeeee",
  sourceKind: "folder",
  sourceLabel: "CD folder /import/day-1",
  status: "blocked",
  total: 3,
  complete: 1,
  partial: 0,
  unresolved: 1,
  conflicting: 1,
  quarantined: 0,
  published: 0,
  createdAt: "2026-01-01T07:55:00Z",
  publishedAt: null,
  instances: [unresolvedInstance, conflictingInstance, completeInstance],
};

const publishedBatch: ImportBatchStatusView = { ...batch, status: "published", published: 3, publishedAt: "2026-01-01T09:00:00Z" };

const resolutionResult = { batchId: batch.batchId, status: "partial", resolved: 1, diagnostics: [] };
const publishablePreview = {
  batchId: batch.batchId,
  status: "ready",
  publishable: true,
  items: [
    {
      stagedInstanceId: unresolvedInstance.stagedInstanceId,
      objectState: "complete",
      identityOutcome: "matched",
      publishable: true,
      plannedObjectKind: "ImageSeries",
      plannedObjectUid: unresolvedInstance.seriesInstanceUid,
      diagnostics: [],
    },
  ],
};
const publishResult = { batchId: batch.batchId, published: true, replayed: false, objects: [], diagnostics: [] };

const json = (body: unknown, status = 200, contentType = "application/json") =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": contentType } });

const problem = (traceId: string, status = 503) =>
  json({ title: "Failure", status, code: "failure", traceId }, status, "application/problem+json");

function renderPanel(fetch: typeof globalThis.fetch, accessToken?: string) {
  return render(
    <LocalizationProvider>
      <ImportStatusPanel serverUrl="https://radplan.example" fetch={fetch} accessToken={accessToken} />
    </LocalizationProvider>,
  );
}

type FetchHandler = (url: string, request: Request) => Response | Promise<Response>;

function fetchMock(handler: FetchHandler) {
  return vi.fn<typeof globalThis.fetch>(async (input, init) => {
    const request = input instanceof Request ? input : new Request(input, init);
    return handler(request.url, request);
  });
}

function requestUrl(call: unknown): string {
  const input = call as unknown;
  return input instanceof Request ? input.url : String(input);
}

describe("ImportStatusPanel", () => {
  it("stays fail closed and issues no request without a bearer token", () => {
    const fetch = fetchMock(() => new Response("", { status: 500 }));
    renderPanel(fetch);

    expect(screen.getByTestId("import-sign-in-required")).toHaveTextContent("Sign in");
    expect(fetch).not.toHaveBeenCalled();
  });

  it("hides all batch data and actions when the session lacks plan.import", async () => {
    const fetch = fetchMock((url) => {
      if (url.endsWith("/api/v1/session")) return json(noImportSession);
      return new Response("", { status: 404 });
    });
    renderPanel(fetch, "token-123");

    expect(await screen.findByTestId("permission-denied")).toHaveTextContent("plan.import");
    expect(screen.queryByTestId("import-batch-item")).not.toBeInTheDocument();
    // Only the session request was made; the import endpoints are never touched.
    expect(fetch).toHaveBeenCalledTimes(1);
    expect(requestUrl(fetch.mock.calls[0]?.[0])).not.toContain("/import/");
  });

  it("renders the batch list with progress counts and re-enters a batch", async () => {
    const user = userEvent.setup();
    const fetch = fetchMock((url) => {
      if (url.endsWith("/api/v1/session")) return json(adminSession);
      if (url.includes("/api/v1/import/staging/batches?")) return json([batch]);
      if (url.endsWith(`/api/v1/import/staging/batches/${batch.batchId}`)) return json(batch);
      return new Response("", { status: 404 });
    });
    renderPanel(fetch, "token-123");

    const item = await screen.findByTestId("import-batch-item");
    expect(item).toHaveTextContent("folder");
    expect(item).toHaveTextContent("blocked");
    expect(item).toHaveTextContent("CD folder /import/day-1");
    expect(screen.getByTestId("import-attention-marker")).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "View details" }));
    expect(await screen.findByTestId("import-batch-detail")).toHaveTextContent(batch.batchId);
    expect(screen.getByTestId("import-count-total")).toHaveTextContent("3");
    expect(screen.getByTestId("import-count-complete")).toHaveTextContent("1");
    expect(screen.getByTestId("import-count-unresolved")).toHaveTextContent("1");
    expect(screen.getByTestId("import-count-conflicting")).toHaveTextContent("1");
    expect(screen.getByTestId("import-count-quarantined")).toHaveTextContent("0");
    expect(screen.getByTestId("import-count-published")).toHaveTextContent("0");
  });

  it("shows the empty state when no batches are staged", async () => {
    const fetch = fetchMock((url) => {
      if (url.endsWith("/api/v1/session")) return json(adminSession);
      if (url.includes("/api/v1/import/staging/batches?")) return json([]);
      return new Response("", { status: 404 });
    });
    renderPanel(fetch, "token-123");

    expect(await screen.findByTestId("import-empty")).toHaveTextContent("No staged import batches");
  });

  it("fails closed with a trace and retries after a problem response", async () => {
    const user = userEvent.setup();
    const fetch = fetchMock((url) => {
      if (url.endsWith("/api/v1/session")) return json(adminSession);
      if (url.includes("/api/v1/import/staging/batches?")) return problem("trace-import-503");
      return new Response("", { status: 404 });
    });
    renderPanel(fetch, "token-123");

    expect(await screen.findByRole("alert")).toHaveTextContent("Import batches are unavailable");
    expect(screen.getByText("Trace: trace-import-503")).toBeInTheDocument();

    fetch.mockImplementation(async (input, init) => {
      const url = input instanceof Request ? input.url : String(input);
      if (url.endsWith("/api/v1/session")) return json(adminSession);
      if (url.includes("/api/v1/import/staging/batches?")) return json([batch]);
      return new Response("", { status: 404 });
    });
    await user.click(screen.getByRole("button", { name: "Retry" }));
    expect(await screen.findByTestId("import-batch-item")).toBeInTheDocument();
    // session + failing list + retried list; the session is not re-fetched on list retry.
    expect(fetch).toHaveBeenCalledTimes(3);
  });

  it("surfaces structured missing-dependency diagnostics for unresolved instances (acceptance red line)", async () => {
    const user = userEvent.setup();
    const fetch = fetchMock((url) => {
      if (url.endsWith("/api/v1/session")) return json(adminSession);
      if (url.includes("/api/v1/import/staging/batches?")) return json([batch]);
      if (url.endsWith(`/api/v1/import/staging/batches/${batch.batchId}`)) return json(batch);
      return new Response("", { status: 404 });
    });
    renderPanel(fetch, "token-123");

    await user.click(await screen.findByRole("button", { name: "View details" }));
    const unresolved = await screen.findByTestId("import-unresolved");
    expect(unresolved).toHaveTextContent("Missing dependencies (1)");
    expect(unresolved).toHaveTextContent("import.unresolved_frame_of_reference");
    expect(unresolved).toHaveTextContent("the reference frame is never inferred");
    expect(unresolved).toHaveTextContent("CT");
    expect(unresolved).toHaveTextContent("/import/ct-series/ct-0042.dcm");

    const conflicts = screen.getByTestId("import-conflicts");
    expect(conflicts).toHaveTextContent("import.uid_collision");
    expect(conflicts).toHaveTextContent("never overwritten");

    // Complete instances do not appear in any attention section.
    expect(screen.queryByText(/33333333/)).not.toBeInTheDocument();
    // Attention items exist, so the all-clear message is absent, and
    // attention sections with no instances are not rendered at all.
    expect(screen.queryByTestId("import-no-attention")).not.toBeInTheDocument();
    expect(screen.queryByTestId("import-quarantined")).not.toBeInTheDocument();
  });

  it("retries resolution, calls the resolution endpoint and refreshes the batch", async () => {
    const user = userEvent.setup();
    let resolved = false;
    const fetch = fetchMock((url, request) => {
      if (url.endsWith("/api/v1/session")) return json(adminSession);
      if (url.includes("/api/v1/import/staging/batches?")) return json([batch]);
      if (url.endsWith(`/api/v1/import/staging/batches/${batch.batchId}`)) {
        return json(resolved ? { ...batch, status: "partial", unresolved: 0, complete: 2 } : batch);
      }
      if (url.endsWith(`/api/v1/import/staging/batches/${batch.batchId}/resolution`)) {
        expect(request.method).toBe("POST");
        resolved = true;
        return json(resolutionResult);
      }
      return new Response("", { status: 404 });
    });
    renderPanel(fetch, "token-123");

    await user.click(await screen.findByRole("button", { name: "View details" }));
    expect(screen.getByTestId("import-count-unresolved")).toHaveTextContent("1");

    await user.click(screen.getByRole("button", { name: "Retry resolution" }));

    const result = await screen.findByTestId("import-resolution-result");
    expect(result).toHaveTextContent("Resolution finished");
    expect(result).toHaveTextContent("partial");
    await waitFor(() => expect(screen.getByTestId("import-batch-status")).toHaveTextContent("partial"));
    expect(screen.getByTestId("import-count-unresolved")).toHaveTextContent("0");
  });

  it("gates publish on the preview and sends an idempotency key on confirm", async () => {
    const user = userEvent.setup();
    let published = false;
    const publishCalls: { url: string; body: { instanceIds: unknown; idempotencyKey?: string } }[] = [];
    const fetch = fetchMock(async (url, request) => {
      if (url.endsWith("/api/v1/session")) return json(adminSession);
      if (url.includes("/api/v1/import/staging/batches?")) return json([batch]);
      if (url.endsWith(`/api/v1/import/staging/batches/${batch.batchId}`)) {
        return json(published ? { ...batch, status: "published", published: 3, publishedAt: "2026-01-01T09:00:00Z" } : batch);
      }
      if (url.endsWith(`/api/v1/import/staging/batches/${batch.batchId}/preview`)) return json(publishablePreview);
      if (url.endsWith(`/api/v1/import/staging/batches/${batch.batchId}/publish`)) {
        publishCalls.push({ url, body: JSON.parse(await request.text()) });
        published = true;
        return json(publishResult);
      }
      return new Response("", { status: 404 });
    });
    renderPanel(fetch, "token-123");

    await user.click(await screen.findByRole("button", { name: "View details" }));
    await user.click(screen.getByRole("button", { name: "Preview publish" }));

    const preview = await screen.findByTestId("import-publish-preview");
    expect(preview).toHaveTextContent("Publishable");
    const confirm = screen.getByTestId("import-confirm-publish");
    expect(confirm).toBeEnabled();

    await user.click(confirm);
    expect(await screen.findByTestId("import-publish-result")).toHaveTextContent("Publish finished");
    expect(publishCalls).toHaveLength(1);
    expect(publishCalls[0]?.body.idempotencyKey).toBeTruthy();
    expect(publishCalls[0]?.body.instanceIds).toBeNull();
    expect(await screen.findByTestId("import-batch-status")).toHaveTextContent("published");
    expect(screen.getByTestId("import-count-published")).toHaveTextContent("3");
    // Retry and publish actions disappear once the batch is published.
    expect(screen.queryByRole("button", { name: "Retry resolution" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Preview publish" })).not.toBeInTheDocument();
  });

  it("blocks the publish confirmation while the preview is not publishable and supports cancel", async () => {
    const user = userEvent.setup();
    const fetch = fetchMock((url) => {
      if (url.endsWith("/api/v1/session")) return json(adminSession);
      if (url.includes("/api/v1/import/staging/batches?")) return json([batch]);
      if (url.endsWith(`/api/v1/import/staging/batches/${batch.batchId}`)) return json(batch);
      if (url.endsWith(`/api/v1/import/staging/batches/${batch.batchId}/preview`)) {
        return json({ ...publishablePreview, publishable: false });
      }
      return new Response("", { status: 404 });
    });
    renderPanel(fetch, "token-123");

    await user.click(await screen.findByRole("button", { name: "View details" }));
    await user.click(screen.getByRole("button", { name: "Preview publish" }));

    const preview = await screen.findByTestId("import-publish-preview");
    expect(preview).toHaveTextContent("Blocked");
    expect(screen.getByTestId("import-confirm-publish")).toBeDisabled();

    await user.click(screen.getByRole("button", { name: "Cancel" }));
    expect(screen.queryByTestId("import-publish-preview")).not.toBeInTheDocument();
  });

  it("shows an actionable error without changing the batch when an action fails", async () => {
    const user = userEvent.setup();
    const fetch = fetchMock((url) => {
      if (url.endsWith("/api/v1/session")) return json(adminSession);
      if (url.includes("/api/v1/import/staging/batches?")) return json([batch]);
      if (url.endsWith(`/api/v1/import/staging/batches/${batch.batchId}`)) return json(batch);
      if (url.endsWith(`/api/v1/import/staging/batches/${batch.batchId}/resolution`)) return problem("trace-resolve-409", 409);
      return new Response("", { status: 404 });
    });
    renderPanel(fetch, "token-123");

    await user.click(await screen.findByRole("button", { name: "View details" }));
    await user.click(screen.getByRole("button", { name: "Retry resolution" }));

    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("The last action did not complete");
    expect(alert).toHaveTextContent("The batch is unchanged");
    expect(screen.getByText("Trace: trace-resolve-409")).toBeInTheDocument();
    // The batch detail is still rendered and re-enterable.
    expect(screen.getByTestId("import-batch-detail")).toBeInTheDocument();
  });

  it("keeps published batches read-only with no retry or publish actions", async () => {
    const user = userEvent.setup();
    const fetch = fetchMock((url) => {
      if (url.endsWith("/api/v1/session")) return json(adminSession);
      if (url.includes("/api/v1/import/staging/batches?")) return json([publishedBatch]);
      if (url.endsWith(`/api/v1/import/staging/batches/${publishedBatch.batchId}`)) return json(publishedBatch);
      return new Response("", { status: 404 });
    });
    renderPanel(fetch, "token-123");

    await user.click(await screen.findByRole("button", { name: "View details" }));
    expect(await screen.findByTestId("import-batch-status")).toHaveTextContent("published");
    expect(screen.queryByRole("button", { name: "Retry resolution" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Preview publish" })).not.toBeInTheDocument();
    expect(screen.getByTestId("import-count-published")).toHaveTextContent("3");
  });
});
