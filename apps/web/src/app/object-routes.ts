import type { MessageKey } from "./localization";

/** Presentation intents supported by object-centric routing (F2.4 T2.4.2). */
export type DisplayKind = "image" | "contour" | "plan" | "dose" | "registration" | "object";

const DISPLAY_BY_OBJECT_KIND: Record<string, DisplayKind> = {
  ImageSeries: "image",
  ImageVolume: "image",
  StructureSet: "contour",
  Plan: "plan",
  Prescription: "plan",
  BeamSet: "plan",
  Dose: "dose",
  Registration: "registration",
};

/** Maps a canonical object kind onto the display opened by a direct action. */
export function displayForObjectKind(kind: string): DisplayKind {
  return DISPLAY_BY_OBJECT_KIND[kind] ?? "object";
}

/** Stable deep-link route to an object without pinning a revision. */
export function objectPath(patientId: string, objectId: string): string {
  return `/patients/${encodeURIComponent(patientId)}/objects/${encodeURIComponent(objectId)}`;
}

/** Stable deep-link route pinning an exact immutable revision of the object. */
export function revisionPath(patientId: string, objectId: string, revisionId: string): string {
  return `${objectPath(patientId, objectId)}/revisions/${encodeURIComponent(revisionId)}`;
}

/** Label key of the direct open action for each supported display. */
export function openActionKeyForKind(kind: string): MessageKey {
  switch (displayForObjectKind(kind)) {
    case "image":
      return "explorer.openImageDisplay";
    case "contour":
      return "explorer.openContourDisplay";
    case "plan":
      return "explorer.openPlanDisplay";
    case "dose":
      return "explorer.openDoseDisplay";
    case "registration":
      return "explorer.openRegistrationDisplay";
    default:
      return "explorer.openObject";
  }
}

/** Label key of the display surface / intent for each supported display. */
export function displayLabelKey(display: DisplayKind): MessageKey {
  switch (display) {
    case "image":
      return "object.display.image";
    case "contour":
      return "object.display.contour";
    case "plan":
      return "object.display.plan";
    case "dose":
      return "object.display.dose";
    case "registration":
      return "object.display.registration";
    default:
      return "object.display.object";
  }
}
