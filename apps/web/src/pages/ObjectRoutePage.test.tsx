import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { describe, expect, it, vi } from "vitest";
import type { components, SessionInfo } from "@radplan/contracts-client";
import { LocalizationProvider } from "../app/localization";
import { ObjectRouteView } from "./ObjectRoutePage";

type ExplorerObjectView = components["schemas"]["ExplorerObjectView"];

const session: SessionInfo = {
  userId: "0d6a0b7c-8b2f-4d2a-9a51-7f6f6f6f6f61",
  issuer: "https://identity.example",
  subject: "planner-user",
  displayName: "Routing User",
  roles: ["planner"],
  expiresAt: "2027-12-31T12:00:00Z",
  permissions: ["patient.read", "plan.read"],
};

const patientReadOnlySession: SessionInfo = {
  ...session,
  subject: "patient-reader",
  displayName: "Patient Reader",
  roles: ["viewer"],
  permissions: ["patient.read"],
};

const patientId = "11111111-1111-4111-8111-111111111111";
const objectId = "aaaa1111-1111-4111-8111-111111111111";
const revisionV1 = "dddd1111-1111-4111-8111-111111111111";
const revisionV2 = "eeee1111-1111-4111-8111-111111111111";

function viewWith(overrides: Partial<ExplorerObjectView> = {}): ExplorerObjectView {
  const latest = overrides.object?.latestRevisionId ?? revisionV2;
  const revisionId = overrides.revision === null ? null : (overrides.revision?.revisionId ?? revisionV1);
  return {
    patient: {
      patientId,
      displayLabel: "ZHANG^SAN",
      displayName: "ZHANG^SAN",
      birthDate: "1970-05-12",
      sex: "M",
      status: "active",
      identifiers: [{ issuer: "HOSPITAL-A", identifier: "MRN-0001" }],
    },
    object: {
      objectId,
      patientId,
      courseId: null,
      kind: "ImageSeries",
      logicalName: "CT series 1",
      dicomUid: "1.2.826.0.1.3680043.10.555.1",
      latestRevisionId: latest,
      latestRevisionNo: 2,
      approvalState: "draft",
      currentApprovedRevisionId: revisionV1,
      revisionCount: 2,
      latestRevisionAt: "2027-01-01T06:30:00Z",
      sourceKind: "folder",
      frameOfReferenceUid: "1.2.826.0.1.3680043.10.555.999",
      warnings: [],
      ...overrides.object,
    },
    relations: overrides.relations ?? [
      {
        referenceId: "ffff1111-1111-4111-8111-111111111111",
        sourceObjectId: objectId,
        targetObjectId: "bbbb1111-1111-4111-8111-111111111111",
        relationType: "PlanUsesStructureSet",
        role: "primary",
        validationState: "validated",
      },
    ],
    revision:
      overrides.revision === undefined
        ? {
            revisionId,
            objectId,
            revisionNo: 1,
            status: "approved",
            contentHash: "a".repeat(64),
            provenanceManifestHash: "b".repeat(64),
            revisionToken: "token-v1",
            createdAt: "2027-01-01T05:00:00Z",
            provenance: [
              {
                provenanceId: "12341111-1111-4111-8111-111111111111",
                entryType: "dicom_instance",
                externalReference: "1.2.826.0.1.3680043.10.555.1.1",
                referencedRevisionId: null,
                artifactSha256: null,
                detail: null,
              },
            ],
          }
        : overrides.revision,
    requestedRevisionId: overrides.requestedRevisionId ?? null,
    isHistorical: overrides.isHistorical ?? false,
    resolvedFrom: overrides.resolvedFrom ?? "exact",
  } as ExplorerObjectView;
}

const json = (body: unknown, status = 200, contentType = "application/json") =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": contentType } });

function fetchMock(handler: (url: string, request: Request) => Response | Promise<Response>) {
  return vi.fn<typeof globalThis.fetch>(async (input, init) => {
    const request = input instanceof Request ? input : new Request(input, init);
    return handler(request.url, request);
  });
}

function renderRoute(path: string, fetch: typeof globalThis.fetch, accessToken?: string) {
  return render(
    <MemoryRouter initialEntries={[path]}>
      <LocalizationProvider>
        <Routes>
          <Route
            path="patients/:patientId/objects/:objectId"
            element={<ObjectRouteView serverUrl="https://radplan.example" fetch={fetch} accessToken={accessToken} />}
          />
          <Route
            path="patients/:patientId/objects/:objectId/revisions/:revisionId"
            element={<ObjectRouteView serverUrl="https://radplan.example" fetch={fetch} accessToken={accessToken} />}
          />
        </Routes>
      </LocalizationProvider>
    </MemoryRouter>,
  );
}

describe("ObjectRoutePage", () => {
  it("stays fail-closed and sends no request without a bearer token", () => {
    const fetch = fetchMock(() => json({}, 500));
    renderRoute(`/patients/${patientId}/objects/${objectId}/revisions/${revisionV1}`, fetch);
    expect(screen.getByTestId("object-sign-in-required")).toBeInTheDocument();
    expect(fetch).not.toHaveBeenCalled();
  });

  it("requires both patient.read and plan.read before resolving the link", async () => {
    const fetch = fetchMock((url) => {
      if (url.endsWith("/api/v1/session")) return json(patientReadOnlySession);
      return json({}, 500);
    });
    renderRoute(`/patients/${patientId}/objects/${objectId}/revisions/${revisionV1}`, fetch, "token-123");
    expect(await screen.findByTestId("permission-denied")).toHaveTextContent("plan.read");
    expect(fetch).toHaveBeenCalledTimes(1);
    expect((fetch.mock.calls[0]![0] as Request).url).toContain("/api/v1/session");
  });

  it("restores the exact pinned historical revision and opens the matching display intent", async () => {
    const fetch = fetchMock((url) => {
      if (url.endsWith("/api/v1/session")) return json(session);
      if (url.endsWith(`/api/v1/explorer/patients/${patientId}/objects/${objectId}/revisions/${revisionV1}`)) {
        return json(viewWith({ isHistorical: true, requestedRevisionId: revisionV1, resolvedFrom: "exact" }));
      }
      return json({}, 404);
    });
    renderRoute(`/patients/${patientId}/objects/${objectId}/revisions/${revisionV1}`, fetch, "token-123");

    const root = await screen.findByTestId("object-route");
    expect(root).toHaveAttribute("data-display", "image");
    expect(screen.getByRole("heading", { name: "CT series 1" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Back to patient explorer" })).toHaveAttribute(
      "href",
      `/patients?patient=${patientId}`,
    );

    const patient = screen.getByTestId("object-patient");
    expect(within(patient).getByText("ZHANG^SAN")).toBeInTheDocument();
    expect(within(patient).getByText(/HOSPITAL-A \/ MRN-0001/)).toBeInTheDocument();
    expect(within(patient).getByText("1970-05-12 · M")).toBeInTheDocument();

    const revision = screen.getByTestId("object-revision");
    expect(revision).toHaveAttribute("data-revision-id", revisionV1);
    expect(within(revision).getByText(/Viewing revision v1/)).toBeInTheDocument();
    expect(within(revision).getByText(/Status: approved/)).toBeInTheDocument();
    expect(within(revision).getByText(revisionV1)).toBeInTheDocument();
    expect(within(revision).getByText("a".repeat(64))).toBeInTheDocument();
    expect(screen.getByTestId("object-provenance")).toHaveTextContent(
      "dicom_instance · 1.2.826.0.1.3680043.10.555.1.1",
    );
    expect(within(revision).getByText(/Restored from the revision pinned in the link/)).toBeInTheDocument();

    const notice = screen.getByTestId("historical-notice");
    expect(notice).toHaveTextContent("This is a historical revision, not the latest.");
    expect(within(notice).getByRole("link", { name: "Open latest revision" })).toHaveAttribute(
      "href",
      `/patients/${patientId}/objects/${objectId}/revisions/${revisionV2}`,
    );

    const surface = screen.getByTestId("display-surface");
    expect(surface).toHaveAttribute("data-display", "image");
    expect(surface).toHaveAttribute("data-revision-id", revisionV1);
    expect(within(surface).getByRole("heading", { name: "Image display" })).toBeInTheDocument();
    expect(surface).toHaveTextContent(`Viewing revision v1 · ${revisionV1}`);

    const relations = screen.getByTestId("object-relations");
    expect(within(relations).getByText(/PlanUsesStructureSet/)).toBeInTheDocument();
    expect((fetch.mock.calls[1]![0] as Request).headers.get("Authorization")).toBe("Bearer token-123");
  });

  it("resolves the latest revision when the link does not pin one", async () => {
    const fetch = fetchMock((url) => {
      if (url.endsWith("/api/v1/session")) return json(session);
      if (url.endsWith(`/api/v1/explorer/patients/${patientId}/objects/${objectId}`)) {
        return json(
          viewWith({
            resolvedFrom: "latest",
            isHistorical: false,
            revision: {
              revisionId: revisionV2,
              objectId,
              revisionNo: 2,
              status: "draft",
              contentHash: "c".repeat(64),
              provenanceManifestHash: "d".repeat(64),
              revisionToken: "token-v2",
              createdAt: "2027-01-01T06:30:00Z",
              provenance: [],
            },
          }),
        );
      }
      return json({}, 404);
    });
    renderRoute(`/patients/${patientId}/objects/${objectId}`, fetch, "token-123");

    expect(await screen.findByTestId("object-route")).toBeInTheDocument();
    expect(screen.getByTestId("object-revision")).toHaveAttribute("data-revision-id", revisionV2);
    expect(screen.getByText(/The link did not pin a revision/)).toBeInTheDocument();
    expect(screen.queryByTestId("historical-notice")).not.toBeInTheDocument();
    expect(screen.getByTestId("display-surface")).toHaveAttribute("data-revision-id", revisionV2);
    expect(screen.queryByText(/pinned a revision in the link/)).not.toBeInTheDocument();
  });

  it("shows an explicit no-revision state instead of fabricating clinical content", async () => {
    const fetch = fetchMock((url) => {
      if (url.endsWith("/api/v1/session")) return json(session);
      if (url.endsWith(`/api/v1/explorer/patients/${patientId}/objects/${objectId}`)) {
        return json(
          viewWith({
            resolvedFrom: "none",
            isHistorical: false,
            revision: null,
            object: {
              objectId,
              patientId,
              courseId: null,
              kind: "Dose",
              logicalName: "Dose pending",
              dicomUid: null,
              latestRevisionId: null,
              latestRevisionNo: null,
              approvalState: "none",
              currentApprovedRevisionId: null,
              revisionCount: 0,
              latestRevisionAt: null,
              sourceKind: "unknown",
              frameOfReferenceUid: null,
              warnings: [{ code: "explorer.missing_revision", message: "Object has no content revision yet.", severity: "warning" }],
            },
          }),
        );
      }
      return json({}, 404);
    });
    renderRoute(`/patients/${patientId}/objects/${objectId}`, fetch, "token-123");

    expect(await screen.findByTestId("no-revision-notice")).toHaveTextContent("No revision available");
    const surface = screen.getByTestId("display-surface");
    expect(surface).toHaveAttribute("data-display", "dose");
    expect(surface).toHaveAttribute("data-revision-id", "");
    expect(screen.getByText(/No revision is pinned/)).toBeInTheDocument();
    expect(screen.getByText(/explorer\.missing_revision/)).toBeInTheDocument();
  });

  it("surfaces stale or mismatched links with the server diagnostic and allows retry", async () => {
    const user = userEvent.setup();
    let explorerCalls = 0;
    const fetch = fetchMock((url) => {
      if (url.endsWith("/api/v1/session")) return json(session);
      explorerCalls += 1;
      if (explorerCalls === 1) {
        return json(
          {
            title: "Not Found",
            status: 404,
            code: "not_found",
            detail: `Revision ${revisionV1} does not belong to object ${objectId}; the link is stale or was altered.`,
            traceId: "trace-stale",
          },
          404,
          "application/problem+json",
        );
      }
      return json(viewWith({ isHistorical: true, requestedRevisionId: revisionV1, resolvedFrom: "exact" }));
    });
    renderRoute(`/patients/${patientId}/objects/${objectId}/revisions/${revisionV1}`, fetch, "token-123");

    expect(await screen.findByText(/does not belong to object/)).toBeInTheDocument();
    expect(screen.getByText(/trace-stale/)).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Back to patient explorer" })).toHaveAttribute(
      "href",
      `/patients?patient=${patientId}`,
    );

    await user.click(screen.getByRole("button", { name: /Retry/ }));
    await waitFor(() => expect(screen.getByTestId("object-route")).toBeInTheDocument());
    expect(screen.getByTestId("object-revision")).toHaveAttribute("data-revision-id", revisionV1);
  });
});
