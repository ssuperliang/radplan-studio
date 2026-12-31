import { useEffect } from "react";
import { NavLink, useNavigate } from "react-router-dom";
import { isEditableTarget, shortcutIndex, taskRoutes } from "../app/navigation";
import { useLocalization } from "../app/localization";

export function TaskNavigation() {
  const { t } = useLocalization();
  const navigate = useNavigate();

  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (isEditableTarget(event.target)) return;
      const index = shortcutIndex(event);
      const route = index === null ? undefined : taskRoutes[index];
      if (!route) return;
      event.preventDefault();
      navigate(route.path);
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [navigate]);

  return (
    <nav className="task-navigation" aria-label={t("nav.label")}>
      {taskRoutes.map((route) => (
        <NavLink
          key={route.path}
          to={route.path}
          end={route.path === "/"}
          aria-keyshortcuts={route.shortcut}
          title={`${t(route.labelKey)} (${route.shortcut})`}
          className={({ isActive }) => (isActive ? "active" : undefined)}
        >
          {t(route.labelKey)}
          <kbd>{route.shortcut.replace("Alt+", "⌥")}</kbd>
        </NavLink>
      ))}
    </nav>
  );
}
