import { useSearchParams } from "react-router-dom";
import { useLocalization } from "../app/localization";
import { PatientExplorerPanel } from "../components/PatientExplorerPanel";
import { PatientSearchPanel } from "../components/PatientSearchPanel";
import { useConnection } from "../connection/ConnectionContext";

/** Patient worklist entry (F2.4 T2.4.1): the explorer uses the server's canonical projection. */
export function PatientsPage() {
  const { t } = useLocalization();
  const { profile } = useConnection();
  const [searchParams] = useSearchParams();
  const serverUrl = profile?.serverUrl ?? import.meta.env.VITE_RADPLAN_SERVER_URL ?? "";
  const initialPatientId = searchParams.get("patient") ?? undefined;
  return (
    <div className="page-stack">
      <section className="page-heading">
        <p className="eyebrow">TPS-FR-002 · TPS-FR-168</p>
        <h1>{t("patients.title")}</h1>
        <p>{t("patients.subtitle")}</p>
      </section>
      <section className="content-card" aria-label={t("search.heading")}>
        <h2>{t("search.heading")}</h2>
        <PatientSearchPanel serverUrl={serverUrl} />
      </section>
      <section className="content-card" aria-label={t("patients.explorerLabel")}>
        <PatientExplorerPanel serverUrl={serverUrl} initialPatientId={initialPatientId} />
      </section>
    </div>
  );
}
