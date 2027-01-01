import { describe, expect, it } from "vitest";
import {
  addMultiViewTab,
  createMultiViewTab,
  evaluateDoseComparison,
  evaluateFrameLink,
  evaluateOverlay,
  findValidatedRegistration,
  listImageSeries,
  nextTabNumber,
  removeMultiViewTab,
  updateMultiViewTab,
} from "./multi-view";
import { createMultiViewFixture, multiviewIds } from "../test/multiViewFixtures";

describe("multi-view frame gates", () => {
  it("lists image series including unanchored ones with normalized frames", () => {
    const { view } = createMultiViewFixture();
    const options = listImageSeries(view);
    expect(options.map((option) => option.object.objectId)).toEqual([
      multiviewIds.ct1,
      multiviewIds.mr2,
      multiviewIds.ct3,
      multiviewIds.ctNoFrame,
      multiviewIds.ctUnanchored,
    ]);
    expect(options[0]!.frameOfReferenceUid).toBe("FOR-A");
    expect(options[3]!.frameOfReferenceUid).toBeNull();
    expect(options[4]!.frameOfReferenceUid).toBe("FOR-C");
  });

  it("links same-frame series and requires an explicit validated registration across frames", () => {
    const { view } = createMultiViewFixture();
    const sameFrame = evaluateFrameLink(view, multiviewIds.ct1, multiviewIds.ct3);
    expect(sameFrame.allowed).toBe(true);
    expect(sameFrame.reason).toBe("same_frame");

    const registered = evaluateFrameLink(view, multiviewIds.ct1, multiviewIds.mr2);
    expect(registered.allowed).toBe(true);
    expect(registered.reason).toBe("validated_registration");
    expect(registered.registrationObjectId).toBe(multiviewIds.regValid);
    expect(findValidatedRegistration(view, multiviewIds.ct1, multiviewIds.mr2)).toBe(multiviewIds.regValid);

    const missingFrame = evaluateFrameLink(view, multiviewIds.ct1, multiviewIds.ctNoFrame);
    expect(missingFrame.allowed).toBe(false);
    expect(missingFrame.reason).toBe("missing_frame");
  });

  it("blocks different frames without registration and ignores incomplete or unvalidated registrations", () => {
    const withoutRegistration = createMultiViewFixture({ includeRegistration: false }).view;
    const blocked = evaluateFrameLink(withoutRegistration, multiviewIds.ct1, multiviewIds.mr2);
    expect(blocked.allowed).toBe(false);
    expect(blocked.reason).toBe("requires_registration");
    expect(blocked.registrationObjectId).toBeUndefined();

    const incomplete = createMultiViewFixture({
      includeRegistration: false,
      includeIncompleteRegistration: true,
    }).view;
    expect(findValidatedRegistration(incomplete, multiviewIds.ct1, multiviewIds.mr2)).toBeNull();
    expect(evaluateFrameLink(incomplete, multiviewIds.ct1, multiviewIds.mr2).reason).toBe("requires_registration");
  });

  it("gates RTSS overlays on a validated image-series reference and the frame gate", () => {
    const { view } = createMultiViewFixture();
    const sameFrame = evaluateOverlay(view, multiviewIds.ct1, multiviewIds.rtss1);
    expect(sameFrame.allowed).toBe(true);
    expect(sameFrame.reason).toBe("same_frame");

    const registered = evaluateOverlay(view, multiviewIds.ct1, multiviewIds.rtss2);
    expect(registered.allowed).toBe(true);
    expect(registered.reason).toBe("validated_registration");
    expect(registered.registrationObjectId).toBe(multiviewIds.regValid);
    expect(registered.referencedSeriesObjectId).toBe(multiviewIds.mr2);

    const withoutRegistration = createMultiViewFixture({ includeRegistration: false }).view;
    const blocked = evaluateOverlay(withoutRegistration, multiviewIds.ct1, multiviewIds.rtss2);
    expect(blocked.allowed).toBe(false);
    expect(blocked.reason).toBe("requires_registration");

    expect(evaluateOverlay(view, multiviewIds.ct1, multiviewIds.rtssNoRef).reason).toBe("missing_reference");
    expect(evaluateOverlay(view, multiviewIds.ct1, multiviewIds.rtssUnvalidated).reason).toBe("unvalidated_reference");
    expect(evaluateOverlay(view, null, multiviewIds.rtss1).reason).toBe("missing_reference");
  });

  it("gates dose comparison by frame and explicit validated registration", () => {
    const { view } = createMultiViewFixture();
    const sameFrame = evaluateDoseComparison(view, multiviewIds.dose1, multiviewIds.dose3);
    expect(sameFrame.allowed).toBe(true);
    expect(sameFrame.reason).toBe("same_frame");

    const registered = evaluateDoseComparison(view, multiviewIds.dose1, multiviewIds.dose2);
    expect(registered.allowed).toBe(true);
    expect(registered.reason).toBe("validated_registration");
    expect(registered.registrationObjectId).toBe(multiviewIds.regValid);

    const withoutRegistration = createMultiViewFixture({ includeRegistration: false }).view;
    const blocked = evaluateDoseComparison(withoutRegistration, multiviewIds.dose1, multiviewIds.dose2);
    expect(blocked.allowed).toBe(false);
    expect(blocked.reason).toBe("requires_registration");

    const missingFrame = evaluateDoseComparison(view, multiviewIds.dose1, multiviewIds.doseNoFrame);
    expect(missingFrame.allowed).toBe(false);
    expect(missingFrame.reason).toBe("missing_frame");
  });
});

describe("multi-view tab state helpers", () => {
  it("adds, updates and removes tabs without losing other tab state", () => {
    const first = createMultiViewTab(1, "tab-1", "View 1", multiviewIds.ct1);
    let tabs = [first];
    expect(nextTabNumber(tabs)).toBe(2);

    tabs = addMultiViewTab(tabs, "View");
    expect(tabs).toHaveLength(2);
    expect(tabs[1]!.id).toBe("tab-2");
    expect(tabs[1]!.title).toBe("View 2");

    tabs = updateMultiViewTab(tabs, "tab-2", {
      layout: "mpr",
      primarySeriesObjectId: multiviewIds.mr2,
      crosshair: { xMm: 12, yMm: -3, zMm: 4.5 },
    });
    expect(tabs[0]!.layout).toBe("single");
    expect(tabs[0]!.primarySeriesObjectId).toBe(multiviewIds.ct1);
    expect(tabs[1]!.layout).toBe("mpr");
    expect(tabs[1]!.crosshair).toEqual({ xMm: 12, yMm: -3, zMm: 4.5 });

    tabs = removeMultiViewTab(tabs, "tab-2");
    expect(tabs.map((tab) => tab.id)).toEqual(["tab-1"]);
    expect(removeMultiViewTab(tabs, "tab-1")).toHaveLength(1);
  });
});
