export interface PatientContext {
  patientName: string;
  patientId: string;
  course: string;
  prescription: string;
  planRevision: string;
  approvalState: "draft" | "approved" | "none";
  machine: string;
  readOnly: boolean;
  demonstration: boolean;
}

/**
 * Demonstration-only context used until the canonical patient/course contracts land in F2.1.
 * It is never submitted to the API and must not be mistaken for a clinical selection.
 */
export const demonstrationPatientContext: PatientContext = {
  patientName: "Demo Patient",
  patientId: "DEMO-001",
  course: "C1 · demonstration",
  prescription: "60.00 Gy / 30 fx",
  planRevision: "P1 · r0",
  approvalState: "draft",
  machine: "Linac A (demo)",
  readOnly: true,
  demonstration: true,
};
