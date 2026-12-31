import { useRef } from "react";
import { useLocalization } from "../app/localization";

/** Native modal dialog: focus trapping, Escape and accessible naming come from the platform. */
export function HelpDialog() {
  const { t } = useLocalization();
  const dialog = useRef<HTMLDialogElement>(null);

  return (
    <>
      <button type="button" className="help-button" onClick={() => dialog.current?.showModal()}>
        ? <span>{t("help.open")}</span>
      </button>
      <dialog ref={dialog} aria-labelledby="help-title">
        <h2 id="help-title">{t("help.title")}</h2>
        <p className="version-note">{t("help.version")}</p>
        <p>{t("help.body")}</p>
        <form method="dialog">
          <button type="submit" autoFocus>
            {t("help.close")}
          </button>
        </form>
      </dialog>
    </>
  );
}
