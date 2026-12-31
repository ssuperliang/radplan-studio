import { describe, expect, it } from "vitest";
import { isEditableTarget, shortcutIndex, taskRoutes } from "./navigation";

describe("shared keyboard navigation", () => {
  it("maps Alt+1 through Alt+6 to stable task routes", () => {
    expect(taskRoutes).toHaveLength(6);
    expect(shortcutIndex({ altKey: true, ctrlKey: false, metaKey: false, key: "3" })).toBe(2);
    expect(taskRoutes[shortcutIndex({ altKey: true, ctrlKey: false, metaKey: false, key: "6" })!]?.path).toBe("/settings");
  });

  it("ignores modified or non-task keys", () => {
    expect(shortcutIndex({ altKey: false, ctrlKey: false, metaKey: false, key: "1" })).toBeNull();
    expect(shortcutIndex({ altKey: true, ctrlKey: true, metaKey: false, key: "1" })).toBeNull();
    expect(shortcutIndex({ altKey: true, ctrlKey: false, metaKey: true, key: "1" })).toBeNull();
    expect(shortcutIndex({ altKey: true, ctrlKey: false, metaKey: false, key: "9" })).toBeNull();
  });

  it("does not intercept typing in editable controls", () => {
    expect(isEditableTarget(document.createElement("input"))).toBe(true);
    expect(isEditableTarget(document.createElement("textarea"))).toBe(true);
    expect(isEditableTarget(document.createElement("select"))).toBe(true);
    expect(isEditableTarget(document.createElement("button"))).toBe(false);
  });
});
