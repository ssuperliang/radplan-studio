import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { describe, expect, it, vi } from "vitest";
import type { components, SessionInfo } from "@radplan/contracts-client";
import { LocalizationProvider } from "../app/localization";
import { PatientExplorerPanel } from "./PatientExplorerPanel";

type ExplorerPatient = components["schemas"]["ExplorerPatient"];
type PatientExplorerView = components["schemas"]["PatientExplorerView"];
type ExplorerObject = components["schemas"]["ExplorerObject"];

const session: SessionInfo = {
  userId: "0d6a0b7c-8b2f-4d2a-9a51-7f6f6f6f6f61",
  issuer: "https://identity.example",
  subject: "planner-user",
  displayName: "Explorer User",
  roles: ["planner"],
  expiresAt: "2027-12-31T12:00:00Z",
  permissions: ["patient.read", "plan.read"],
};

const readOnlySession: SessionInfo = {
  ...session,
  subject: "admin-user",
  displayName: "Admin Without Clinical Access",
  roles: ["admin"],
  permissions: [],
};

/** Two different people sharing name and birth date; only identifiers and internal id tell them apart. */
const patients: ExplorerPatient[] = [
  {
    patientId: "11111111-1111-4111-8111-111111111111",
    displayLabel: "ZHANG^SAN",
    displayName: "ZHANG^SAN",
    birthDate: "1970-05-12",
    sex: "M",
    status: "active",
    identifiers: [{ issuer: "HOSPITAL-A", identifier: "MRN-0001" }],
  },
  {
    patientId: "22222222-2222-4222-8222-222222222222",
    displayLabel: "ZHANG^SAN",
    displayName: "ZHANG^SAN",
    birthDate: "1970-05-12",
    sex: "M",
    status: "active",
    identifiers: [{ issuer: "HOSPITAL-B", identifier: "MRN-0002" }],
  },
];

const ctObject: ExplorerObject = {
  objectId: "aaaa1111-1111-4111-8111-111111111111",
  patientId: patients[0]!.patientId,
  courseId: "cccc1111-1111-4111-8111-111111111111",
  kind: "ImageSeries",
  logicalName: "CT series 1",
  dicomUid: "1.2.826.0.1.3680043.10.555.1",
  latestRevisionId: "dddd1111-1111-4111-8111-111111111111",
  latestRevisionNo: 1,
  approvalState: "draft",
  currentApprovedRevisionId: null,
  revisionCount: 1,
  latestRevisionAt: "2027-01-01T06:00:00Z",
  sourceKind: "folder",
  frameOfReferenceUid: "1.2.826.0.1.3680043.10.555.999",
  warnings: [],
};

const planObject: ExplorerObject = {
  objectId: "bbbb1111-1111-4111-8111-111111111111",
  patientId: patients[0]!.patientId,
  courseId: "cccc1111-1111-4111-8111-111111111111",
  kind: "Plan",
  logicalName: "Plan A",
  dicomUid: "1.2.826.0.1.3680043.10.555.2",
  latestRevisionId: "eeee1111-1111-4111-8111-111111111111",
  latestRevisionNo: 3,
  approvalState: "approved",
  currentApprovedRevisionId: "eeee1111-1111-4111-8111-111111111111",
  revisionCount: 3,
  latestRevisionAt: "2027-01-01T06:30:00Z",
  sourceKind: "folder",
  frameOfReferenceUid: "1.2.826.0.1.3680043.10.555.999",
  warnings: [{ code: "explorer.unresolved_reference", message: "Plan has no validated structure set link.", severity: "warning" }],
};

const view: PatientExplorerView = {
  patient: patients[0]!,
  courses: [
    {
      courseId: "cccc1111-1111-4111-8111-111111111111",
      label: "Course 1",
      intent: "curative",
      status: "active",
      objectCount: 2,
    },
  ],
  studies: [
    {
      studyId: "99991111-1111-4111-8111-111111111111",
      studyInstanceUid: "1.2.826.0.1.3680043.10.555.10",
      studyDate: "2027-01-01T00:00:00Z",
      description: "Planning CT",
      series: [
        {
          seriesId: "88881111-1111-4111-8111-111111111111",
          seriesInstanceUid: "1.2.826.0.1.3680043.10.555.1",
          modality: "CT",
          frameOfReferenceUid: "1.2.826.0.1.3680043.10.555.999",
          canonicalObjectId: ctObject.objectId,
          instanceCount: 120,
          objectIds: [ctObject.objectId],
        },
      ],
    },
  ],
  objects: [ctObject, planObject],
  relations: [
    {
      referenceId: "ffff1111-1111-4111-8111-111111111111",
      sourceObjectId: planObject.objectId,
      targetObjectId: ctObject.objectId,
      relationType: "PlanUsesStructureSet",
      role: "primary",
      validationState: "validated",
    },
  ],
  unfiledObjectIds: [planObject.objectId],
};

const json = (body: unknown, status = 200, contentType = "application/json") =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": contentType } });

function fetchMock(handler: (url: string, request: Request) => Response | Promise<Response>) {
  return vi.fn<typeof globalThis.fetch>(async (input, init) => {
    const request = input instanceof Request ? input : new Request(input, init);
    return handler(request.url, request);
  });
}

function renderPanel(fetch: typeof globalThis.fetch, accessToken?: string, initialPatientId?: string) {
  return render(
    <MemoryRouter>
      <LocalizationProvider>
        <PatientExplorerPanel
          serverUrl="https://radplan.example"
          fetch={fetch}
          accessToken={accessToken}
          initialPatientId={initialPatientId}
        />
      </LocalizationProvider>
    </MemoryRouter>,
  );
}

describe("PatientExplorerPanel", () => {
  it("stays fail-closed and sends no request when no bearer token is available", () => {
    const fetch = fetchMock(() => json({}, 500));
    renderPanel(fetch);
    expect(screen.getByTestId("explorer-sign-in-required")).toBeInTheDocument();
    expect(fetch).not.toHaveBeenCalled();
  });

  it("does not request the explorer when the session lacks patient.read", async () => {
    const fetch = fetchMock((url) => {
      if (url.endsWith("/api/v1/session")) return json(readOnlySession);
      return json({}, 500);
    });
    renderPanel(fetch, "token-123");
    expect(await screen.findByTestId("permission-denied")).toBeInTheDocument();
    expect(fetch).toHaveBeenCalledTimes(1);
    expect(fetch.mock.calls[0]![0]).toMatchObject({ url: expect.stringContaining("/api/v1/session") });
  });

  it("keeps similar patients distinguishable and renders every object with its badges, relations and warnings", async () => {
    const user = userEvent.setup();
    const fetch = fetchMock((url, request) => {
      if (url.endsWith("/api/v1/session")) return json(session);
      if (url.endsWith("/api/v1/explorer/patients")) return json(patients);
      if (url.endsWith(`/api/v1/explorer/patients/${patients[0]!.patientId}`)) return json(view);
      if (url.endsWith(`/api/v1/explorer/patients/${patients[1]!.patientId}`)) {
        return json({ ...view, patient: patients[1]!, studies: [], objects: [], relations: [], unfiledObjectIds: [], courses: [] });
      }
      return json({}, 404);
    });
    renderPanel(fetch, "token-123", patients[0]!.patientId);

    const list = await screen.findByRole("navigation", { name: "Patients" });
    expect(within(list).getAllByRole("button")).toHaveLength(2);
    expect(within(list).getByText("HOSPITAL-A / MRN-0001")).toBeInTheDocument();
    expect(within(list).getByText("HOSPITAL-B / MRN-0002")).toBeInTheDocument();
    expect(within(list).getByText(patients[0]!.patientId)).toBeInTheDocument();
    expect(within(list).getByText(patients[1]!.patientId)).toBeInTheDocument();

    const explorer = await screen.findByTestId("explorer-patient");
    expect(within(explorer).getByText("Planning CT")).toBeInTheDocument();
    expect(within(explorer).getByText(/CT · 1\.2\.826\.0\.1\.3680043\.10\.555\.1/)).toBeInTheDocument();
    expect(within(explorer).getByText(/Instances: 120/)).toBeInTheDocument();
    expect(within(explorer).getByText("Course 1 · curative · active · 2")).toBeInTheDocument();

    const ctCard = screen.getByTestId(`explorer-object-${ctObject.objectId}`);
    expect(within(ctCard).getByText("CT series 1")).toBeInTheDocument();
    expect(within(ctCard).getByText(/Revision state: draft/)).toBeInTheDocument();
    expect(within(ctCard).getByText(/Revision v1/)).toBeInTheDocument();
    expect(within(ctCard).getByText(/Source: folder/)).toBeInTheDocument();
    expect(within(ctCard).getByText(/PlanUsesStructureSet/)).toBeInTheDocument();
    const imageAction = within(ctCard).getByRole("link", { name: "Open image display" });
    expect(imageAction).toHaveAttribute(
      "href",
      `/patients/${patients[0]!.patientId}/objects/${ctObject.objectId}/revisions/${ctObject.latestRevisionId}`,
    );
    expect(imageAction).toHaveAttribute("data-display", "image");

    const planCard = screen.getByTestId(`explorer-object-${planObject.objectId}`);
    expect(within(planCard).getByText(/Revision state: approved/)).toBeInTheDocument();
    expect(within(planCard).getByText(/Revision v3/)).toBeInTheDocument();
    expect(within(planCard).getByText(/explorer\.unresolved_reference/)).toBeInTheDocument();
    expect(within(planCard).getByText(/PlanUsesStructureSet/)).toBeInTheDocument();
    expect(within(planCard).getByRole("link", { name: "Open plan display" })).toHaveAttribute("data-display", "plan");
    expect(String((fetch.mock.calls[0]![0] as Request).headers.get("Authorization"))).toBe("Bearer token-123");

    await user.click(within(list).getByText(patients[1]!.patientId).closest("button")!);
    await waitFor(() =>
      expect(screen.getByText(/No study or series anchor recorded for this patient\./)).toBeInTheDocument(),
    );
    expect(screen.queryByTestId(`explorer-object-${ctObject.objectId}`)).not.toBeInTheDocument();
  });

  it("shows the server diagnostic and retries when the explorer projection fails", async () => {
    const user = userEvent.setup();
    let attempts = 0;
    const fetch = fetchMock((url) => {
      if (url.endsWith("/api/v1/session")) return json(session);
      if (url.endsWith("/api/v1/explorer/patients")) return json(patients);
      if (url.endsWith(`/api/v1/explorer/patients/${patients[0]!.patientId}`)) {
        attempts += 1;
        if (attempts === 1) {
          return json(
            { title: "Not Found", status: 404, code: "not_found", detail: "Patient was not found.", traceId: "trace-404" },
            404,
            "application/problem+json",
          );
        }
        return json(view);
      }
      return json({}, 404);
    });
    renderPanel(fetch, "token-123", patients[0]!.patientId);
    expect(await screen.findByText(/Patient was not found\./)).toBeInTheDocument();
    expect(screen.getByText(/trace-404/)).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: /Retry/ }));
    expect(await screen.findByTestId("explorer-patient")).toBeInTheDocument();
  });
});
