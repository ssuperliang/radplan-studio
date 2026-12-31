import { supportedLocales, useLocalization, type Locale } from "../app/localization";

export function LocaleSelect() {
  const { locale, setLocale, t } = useLocalization();
  return (
    <label className="locale-select">
      <span>{t("language.label")}</span>
      <select value={locale} onChange={(event) => setLocale(event.target.value as Locale)}>
        {supportedLocales.map((supported) => (
          <option key={supported} value={supported}>
            {supported === "en" ? t("language.english") : t("language.chinese")}
          </option>
        ))}
      </select>
    </label>
  );
}
