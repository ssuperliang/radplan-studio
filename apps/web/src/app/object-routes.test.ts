import { describe, expect, it } from "vitest";
import {
  displayForObjectKind,
  displayLabelKey,
  objectPath,
  openActionKeyForKind,
  revisionPath,
} from "./object-routes";

describe("object-centric routing helpers", () => {
  it("maps each supported object kind onto its display intent", () => {
    expect(displayForObjectKind("ImageSeries")).toBe("image");
    expect(displayForObjectKind("ImageVolume")).toBe("image");
    expect(displayForObjectKind("StructureSet")).toBe("contour");
    expect(displayForObjectKind("Plan")).toBe("plan");
    expect(displayForObjectKind("Dose")).toBe("dose");
    expect(displayForObjectKind("Registration")).toBe("registration");
    expect(displayForObjectKind("MachineModel")).toBe("object");
    expect(openActionKeyForKind("ImageSeries")).toBe("explorer.openImageDisplay");
    expect(openActionKeyForKind("StructureSet")).toBe("explorer.openContourDisplay");
    expect(openActionKeyForKind("Plan")).toBe("explorer.openPlanDisplay");
    expect(openActionKeyForKind("Dose")).toBe("explorer.openDoseDisplay");
    expect(openActionKeyForKind("Registration")).toBe("explorer.openRegistrationDisplay");
    expect(openActionKeyForKind("MachineModel")).toBe("explorer.openObject");
    expect(displayLabelKey("image")).toBe("object.display.image");
    expect(displayLabelKey("object")).toBe("object.display.object");
  });

  it("builds stable object and revision routes with encoded identifiers", () => {
    expect(objectPath("p-1", "o-1")).toBe("/patients/p-1/objects/o-1");
    expect(revisionPath("p-1", "o-1", "r-1")).toBe("/patients/p-1/objects/o-1/revisions/r-1");
    expect(revisionPath("p 1", "o/1", "r?1")).toBe("/patients/p%201/objects/o%2F1/revisions/r%3F1");
  });
});
