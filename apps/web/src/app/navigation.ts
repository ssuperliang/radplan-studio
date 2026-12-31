import type { MessageKey } from "./localization";

export interface TaskRoute {
  path: string;
  labelKey: MessageKey;
  shortcut: string;
}

/** Ordered clinical tasks; Alt+number shortcuts are shared by browser and desktop shells. */
export const taskRoutes: readonly TaskRoute[] = [
  { path: "/", labelKey: "nav.workspace", shortcut: "Alt+1" },
  { path: "/patients", labelKey: "nav.patients", shortcut: "Alt+2" },
  { path: "/contour", labelKey: "nav.contour", shortcut: "Alt+3" },
  { path: "/plan", labelKey: "nav.plan", shortcut: "Alt+4" },
  { path: "/review", labelKey: "nav.review", shortcut: "Alt+5" },
  { path: "/settings", labelKey: "nav.settings", shortcut: "Alt+6" },
] as const;

export function isEditableTarget(target: EventTarget | null): boolean {
  return (
    target instanceof HTMLElement &&
    (target.isContentEditable || ["INPUT", "TEXTAREA", "SELECT"].includes(target.tagName))
  );
}

export function shortcutIndex(event: Pick<KeyboardEvent, "altKey" | "ctrlKey" | "metaKey" | "key">): number | null {
  if (!event.altKey || event.ctrlKey || event.metaKey || !/^[1-6]$/.test(event.key)) return null;
  return Number(event.key) - 1;
}
