import { Link, Outlet } from "react-router-dom";
import { useLocalization } from "./localization";
import { demonstrationPatientContext } from "./patient-context";
import { HelpDialog } from "../components/HelpDialog";
import { LocaleSelect } from "../components/LocaleSelect";
import { PatientContextHeader } from "../components/PatientContextHeader";
import { TaskNavigation } from "../components/TaskNavigation";

export function AppShell() {
  const { t } = useLocalization();
  return (
    <div className="app-shell">
      <a className="skip-link" href="#main-content">
        Skip to main content
      </a>
      <header className="product-header">
        <Link to="/" className="product-name">
          <span className="product-mark" aria-hidden="true">R</span>
          {t("app.name")}
        </Link>
        <span className="demo-banner">{t("app.demo")}</span>
        <Link to="/connect" className="connection-link">Connection</Link>
        <LocaleSelect />
        <HelpDialog />
      </header>
      <PatientContextHeader context={demonstrationPatientContext} />
      <TaskNavigation />
      <main id="main-content" tabIndex={-1}>
        <Outlet />
      </main>
      <footer>RadPlan Studio 0.1.0 · demonstration software · not for clinical use</footer>
    </div>
  );
}
