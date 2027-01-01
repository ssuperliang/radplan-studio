import { describe, expect, it } from "vitest";
import {
  canPerformClinicalAction,
  evaluateCachedReference,
  type CachedReferenceInput,
  type ClinicalActionGateInput,
  type ConnectivityMode,
  type RevisionFreshnessItem,
  type RevisionFreshnessState,
} from "./offline-state";

function item(state: RevisionFreshnessState): RevisionFreshnessItem {
  return {
    itemId: "x",
    objectId: "11111111-1111-4111-8111-111111111111",
    revisionId: "22222222-2222-4222-8222-222222222222",
    state,
    isApproved: state === "current_approved" || state === "superseded" || state === "stale",
    isCurrentApproved: state === "current_approved",
    isDependencyStale: state === "stale",
    tokenMatches: state !== "token_mismatch",
    isSafeAsCurrent: state === "current_approved",
    actionCode: "none",
    diagnostic: "oracle input",
  };
}

function refInput(overrides: Partial<CachedReferenceInput>): CachedReferenceInput {
  return { connectivity: "online", downtimeReadOnly: false, server: item("current_approved"), ...overrides };
}

function gateInput(overrides: Partial<ClinicalActionGateInput>): ClinicalActionGateInput {
  return {
    action: "approve",
    connectivity: "online",
    downtimeReadOnly: false,
    permissions: ["plan.read", "plan.approve"],
    targetState: "draft",
    serverVerifiedRevisionToken: "tok-2",
    viewedRevisionToken: "tok-2",
    hasUnsyncedLocalEdits: false,
    ...overrides,
  };
}

describe("T2.5.4 offline and stale cache rules (independent specification oracle)", () => {
  it("never marks cached references usable as current unless online, non-downtime and freshly verified current_approved", () => {
    expect(evaluateCachedReference(refInput({}))).toMatchObject({
      isUsableAsCurrent: true,
      classification: "current_approved_verified",
    });

    const nonUsableCases: Partial<CachedReferenceInput>[] = [
      { connectivity: "offline" },
      { connectivity: "unknown" },
      { connectivity: "degraded_read_only" },
      { downtimeReadOnly: true },
      { connectivity: "unknown", server: null },
      { server: null },
      { server: item("stale") },
      { server: item("superseded") },
      { server: item("draft") },
      { server: item("in_review") },
      { server: item("token_mismatch") },
      { server: item("cross_object_mismatch") },
      { server: item("revision_missing") },
      { server: item("object_missing") },
      { accessRevoked: true },
    ];
    for (const overrides of nonUsableCases) {
      const result = evaluateCachedReference(refInput(overrides));
      expect(result.isUsableAsCurrent, JSON.stringify(overrides)).toBe(false);
    }
  });

  it("flags access revocation for cache purge even when cached item was previously current approved", () => {
    const result = evaluateCachedReference(refInput({ accessRevoked: true, connectivity: "offline" }));
    expect(result.classification).toBe("access_revoked");
    expect(result.cacheAction).toBe("purge_local_cache");
  });

  it("keeps specific stale/draft diagnostics ahead of generic offline labels", () => {
    const staleOffline = evaluateCachedReference(refInput({ connectivity: "offline", server: item("stale") }));
    expect(staleOffline.labelKey).toBe("offline.labelStale");
    expect(staleOffline.cacheAction).toBe("do_not_use_stale");

    const draftOnline = evaluateCachedReference(refInput({ server: item("draft") }));
    expect(draftOnline.labelKey).toBe("offline.labelDraft");
    expect(draftOnline.isUsableAsCurrent).toBe(false);
  });

  it("blocks offline approval under every connectivity mode other than online", () => {
    for (const mode of ["offline", "unknown", "degraded_read_only"] as ConnectivityMode[]) {
      const decision = canPerformClinicalAction(gateInput({ connectivity: mode }));
      expect(decision.allowed).toBe(false);
      expect(decision.reasonKey).toBeTruthy();
    }
  });

  it("blocks approval in downtime mode, without permission, or on wrong/unverified target", () => {
    expect(canPerformClinicalAction(gateInput({ downtimeReadOnly: true }))).toMatchObject({
      allowed: false,
      reasonKey: "offline.reasonDowntime",
    });
    // Planner role has plan.edit but never plan.approve (separation of duties).
    expect(canPerformClinicalAction(gateInput({ permissions: ["plan.read", "plan.edit"] }))).toMatchObject({
      allowed: false,
      reasonKey: "offline.reasonPermission",
    });
    expect(canPerformClinicalAction(gateInput({ targetState: null })).reasonKey).toBe("offline.reasonUnverified");
    expect(canPerformClinicalAction(gateInput({ targetState: "stale" })).reasonKey).toBe("offline.reasonTargetNotApprovable");
    expect(canPerformClinicalAction(gateInput({ targetState: "current_approved" })).reasonKey).toBe("offline.reasonTargetNotApprovable");
    expect(canPerformClinicalAction(gateInput({ serverVerifiedRevisionToken: "tok-3" })).reasonKey)
      .toBe("offline.reasonRevisionViewMismatch");
    expect(canPerformClinicalAction(gateInput({ serverVerifiedRevisionToken: null })).reasonKey)
      .toBe("offline.reasonRevisionViewMismatch");
    expect(canPerformClinicalAction(gateInput({ hasUnsyncedLocalEdits: true })).reasonKey)
      .toBe("offline.reasonUnsyncedLocalEdits");
  });

  it("allows online verified approval on exact matching draft token for authorized physician", () => {
    expect(canPerformClinicalAction(gateInput({}))).toEqual({ allowed: true, reasonKey: null });
    expect(canPerformClinicalAction(gateInput({ action: "edit_draft", connectivity: "offline", permissions: ["plan.edit"] })).allowed)
      .toBe(false);
    expect(canPerformClinicalAction(gateInput({ action: "edit_draft", downtimeReadOnly: true, permissions: ["plan.edit"] })).reasonKey)
      .toBe("offline.reasonDowntime");
  });
});
