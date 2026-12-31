import type { PatientContext } from "../app/patient-context";
import { useLocalization } from "../app/localization";

export function PatientContextHeader({ context }: { context: PatientContext }) {
  const { t } = useLocalization();
  const fields = [
    [t("context.course"), context.course],
    [t("context.prescription"), context.prescription],
    [t("context.revision"), context.planRevision],
    [t("context.approval"), context.approvalState === "draft" ? `Draft · ${t("context.readonly")}` : context.approvalState],
    [t("context.machine"), context.machine],
  ] as const;

  return (
    <section className="patient-context" aria-label={t("context.patient")} data-testid="patient-context">
      <div className="patient-identity">
        <span className="patient-name">{context.patientName}</span>
        <code>{context.patientId}</code>
        {context.demonstration ? <span className="status-badge">ⓘ {t("status.demo")}</span> : null}
      </div>
      <dl>
        {fields.map(([label, value]) => (
          <div key={label}>
            <dt>{label}</dt>
            <dd>{value}</dd>
          </div>
        ))}
      </dl>
    </section>
  );
}
