import { Link } from "react-router-dom";
import { useLocalization } from "../app/localization";
import { CapabilityPanel } from "../components/CapabilityPanel";
import { ImportStatusPanel } from "../components/ImportStatusPanel";
import { SessionAccessPanel } from "../components/SessionAccessPanel";
import { useConnection } from "../connection/ConnectionContext";

export function WorkspacePage() {
  const { t } = useLocalization();
  const { profile } = useConnection();
  const serverUrl = profile?.serverUrl ?? import.meta.env.VITE_RADPLAN_SERVER_URL ?? "";
  return (
    <div className="page-stack">
      <section className="page-heading">
        <p className="eyebrow">TPS-FR-168/169</p>
        <h1>{t("workspace.title")}</h1>
        <p>{t("workspace.subtitle")}</p>
        <p className="connection-summary">
          {profile ? `Connected profile: ${profile.name} · ${profile.serverUrl}` : "Demonstration mode · not connected to a clinical server"}
        </p>
        <Link className="primary-action" to="/contour">
          {t("workspace.next")} →
        </Link>
      </section>
      <section className="content-card" aria-labelledby="capabilities-title">
        <h2 id="capabilities-title">{t("workspace.capabilities")}</h2>
        <CapabilityPanel serverUrl={serverUrl} />
      </section>
      <section className="content-card" aria-labelledby="session-title">
        <h2 id="session-title">{t("session.title")}</h2>
        <SessionAccessPanel serverUrl={serverUrl} />
      </section>
      <section className="content-card" aria-labelledby="import-status-title">
        <h2 id="import-status-title">Import status</h2>
        <ImportStatusPanel serverUrl={serverUrl} />
      </section>
    </div>
  );
}
