import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it } from "vitest";
import { formatClinicalNumber, LocalizationProvider } from "./localization";
import { LocaleSelect } from "../components/LocaleSelect";

describe("localization skeleton", () => {
  it("switches visible labels and the document language", async () => {
    const user = userEvent.setup();
    render(
      <LocalizationProvider>
        <LocaleSelect />
      </LocalizationProvider>,
    );

    await user.selectOptions(screen.getByRole("combobox", { name: "Language" }), "zh-CN");
    expect(screen.getByText("语言")).toBeInTheDocument();
    expect(document.documentElement.lang).toBe("zh-CN");
  });

  it("formats clinical values with explicit units and a stable decimal separator", () => {
    expect(formatClinicalNumber(60, "Gy")).toBe("60.00 Gy");
    expect(formatClinicalNumber(1.5, "cm", 1)).toBe("1.5 cm");
    expect(() => formatClinicalNumber(Number.NaN, "Gy")).toThrow(RangeError);
  });
});
