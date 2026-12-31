import { useLocalization, type MessageKey } from "../app/localization";

export function TaskPage({ titleKey, bodyKey }: { titleKey: MessageKey; bodyKey: MessageKey }) {
  const { t } = useLocalization();
  return (
    <div className="page-stack">
      <section className="page-heading">
        <h1>{t(titleKey)}</h1>
        <p>{t(bodyKey)}</p>
      </section>
      <section className="content-card">
        <span className="mode-indicator">⊙ {t("context.readonly")}</span>
        <details>
          <summary>{t("advanced.summary")}</summary>
          <p>{t("advanced.body")}</p>
        </details>
      </section>
    </div>
  );
}
