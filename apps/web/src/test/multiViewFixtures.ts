import type { components } from "@radplan/contracts-client";

export type ExplorerView = components["schemas"]["PatientExplorerView"];
export type ExplorerObject = components["schemas"]["ExplorerObject"];
export type ExplorerRelation = components["schemas"]["ExplorerRelation"];
export type ExplorerPatient = components["schemas"]["ExplorerPatient"];

export const multiviewIds = {
  patient: "11111111-1111-4111-8111-111111111111",
  course: "f0000001-1111-4111-8111-111111111111",
  study: "e0000001-1111-4111-8111-111111111111",
  ct1: "a0000001-1111-4111-8111-111111111111",
  mr2: "a0000002-1111-4111-8111-111111111111",
  ct3: "a0000003-1111-4111-8111-111111111111",
  ctNoFrame: "a0000004-1111-4111-8111-111111111111",
  ctUnanchored: "a0000005-1111-4111-8111-111111111111",
  rtss1: "b0000001-1111-4111-8111-111111111111",
  rtss2: "b0000002-1111-4111-8111-111111111111",
  rtssNoRef: "b0000003-1111-4111-8111-111111111111",
  rtssUnvalidated: "b0000004-1111-4111-8111-111111111111",
  dose1: "c0000001-1111-4111-8111-111111111111",
  dose2: "c0000002-1111-4111-8111-111111111111",
  dose3: "c0000003-1111-4111-8111-111111111111",
  doseNoFrame: "c0000004-1111-4111-8111-111111111111",
  regValid: "d0000001-1111-4111-8111-111111111111",
  regIncomplete: "d0000002-1111-4111-8111-111111111111",
  planA: "f0000001-1111-4111-8111-111111111111",
  planB: "f0000002-1111-4111-8111-111111111111",
  studySeriesCt1: "e1000001-1111-4111-8111-111111111111",
  studySeriesMr2: "e1000002-1111-4111-8111-111111111111",
  studySeriesCt3: "e1000003-1111-4111-8111-111111111111",
  studySeriesCtNoFrame: "e1000004-1111-4111-8111-111111111111",
} as const;

function revisionFor(objectId: string): string {
  return `9${objectId.slice(1)}`;
}

function object(
  objectId: string,
  kind: string,
  logicalName: string,
  frameOfReferenceUid: string | null,
  options: {
    latestRevisionNo?: number;
    approvalState?: string;
    sourceKind?: string;
    warnings?: ExplorerObject["warnings"];
  } = {},
): ExplorerObject {
  const latestRevisionNo = options.latestRevisionNo ?? 1;
  const approvalState = options.approvalState ?? "draft";
  return {
    objectId,
    patientId: multiviewIds.patient,
    courseId: multiviewIds.course,
    kind,
    logicalName,
    dicomUid: `1.2.826.0.1.3680043.10.555.${objectId.slice(0, 8)}`,
    latestRevisionId: revisionFor(objectId),
    latestRevisionNo,
    approvalState,
    currentApprovedRevisionId: approvalState === "approved" ? revisionFor(objectId) : null,
    revisionCount: latestRevisionNo,
    latestRevisionAt: "2027-01-01T06:00:00Z",
    sourceKind: options.sourceKind ?? "folder",
    frameOfReferenceUid,
    warnings: options.warnings ?? [],
  };
}

function relation(
  referenceId: string,
  sourceObjectId: string,
  targetObjectId: string,
  relationType: string,
  validationState: string,
): ExplorerRelation {
  return {
    referenceId,
    sourceObjectId,
    targetObjectId,
    relationType,
    role: "source",
    validationState,
  };
}

/**
 * Deterministic explorer fixture for multi-view tests: CT series in FOR-A (two series plus one
 * unanchored), MR series in FOR-B, an unknown-frame series, four RTSS objects, four doses and
 * optional validated/incomplete registrations. No patient data is real.
 */
export function createMultiViewFixture(
  options: { includeRegistration?: boolean; includeIncompleteRegistration?: boolean } = {},
): { view: ExplorerView; patient: ExplorerPatient } {
  const includeRegistration = options.includeRegistration ?? true;
  const includeIncompleteRegistration = options.includeIncompleteRegistration ?? false;

  const patient: ExplorerPatient = {
    patientId: multiviewIds.patient,
    displayLabel: "ZHANG^SAN",
    displayName: "ZHANG^SAN",
    birthDate: "1970-05-12",
    sex: "M",
    status: "active",
    identifiers: [{ issuer: "HOSPITAL-A", identifier: "MRN-0001" }],
  };

  const objects: ExplorerObject[] = [
    object(multiviewIds.ct1, "ImageSeries", "CT planning", "FOR-A", {
      latestRevisionNo: 1,
      approvalState: "approved",
      sourceKind: "folder",
    }),
    object(multiviewIds.mr2, "ImageSeries", "MR T2", "FOR-B", {
      latestRevisionNo: 1,
      approvalState: "draft",
      sourceKind: "custom-api",
    }),
    object(multiviewIds.ct3, "ImageSeries", "CT planning 2", "FOR-A"),
    object(multiviewIds.ctNoFrame, "ImageSeries", "CT no frame", null),
    object(multiviewIds.ctUnanchored, "ImageSeries", "CT unanchored", "FOR-C"),
    object(multiviewIds.rtss1, "StructureSet", "RTSS A", "FOR-A", {
      latestRevisionNo: 3,
      approvalState: "approved",
      sourceKind: "folder",
    }),
    object(multiviewIds.rtss2, "StructureSet", "RTSS B", "FOR-B", {
      latestRevisionNo: 2,
      approvalState: "draft",
      sourceKind: "folder",
    }),
    object(multiviewIds.rtssNoRef, "StructureSet", "RTSS orphan", "FOR-A"),
    object(multiviewIds.rtssUnvalidated, "StructureSet", "RTSS pending", "FOR-A"),
    object(multiviewIds.dose1, "Dose", "Plan A dose", "FOR-A", {
      latestRevisionNo: 2,
      approvalState: "approved",
    }),
    object(multiviewIds.dose2, "Dose", "Plan B dose", "FOR-B"),
    object(multiviewIds.dose3, "Dose", "Plan A boost dose", "FOR-A"),
    object(multiviewIds.doseNoFrame, "Dose", "Dose unknown frame", null),
    object(multiviewIds.planA, "Plan", "Plan A", "FOR-A", { latestRevisionNo: 2, approvalState: "approved" }),
    object(multiviewIds.planB, "Plan", "Plan B", "FOR-A"),
  ];

  const relations: ExplorerRelation[] = [
    relation("g0000001-1111-4111-8111-111111111111", multiviewIds.rtss1, multiviewIds.ct1, "ContourReferencesImageSeries", "validated"),
    relation("g0000002-1111-4111-8111-111111111111", multiviewIds.rtss2, multiviewIds.mr2, "ContourReferencesImageSeries", "validated"),
    relation("g0000003-1111-4111-8111-111111111111", multiviewIds.rtssUnvalidated, multiviewIds.ct1, "ContourReferencesImageSeries", "unresolved"),
  ];

  if (includeRegistration) {
    objects.push(object(multiviewIds.regValid, "Registration", "CT-MR registration", null, { approvalState: "approved" }));
    relations.push(
      relation("g0000010-1111-4111-8111-111111111111", multiviewIds.regValid, multiviewIds.ct1, "RegistrationLinksSeries", "validated"),
      relation("g0000011-1111-4111-8111-111111111111", multiviewIds.regValid, multiviewIds.mr2, "RegistrationLinksSeries", "validated"),
    );
  }

  if (includeIncompleteRegistration) {
    objects.push(
      object(multiviewIds.regIncomplete, "Registration", "Incomplete registration", null, {
        warnings: [
          {
            code: "explorer.incomplete_registration",
            message: "Registration does not link two image series; it cannot authorize co-display across frames.",
            severity: "warning",
          },
        ],
      }),
    );
    relations.push(
      relation("g0000020-1111-4111-8111-111111111111", multiviewIds.regIncomplete, multiviewIds.ct1, "RegistrationLinksSeries", "validated"),
    );
  }

  const series = [
    {
      seriesId: multiviewIds.studySeriesCt1,
      seriesInstanceUid: "1.2.826.0.1.3680043.10.555.1001",
      modality: "CT",
      frameOfReferenceUid: "FOR-A",
      canonicalObjectId: multiviewIds.ct1,
      instanceCount: 120,
      objectIds: [multiviewIds.ct1],
    },
    {
      seriesId: multiviewIds.studySeriesMr2,
      seriesInstanceUid: "1.2.826.0.1.3680043.10.555.1002",
      modality: "MR",
      frameOfReferenceUid: "FOR-B",
      canonicalObjectId: multiviewIds.mr2,
      instanceCount: 40,
      objectIds: [multiviewIds.mr2],
    },
    {
      seriesId: multiviewIds.studySeriesCt3,
      seriesInstanceUid: "1.2.826.0.1.3680043.10.555.1003",
      modality: "CT",
      frameOfReferenceUid: "FOR-A",
      canonicalObjectId: multiviewIds.ct3,
      instanceCount: 80,
      objectIds: [multiviewIds.ct3],
    },
    {
      seriesId: multiviewIds.studySeriesCtNoFrame,
      seriesInstanceUid: "1.2.826.0.1.3680043.10.555.1004",
      modality: "CT",
      frameOfReferenceUid: null,
      canonicalObjectId: multiviewIds.ctNoFrame,
      instanceCount: 10,
      objectIds: [multiviewIds.ctNoFrame],
    },
  ];

  const view: ExplorerView = {
    patient,
    courses: [
      {
        courseId: multiviewIds.course,
        label: "Course 1",
        intent: "curative",
        status: "active",
        objectCount: objects.length,
      },
    ],
    studies: [
      {
        studyId: multiviewIds.study,
        studyInstanceUid: "1.2.826.0.1.3680043.10.555.1000",
        studyDate: "2027-01-01T00:00:00Z",
        description: "Planning study",
        series,
      },
    ],
    objects,
    relations,
    unfiledObjectIds: [multiviewIds.ctUnanchored],
  };

  return { view, patient };
}
