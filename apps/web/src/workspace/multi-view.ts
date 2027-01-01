import type { components } from "@radplan/contracts-client";

export type ExplorerView = components["schemas"]["PatientExplorerView"];
export type ExplorerObject = components["schemas"]["ExplorerObject"];
export type ExplorerRelation = components["schemas"]["ExplorerRelation"];
export type ExplorerSeries = components["schemas"]["ExplorerSeries"];
export type ExplorerWarning = components["schemas"]["ExplorerWarning"];

/** Reason a frame gate allows or blocks linking/overlay/comparison (F2.4 T2.4.3). */
export type FrameGateReason =
  | "same_frame"
  | "validated_registration"
  | "requires_registration"
  | "missing_frame"
  | "missing_reference"
  | "unvalidated_reference";

export interface FrameGateResult {
  allowed: boolean;
  reason: FrameGateReason;
  registrationObjectId?: string;
  referencedSeriesObjectId?: string;
  frameA?: string | null;
  frameB?: string | null;
}

export interface SeriesOption {
  series: ExplorerSeries;
  object: ExplorerObject;
  frameOfReferenceUid: string | null;
}

export type MultiViewLayout = "single" | "side_by_side" | "mpr" | "dose_compare";

export interface Crosshair {
  /** Patient coordinates in millimetres. */
  xMm: number;
  yMm: number;
  zMm: number;
}

export interface MultiViewTab {
  id: string;
  title: string;
  layout: MultiViewLayout;
  primarySeriesObjectId: string | null;
  secondarySeriesObjectId: string | null;
  linked: boolean;
  crosshair: Crosshair;
  overlayObjectIds: string[];
  doseObjectIds: string[];
}

export const DEFAULT_CROSSHAIR: Crosshair = { xMm: 0, yMm: 0, zMm: 0 };

/** Creates one tab with local state (viewport position, overlays, selections). */
export function createMultiViewTab(index: number, id = `tab-${index}`, title = `View ${index}`, primarySeriesObjectId: string | null = null): MultiViewTab {
  return {
    id,
    title,
    layout: "single",
    primarySeriesObjectId,
    secondarySeriesObjectId: null,
    linked: false,
    crosshair: { ...DEFAULT_CROSSHAIR },
    overlayObjectIds: [],
    doseObjectIds: [],
  };
}

export function nextTabNumber(tabs: readonly MultiViewTab[]): number {
  let max = 0;
  for (const tab of tabs) {
    const match = /^tab-(\d+)$/.exec(tab.id);
    if (match) max = Math.max(max, Number(match[1]));
  }
  return max + 1;
}

/** Adds a tab, preserving the state of existing tabs. */
export function addMultiViewTab(tabs: readonly MultiViewTab[], titlePrefix = "View"): MultiViewTab[] {
  const next = nextTabNumber(tabs);
  return [...tabs, createMultiViewTab(next, `tab-${next}`, `${titlePrefix} ${next}`)];
}

/** Removes a tab unless it is the last remaining one. */
export function removeMultiViewTab(tabs: readonly MultiViewTab[], tabId: string): MultiViewTab[] {
  if (tabs.length <= 1) return [...tabs];
  return tabs.filter((tab) => tab.id !== tabId);
}

export function updateMultiViewTab(
  tabs: readonly MultiViewTab[],
  tabId: string,
  patch: Partial<Omit<MultiViewTab, "id">>,
): MultiViewTab[] {
  return tabs.map((tab) => (tab.id === tabId ? { ...tab, ...patch } : tab));
}

function objectsById(view: ExplorerView): Map<string, ExplorerObject> {
  return new Map<string, ExplorerObject>(view.objects.map((object: ExplorerObject) => [object.objectId, object]));
}

/** Image-series objects anchored to studies/series, in explorer order. */
export function listImageSeries(view: ExplorerView): SeriesOption[] {
  const byId = objectsById(view);
  const options: SeriesOption[] = [];
  const seen = new Set<string>();
  for (const study of view.studies) {
    for (const series of study.series) {
      const objectId =
        series.objectIds.find((id: string) => byId.get(id)?.kind === "ImageSeries") ?? series.canonicalObjectId ?? undefined;
      if (!objectId || seen.has(objectId)) continue;
      const object = byId.get(objectId);
      if (!object || object.kind !== "ImageSeries") continue;
      seen.add(objectId);
      options.push({
        series,
        object,
        frameOfReferenceUid: normalizeFrame(series.frameOfReferenceUid ?? object.frameOfReferenceUid),
      });
    }
  }
  // Image-series objects that carry no study/series anchor stay selectable through their own frame.
  for (const object of view.objects) {
    if (object.kind !== "ImageSeries" || seen.has(object.objectId)) continue;
    seen.add(object.objectId);
    options.push({
      series: {
        seriesId: object.objectId,
        seriesInstanceUid: object.dicomUid ?? object.objectId,
        modality: "Image",
        frameOfReferenceUid: normalizeFrame(object.frameOfReferenceUid),
        canonicalObjectId: object.objectId,
        instanceCount: 0,
        objectIds: [object.objectId],
      },
      object,
      frameOfReferenceUid: normalizeFrame(object.frameOfReferenceUid),
    });
  }
  return options;
}

function normalizeFrame(frame: string | null | undefined): string | null {
  return frame && frame.trim().length > 0 ? frame : null;
}

/** Frame of reference of an image-series object (series anchor first, object badge fallback). */
export function frameOfSeries(view: ExplorerView, seriesObjectId: string): string | null {
  const option = listImageSeries(view).find((item) => item.object.objectId === seriesObjectId);
  return option?.frameOfReferenceUid ?? null;
}

/**
 * Explicit validated registration connecting two image-series objects. Requires a Registration
 * object with validated `RegistrationLinksSeries` edges to both series and no incomplete/invalid
 * registration warnings; alignment is never inferred from UIDs, names or visual similarity.
 */
export function findValidatedRegistration(
  view: ExplorerView,
  seriesObjectIdA: string,
  seriesObjectIdB: string,
): string | null {
  if (seriesObjectIdA === seriesObjectIdB) return null;
  const byId = objectsById(view);
  for (const candidate of view.objects) {
    if (candidate.kind !== "Registration") continue;
    if (
      candidate.warnings.some(
        (warning: ExplorerWarning) =>
          warning.severity === "error" ||
          warning.code === "explorer.incomplete_registration" ||
          warning.code === "explorer.unresolved_reference" ||
          warning.code === "explorer.invalid_reference",
      )
    ) {
      continue;
    }
    const linkedSeries = new Set<string>();
    for (const relation of view.relations) {
      if (relation.relationType !== "RegistrationLinksSeries") continue;
      if (relation.validationState !== "validated") continue;
      if (relation.sourceObjectId !== candidate.objectId && relation.targetObjectId !== candidate.objectId) continue;
      const otherId = relation.sourceObjectId === candidate.objectId ? relation.targetObjectId : relation.sourceObjectId;
      if (byId.get(otherId)?.kind === "ImageSeries") linkedSeries.add(otherId);
    }
    if (linkedSeries.has(seriesObjectIdA) && linkedSeries.has(seriesObjectIdB)) {
      return candidate.objectId;
    }
  }
  return null;
}

/**
 * Frame gate for linking two series / overlaying / comparing datasets. Equal frames link
 * directly; different frames require an explicit validated registration; a missing frame blocks
 * the link (never inferred).
 */
export function evaluateFrameLink(view: ExplorerView, seriesObjectIdA: string, seriesObjectIdB: string): FrameGateResult {
  const frameA = frameOfSeries(view, seriesObjectIdA);
  const frameB = frameOfSeries(view, seriesObjectIdB);
  if (!frameA || !frameB) {
    return { allowed: false, reason: "missing_frame", frameA, frameB };
  }
  if (frameA === frameB) {
    return { allowed: true, reason: "same_frame", frameA, frameB };
  }
  const registrationObjectId = findValidatedRegistration(view, seriesObjectIdA, seriesObjectIdB);
  if (registrationObjectId) {
    return { allowed: true, reason: "validated_registration", registrationObjectId, frameA, frameB };
  }
  return { allowed: false, reason: "requires_registration", frameA, frameB };
}

/**
 * Overlay gate for one RTSS object on the active base image series: the structure set must carry
 * a validated `ContourReferencesImageSeries` reference, and the referenced series must satisfy
 * the frame gate against the base series.
 */
export function evaluateOverlay(view: ExplorerView, baseSeriesObjectId: string | null, rtssObjectId: string): FrameGateResult {
  if (!baseSeriesObjectId) {
    return { allowed: false, reason: "missing_reference" };
  }
  const references = view.relations.filter(
    (relation: ExplorerRelation) =>
      relation.sourceObjectId === rtssObjectId && relation.relationType === "ContourReferencesImageSeries",
  );
  const validated = references.find((relation: ExplorerRelation) => relation.validationState === "validated");
  if (!validated) {
    return {
      allowed: false,
      reason: references.length === 0 ? "missing_reference" : "unvalidated_reference",
    };
  }
  const gate = evaluateFrameLink(view, baseSeriesObjectId, validated.targetObjectId);
  return { ...gate, referencedSeriesObjectId: validated.targetObjectId };
}

/**
 * Dose comparison gate: two doses in the same frame compare directly; different frames need an
 * explicit validated registration covering both frames; missing frames never compare.
 */
export function evaluateDoseComparison(view: ExplorerView, doseObjectIdA: string, doseObjectIdB: string): FrameGateResult {
  const byId = objectsById(view);
  const doseA = byId.get(doseObjectIdA);
  const doseB = byId.get(doseObjectIdB);
  const frameA = normalizeFrame(doseA?.frameOfReferenceUid);
  const frameB = normalizeFrame(doseB?.frameOfReferenceUid);
  if (!frameA || !frameB) {
    return { allowed: false, reason: "missing_frame", frameA, frameB };
  }
  if (frameA === frameB) {
    return { allowed: true, reason: "same_frame", frameA, frameB };
  }
  // Search an explicit validated registration whose linked series cover both dose frames.
  for (const candidate of view.objects) {
    if (candidate.kind !== "Registration") continue;
    if (
      candidate.warnings.some(
        (warning: ExplorerWarning) =>
          warning.severity === "error" ||
          warning.code === "explorer.incomplete_registration" ||
          warning.code === "explorer.unresolved_reference" ||
          warning.code === "explorer.invalid_reference",
      )
    ) {
      continue;
    }
    const linked: string[] = [];
    for (const relation of view.relations) {
      if (relation.relationType !== "RegistrationLinksSeries" || relation.validationState !== "validated") continue;
      if (relation.sourceObjectId !== candidate.objectId && relation.targetObjectId !== candidate.objectId) continue;
      const otherId = relation.sourceObjectId === candidate.objectId ? relation.targetObjectId : relation.sourceObjectId;
      if (byId.get(otherId)?.kind === "ImageSeries") linked.push(otherId);
    }
    const covered = new Set(
      linked
        .map((id) => frameOfSeries(view, id))
        .filter((frame): frame is string => frame !== null),
    );
    if (covered.has(frameA) && covered.has(frameB)) {
      return {
        allowed: true,
        reason: "validated_registration",
        registrationObjectId: candidate.objectId,
        frameA,
        frameB,
      };
    }
  }
  return { allowed: false, reason: "requires_registration", frameA, frameB };
}
