import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { describe, expect, it, vi } from "vitest";
import type { components, SessionInfo } from "@radplan/contracts-client";
import { LocalizationProvider } from "../app/localization";
import { PatientSearchPanel } from "./PatientSearchPanel";

type ExplorerSearchResult = components["schemas"]["ExplorerSearchResult"];

const session: SessionInfo = {
  userId: "0d6a0b7c-8b2f-4d2a-9a51-7f6f6f6f6f61",
  issuer: "https://identity.example",
  subject: "planner-user",
  displayName: "Search User",
  roles: ["planner"],
  expiresAt: "2027-12-31T12:00:00Z",
  permissions: ["patient.read"],
};

const patientA = "11111111-1111-4111-8111-111111111111";
const patientB = "22222222-2222-4222-8222-222222222222";
const planId = "bbbb1111-1111-4111-8111-111111111111";
const planRevision = "eeee1111-1111-4111-8111-111111111111";

const results: ExplorerSearchResult[] = [
  {
    patient: {
      patientId: patientA,
      displayLabel: "ZHANG^SAN",
      displayName: "ZHANG^SAN",
      birthDate: "1980-02-02",
      sex: "F",
      status: "active",
      identifiers: [{ issuer: "HOSPITAL-A", identifier: "MRN-0001" }],
    },
    matchedSeries: [],
    matchedObjects: [],
    matchReasons: ["identifier"],
  },
  {
    patient: {
      patientId: patientB,
      displayLabel: "ZHANG^SAN",
      displayName: "ZHANG^SAN",
      birthDate: "1980-02-02",
      sex: "F",
      status: "active",
      identifiers: [{ issuer: "HOSPITAL-B", identifier: "MRN-0002" }],
    },
    matchedSeries: [
      {
        seriesId: "e1000002-1111-4111-8111-111111111111",
        seriesInstanceUid: "1.2.826.0.1.3680043.10.555.2002",
        modality: "MR",
        frameOfReferenceUid: "FOR-B",
        canonicalObjectId: "a0000002-1111-4111-8111-111111111111",
        instanceCount: 40,
        objectIds: ["a0000002-1111-4111-8111-111111111111"],
      },
    ],
    matchedObjects: [
      {
        objectId: planId,
        patientId: patientB,
        courseId: null,
        kind: "Plan",
        logicalName: "Lung SBRT Plan B",
        dicomUid: "1.2.826.0.1.3680043.10.555.3002",
        latestRevisionId: planRevision,
        latestRevisionNo: 2,
        approvalState: "approved",
        currentApprovedRevisionId: planRevision,
        revisionCount: 2,
        latestRevisionAt: "2027-01-01T06:00:00Z",
        sourceKind: "folder",
        frameOfReferenceUid: "FOR-B",
        warnings: [],
      },
    ],
    matchReasons: ["identifier", "modality"],
  },
];

const json = (body: unknown, status = 200, contentType = "application/json") =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": contentType } });

function fetchMock(handler: (url: URL, request: Request) => Response | Promise<Response>) {
  return vi.fn<typeof globalThis.fetch>(async (input, init) => {
    const request = input instanceof Request ? input : new Request(input, init);
    return handler(new URL(request.url), request);
  });
}

function renderPanel(fetch: typeof globalThis.fetch, accessToken?: string) {
  return render(
    <MemoryRouter>
      <LocalizationProvider>
        <PatientSearchPanel serverUrl="https://radplan.example" fetch={fetch} accessToken={accessToken} />
      </LocalizationProvider>
    </MemoryRouter>,
  );
}

describe("PatientSearchPanel", () => {
  it("stays fail-closed without a bearer token or patient.read permission", async () => {
    const fetch = fetchMock(() => json({}, 500));
    const first = renderPanel(fetch);
    expect(screen.getByTestId("search-sign-in-required")).toBeInTheDocument();
    expect(fetch).not.toHaveBeenCalled();
    first.unmount();

    const denied = fetchMock((url) => {
      if (url.pathname === "/api/v1/session") return json({ ...session, roles: ["admin"], permissions: [] });
      return json({}, 500);
    });
    renderPanel(denied, "token-denied");
    expect(await screen.findByTestId("permission-denied")).toBeInTheDocument();
    expect(denied).toHaveBeenCalledTimes(1);
  });

  it("sends every selected filter and renders similar patients distinguishably", async () => {
    const user = userEvent.setup();
    let searchUrl: URL | null = null;
    const fetch = fetchMock((url) => {
      if (url.pathname === "/api/v1/session") return json(session);
      if (url.pathname === "/api/v1/explorer/search") {
        searchUrl = url;
        return json({ results });
      }
      return json({}, 404);
    });
    renderPanel(fetch, "token-search");

    const submit = await screen.findByRole("button", { name: "Search" });
    expect(submit).toBeDisabled();
    expect(screen.queryByTestId("search-results")).not.toBeInTheDocument();

    await user.type(screen.getByLabelText("Patient identifier"), "IMP-PID-0002");
    await user.type(screen.getByLabelText("Modality"), "MR");
    await user.type(screen.getByLabelText("Free-text query"), "Doe");
    fireEvent.change(screen.getByLabelText("Study date from"), { target: { value: "2024-01-01" } });
    fireEvent.change(screen.getByLabelText("Study date to"), { target: { value: "2024-12-31" } });
    await user.type(screen.getByLabelText("ROI / structure set"), "PTV");
    await user.type(screen.getByLabelText("Plan name"), "SBRT");
    await user.selectOptions(screen.getByLabelText("Approval state"), "approved");
    await user.selectOptions(screen.getByLabelText("Source"), "folder");
    expect(submit).toBeEnabled();
    await user.click(submit);

    const list = await screen.findByRole("region", { name: "Search results" });
    await waitFor(() => expect(searchUrl).not.toBeNull());
    expect(searchUrl!.searchParams.get("query")).toBe("Doe");
    expect(searchUrl!.searchParams.get("identifier")).toBe("IMP-PID-0002");
    expect(searchUrl!.searchParams.get("modality")).toBe("MR");
    expect(searchUrl!.searchParams.get("studyFrom")).toBe("2024-01-01");
    expect(searchUrl!.searchParams.get("studyTo")).toBe("2024-12-31");
    expect(searchUrl!.searchParams.get("roi")).toBe("PTV");
    expect(searchUrl!.searchParams.get("plan")).toBe("SBRT");
    expect(searchUrl!.searchParams.get("approval")).toBe("approved");
    expect(searchUrl!.searchParams.get("source")).toBe("folder");
    expect(list).toHaveTextContent("Matching patients: 2");

    // Two people with the same name and birth date remain distinct by identifiers and patient ID.
    const resultA = screen.getByTestId(`search-result-${patientA}`);
    const resultB = screen.getByTestId(`search-result-${patientB}`);
    expect(within(resultA).getByRole("heading", { name: "ZHANG^SAN" })).toBeInTheDocument();
    expect(within(resultB).getByRole("heading", { name: "ZHANG^SAN" })).toBeInTheDocument();
    expect(within(resultA).getByText("1980-02-02 · F")).toBeInTheDocument();
    expect(within(resultA).getByText(/HOSPITAL-A \/ MRN-0001/)).toBeInTheDocument();
    expect(within(resultB).getByText(/HOSPITAL-B \/ MRN-0002/)).toBeInTheDocument();
    expect(resultA).toHaveTextContent(patientA);
    expect(resultB).toHaveTextContent(patientB);
    expect(resultA).not.toHaveTextContent(patientB);
    expect(within(resultA).getByText(/Matched by: Identifier/)).toBeInTheDocument();
    expect(within(resultB).getByText(/Matched by: Identifier, Modality/)).toBeInTheDocument();
    expect(within(resultA).getByRole("link", { name: "Open in explorer" })).toHaveAttribute(
      "href",
      `/patients?patient=${patientA}`,
    );

    expect(resultB).toHaveTextContent("MR · 1.2.826.0.1.3680043.10.555.2002");
    expect(resultB).toHaveTextContent("FOR-B");
    const matchedObject = screen.getByTestId(`search-object-${planId}`);
    expect(matchedObject).toHaveTextContent("Lung SBRT Plan B");
    expect(matchedObject).toHaveTextContent("Revision state: approved");
    expect(within(matchedObject).getByRole("link", { name: "Open plan display" })).toHaveAttribute(
      "href",
      `/patients/${patientB}/objects/${planId}/revisions/${planRevision}`,
    );
  });

  it("resets filters and results", async () => {
    const user = userEvent.setup();
    const fetch = fetchMock((url) => {
      if (url.pathname === "/api/v1/session") return json(session);
      if (url.pathname === "/api/v1/explorer/search") return json({ results });
      return json({}, 404);
    });
    renderPanel(fetch, "token-search");

    await user.type(await screen.findByLabelText("Modality"), "MR");
    await user.click(screen.getByRole("button", { name: "Search" }));
    expect(await screen.findByTestId("search-results")).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Reset" }));
    expect(screen.queryByTestId("search-results")).not.toBeInTheDocument();
    expect(screen.getByLabelText("Modality")).toHaveValue("");
    expect(screen.getByRole("button", { name: "Search" })).toBeDisabled();
  });

  it("shows the server diagnostic and retries the same filters", async () => {
    const user = userEvent.setup();
    let attempts = 0;
    const fetch = fetchMock((url) => {
      if (url.pathname === "/api/v1/session") return json(session);
      if (url.pathname === "/api/v1/explorer/search") {
        attempts += 1;
        if (attempts === 1) {
          return json(
            {
              title: "Validation failed",
              status: 400,
              code: "validation_failed",
              detail: "studyFrom must not be after studyTo.",
              traceId: "trace-search",
            },
            400,
            "application/problem+json",
          );
        }
        return json({ results });
      }
      return json({}, 404);
    });
    renderPanel(fetch, "token-search");

    await user.type(await screen.findByLabelText("Plan name"), "SBRT");
    await user.click(screen.getByRole("button", { name: "Search" }));
    expect(await screen.findByText(/studyFrom must not be after studyTo\./)).toBeInTheDocument();
    expect(screen.getByText(/trace-search/)).toBeInTheDocument();
    expect(screen.queryByTestId("search-results")).not.toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: /Retry/ }));
    expect(await screen.findByTestId("search-results")).toBeInTheDocument();
    expect(attempts).toBe(2);
  });
});
