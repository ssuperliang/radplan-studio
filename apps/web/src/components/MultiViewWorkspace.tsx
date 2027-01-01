import { useMemo, useState } from "react";
import { useLocalization, type MessageKey } from "../app/localization";
import {
  addMultiViewTab,
  createMultiViewTab,
  evaluateDoseComparison,
  evaluateFrameLink,
  evaluateOverlay,
  listImageSeries,
  removeMultiViewTab,
  updateMultiViewTab,
  type ExplorerObject,
  type ExplorerView,
  type FrameGateResult,
  type MultiViewLayout,
  type MultiViewTab,
  type SeriesOption,
} from "../workspace/multi-view";

const FRAME_REASON_KEYS: Record<FrameGateResult["reason"], MessageKey> = {
  same_frame: "multiview.frameSame",
  validated_registration: "multiview.frameValidatedRegistration",
  requires_registration: "multiview.frameRequiresRegistration",
  missing_frame: "multiview.frameMissingGate",
  missing_reference: "multiview.missingImageReference",
  unvalidated_reference: "multiview.unvalidatedImageReference",
};

const LAYOUTS: { value: MultiViewLayout; key: MessageKey }[] = [
  { value: "single", key: "multiview.layout.single" },
  { value: "side_by_side", key: "multiview.layout.sideBySide" },
  { value: "mpr", key: "multiview.layout.mpr" },
  { value: "dose_compare", key: "multiview.layout.doseCompare" },
];

function formatCrosshair(xMm: number, yMm: number, zMm: number): string {
  return `X ${xMm} mm · Y ${yMm} mm · Z ${zMm} mm`;
}

function CoordinateReadout({ xMm, yMm, zMm }: { xMm: number; yMm: number; zMm: number }) {
  return <span data-testid="crosshair-coordinate">{formatCrosshair(xMm, yMm, zMm)}</span>;
}

/**
 * Multi-view workspace (F2.4 T2.4.3). Tabs keep independent local view state; layouts cover
 * single view, side-by-side series, linked MPR (three planes sharing one patient coordinate in
 * mm) and dose comparison; multiple RTSS overlays carry source and revision identity. Frames
 * differing between datasets require an explicit validated registration — alignment is never
 * inferred from UIDs or visual similarity. Rendering itself belongs to the F3.1 display pipeline;
 * this view pins datasets, frames, revisions and link state without fabricating clinical content.
 */
export interface MultiViewWorkspaceBinding {
  tabs: MultiViewTab[];
  activeTabId: string;
  onTabsChange: (tabs: MultiViewTab[], activeTabId: string) => void;
}

export function MultiViewWorkspace({ view, binding }: { view: ExplorerView; binding?: MultiViewWorkspaceBinding }) {
  const { t } = useLocalization();
  const seriesOptions = useMemo(() => listImageSeries(view), [view]);
  const rtssObjects = useMemo(
    () => view.objects.filter((object: ExplorerObject) => object.kind === "StructureSet"),
    [view],
  );
  const doseObjects = useMemo(
    () => view.objects.filter((object: ExplorerObject) => object.kind === "Dose"),
    [view],
  );
  const objectsById = useMemo(
    () => new Map<string, ExplorerObject>(view.objects.map((object: ExplorerObject) => [object.objectId, object])),
    [view],
  );
  const [localTabs, setLocalTabs] = useState<MultiViewTab[]>(() => [
    createMultiViewTab(1, "tab-1", `${t("multiview.tab")} 1`, seriesOptions[0]?.object.objectId ?? null),
  ]);
  const [localActiveTabId, setLocalActiveTabId] = useState("tab-1");
  const tabs = binding?.tabs ?? localTabs;
  const activeTabId = binding?.activeTabId ?? localActiveTabId;
  const active = tabs.find((tab) => tab.id === activeTabId) ?? tabs[0]!;

  const commitTabs = (nextTabs: MultiViewTab[], nextActiveTabId = active.id) => {
    if (binding) {
      binding.onTabsChange(nextTabs, nextActiveTabId);
    } else {
      setLocalTabs(nextTabs);
      setLocalActiveTabId(nextActiveTabId);
    }
  };

  const patchActive = (patch: Partial<Omit<MultiViewTab, "id">>) => {
    commitTabs(updateMultiViewTab(tabs, active.id, patch));
  };

  const addTab = () => {
    const next = addMultiViewTab(tabs, t("multiview.tab"));
    commitTabs(next, next[next.length - 1]!.id);
  };

  const closeTab = (tabId: string) => {
    const next = removeMultiViewTab(tabs, tabId);
    commitTabs(next, active.id === tabId ? next[next.length - 1]!.id : active.id);
  };

  const primaryOption = seriesOptions.find((option) => option.object.objectId === active.primarySeriesObjectId);
  const secondaryOption = seriesOptions.find((option) => option.object.objectId === active.secondarySeriesObjectId);
  const linkGate =
    active.layout === "side_by_side" &&
    active.linked &&
    active.primarySeriesObjectId &&
    active.secondarySeriesObjectId
      ? evaluateFrameLink(view, active.primarySeriesObjectId, active.secondarySeriesObjectId)
      : null;

  const toggleOverlay = (objectId: string) => {
    patchActive({
      overlayObjectIds: active.overlayObjectIds.includes(objectId)
        ? active.overlayObjectIds.filter((id) => id !== objectId)
        : [...active.overlayObjectIds, objectId],
    });
  };

  const setDoseSlot = (slot: 0 | 1, objectId: string) => {
    const existing = [active.doseObjectIds[0] ?? "", active.doseObjectIds[1] ?? ""];
    existing[slot] = objectId;
    patchActive({ doseObjectIds: existing.filter((id) => id !== "") });
  };

  const selectedDoseA = active.doseObjectIds[0] ?? "";
  const selectedDoseB = active.doseObjectIds[1] ?? "";
  const doseGate =
    active.layout === "dose_compare" && selectedDoseA && selectedDoseB && selectedDoseA !== selectedDoseB
      ? evaluateDoseComparison(view, selectedDoseA, selectedDoseB)
      : null;

  return (
    <div className="page-stack multi-view-workspace" data-testid="multi-view-workspace">
      <section className="content-card" aria-label={t("multiview.tabsLabel")}>
        <div role="tablist" aria-label={t("multiview.tabsLabel")} className="multi-view-tabs">
          {tabs.map((tab) => (
            <div key={tab.id} className="multi-view-tab">
              <button
                type="button"
                role="tab"
                id={`${tab.id}-tab`}
                aria-selected={tab.id === active.id}
                aria-controls={`${tab.id}-panel`}
                onClick={() => commitTabs(tabs, tab.id)}
              >
                {tab.title}
              </button>
              {tabs.length > 1 ? (
                <button
                  type="button"
                  aria-label={`${t("multiview.closeTab")} ${tab.title}`}
                  onClick={() => closeTab(tab.id)}
                >
                  ×
                </button>
              ) : null}
            </div>
          ))}
          <button type="button" onClick={addTab}>
            {t("multiview.addTab")}
          </button>
        </div>
        <p data-testid="workspace-patient">
          <strong>{view.patient.displayName ?? view.patient.displayLabel ?? t("explorer.unidentifiedPatient")}</strong>
          {" · "}
          {view.patient.identifiers.length > 0
            ? `${view.patient.identifiers[0]!.issuer} / ${view.patient.identifiers[0]!.identifier}`
            : t("explorer.noIdentifier")}
          {" · "}
          <code>{view.patient.patientId}</code>
        </p>
      </section>

      <section
        className="content-card"
        role="tabpanel"
        id={`${active.id}-panel`}
        aria-labelledby={`${active.id}-tab`}
        data-testid="multiview-panel"
        data-tab-id={active.id}
        data-layout={active.layout}
      >
        <div role="group" aria-label={t("multiview.layoutLabel")} className="multi-view-layouts">
          {LAYOUTS.map((layout) => (
            <button
              key={layout.value}
              type="button"
              aria-pressed={active.layout === layout.value}
              onClick={() => patchActive({ layout: layout.value })}
            >
              {t(layout.key)}
            </button>
          ))}
        </div>

        {seriesOptions.length === 0 && active.layout !== "dose_compare" ? (
          <p>{t("multiview.noSeries")}</p>
        ) : null}

        {active.layout === "single" ||
        active.layout === "side_by_side" ||
        active.layout === "mpr" ? (
          <SeriesSelector
            label={t("multiview.primarySeries")}
            value={active.primarySeriesObjectId ?? ""}
            options={seriesOptions}
            noneLabel={t("multiview.noneSeries")}
            onChange={(value) => patchActive({ primarySeriesObjectId: value || null })}
          />
        ) : null}

        {active.layout === "side_by_side" ? (
          <>
            <SeriesSelector
              label={t("multiview.secondarySeries")}
              value={active.secondarySeriesObjectId ?? ""}
              options={seriesOptions}
              noneLabel={t("multiview.noneSeries")}
              onChange={(value) => patchActive({ secondarySeriesObjectId: value || null })}
            />
            <label>
              <input
                type="checkbox"
                checked={active.linked}
                onChange={(event) => patchActive({ linked: event.target.checked })}
              />{" "}
              {t("multiview.linkCrosshairs")}
            </label>
            {active.primarySeriesObjectId && active.secondarySeriesObjectId ? (
              linkGate?.allowed ? (
                <p data-testid="link-status" role="status">
                  {t("multiview.linked")} · {t(FRAME_REASON_KEYS[linkGate.reason])}{" "}
                  {linkGate.registrationObjectId ? <code>{linkGate.registrationObjectId}</code> : null}
                </p>
              ) : (
                <>
                  <p data-testid="frame-gate" role="alert">
                    {linkGate ? t(FRAME_REASON_KEYS[linkGate.reason]) : t("multiview.unlinkedNotice")}
                  </p>
                  <p>{t("multiview.unlinkedNotice")}</p>
                </>
              )
            ) : null}
          </>
        ) : null}

        {active.layout === "single" ? (
          <section aria-label={t("multiview.viewportPrimary")}>
            <h3>{t("multiview.viewportPrimary")}</h3>
            {primaryOption ? (
              <SeriesViewport option={primaryOption} roleName="primary" />
            ) : (
              <p>{t("multiview.noneSeries")}</p>
            )}
          </section>
        ) : null}

        {active.layout === "side_by_side" ? (
          <div className="multi-view-side-by-side">
            <section aria-label={t("multiview.viewportPrimary")}>
              <h3>{t("multiview.viewportPrimary")}</h3>
              {primaryOption ? (
                <SeriesViewport
                  option={primaryOption}
                  roleName="primary"
                  linkedCrosshair={linkGate?.allowed ? active.crosshair : undefined}
                />
              ) : (
                <p>{t("multiview.noneSeries")}</p>
              )}
            </section>
            <section aria-label={t("multiview.viewportSecondary")}>
              <h3>{t("multiview.viewportSecondary")}</h3>
              {secondaryOption ? (
                <SeriesViewport
                  option={secondaryOption}
                  roleName="secondary"
                  linkedCrosshair={linkGate?.allowed ? active.crosshair : undefined}
                />
              ) : (
                <p>{t("multiview.noneSeries")}</p>
              )}
            </section>
          </div>
        ) : null}

        {active.layout === "mpr" ? (
          <section aria-label={t("multiview.layout.mpr")}>
            {primaryOption ? (
              <>
                <p>{t("multiview.crosshairNote")}</p>
                <div className="multi-view-crosshair-controls">
                  <CoordinateInput
                    label={t("multiview.crosshairX")}
                    value={active.crosshair.xMm}
                    onChange={(value) => patchActive({ crosshair: { ...active.crosshair, xMm: value } })}
                  />
                  <CoordinateInput
                    label={t("multiview.crosshairY")}
                    value={active.crosshair.yMm}
                    onChange={(value) => patchActive({ crosshair: { ...active.crosshair, yMm: value } })}
                  />
                  <CoordinateInput
                    label={t("multiview.crosshairZ")}
                    value={active.crosshair.zMm}
                    onChange={(value) => patchActive({ crosshair: { ...active.crosshair, zMm: value } })}
                  />
                </div>
                <div className="multi-view-mpr-planes">
                  {(
                    [
                      ["axial", "multiview.viewportAxial"],
                      ["sagittal", "multiview.viewportSagittal"],
                      ["coronal", "multiview.viewportCoronal"],
                    ] as const
                  ).map(([plane, labelKey]) => (
                    <section
                      key={plane}
                      data-testid={`mpr-${plane}`}
                      data-frame={primaryOption.frameOfReferenceUid ?? ""}
                      data-revision-id={primaryOption.object.latestRevisionId ?? ""}
                      aria-label={t(labelKey)}
                    >
                      <h4>{t(labelKey)}</h4>
                      <p>
                        {primaryOption.object.logicalName ?? primaryOption.series.modality} ·{" "}
                        {primaryOption.frameOfReferenceUid ?? t("multiview.frameUnknown")}
                      </p>
                      <CoordinateReadout
                        xMm={active.crosshair.xMm}
                        yMm={active.crosshair.yMm}
                        zMm={active.crosshair.zMm}
                      />
                    </section>
                  ))}
                </div>
              </>
            ) : (
              <p>{t("multiview.selectPrimaryFirst")}</p>
            )}
          </section>
        ) : null}

        {active.layout === "dose_compare" ? (
          <DoseComparison
            doses={doseObjects}
            objectsById={objectsById}
            selectedA={selectedDoseA}
            selectedB={selectedDoseB}
            gate={doseGate}
            onSelectA={(value) => setDoseSlot(0, value)}
            onSelectB={(value) => setDoseSlot(1, value)}
          />
        ) : null}

        {active.layout !== "dose_compare" ? (
          <section aria-label={t("multiview.overlaysHeading")} data-testid="overlay-section">
            <h3>{t("multiview.overlaysHeading")}</h3>
            {rtssObjects.length === 0 ? (
              <p>{t("multiview.noRtss")}</p>
            ) : (
              <ul>
                {rtssObjects.map((rtss: ExplorerObject) => (
                  <li key={rtss.objectId}>
                    <label>
                      <input
                        type="checkbox"
                        checked={active.overlayObjectIds.includes(rtss.objectId)}
                        onChange={() => toggleOverlay(rtss.objectId)}
                      />{" "}
                      {`${t("multiview.overlayToggle")} ${rtss.logicalName ?? rtss.objectId}`}
                    </label>
                  </li>
                ))}
              </ul>
            )}
            <h4>{t("multiview.overlaysActive")}</h4>
            {active.overlayObjectIds.length === 0 ? (
              <p>{t("multiview.noActiveOverlays")}</p>
            ) : (
              <ul>
                {active.overlayObjectIds.map((objectId: string) => {
                  const rtss = objectsById.get(objectId);
                  if (!rtss) return null;
                  const gate = evaluateOverlay(view, active.primarySeriesObjectId, objectId);
                  const identity = `${rtss.logicalName ?? rtss.objectId} · ${t("object.source")}: ${rtss.sourceKind} · ${t("explorer.revision")}: ${
                    rtss.latestRevisionNo !== null ? `v${rtss.latestRevisionNo} (${rtss.approvalState})` : t("explorer.noRevision")
                  } · ${rtss.objectId}`;
                  return gate.allowed ? (
                    <li key={objectId} data-testid={`overlay-active-${objectId}`}>
                      {t("multiview.linked")} · {identity} · {t(FRAME_REASON_KEYS[gate.reason])}
                      {gate.registrationObjectId ? (
                        <>
                          {" · "}
                          {t("multiview.registration")} <code>{gate.registrationObjectId}</code>
                        </>
                      ) : null}
                    </li>
                  ) : (
                    <li key={objectId} data-testid={`overlay-blocked-${objectId}`} role="alert">
                      {t("multiview.unlinked")} · {identity} · {t(FRAME_REASON_KEYS[gate.reason])}
                    </li>
                  );
                })}
              </ul>
            )}
          </section>
        ) : null}

        <p className="multi-view-pending">{t("multiview.displayPending")}</p>
      </section>
    </div>
  );
}

function SeriesSelector({
  label,
  value,
  options,
  noneLabel,
  onChange,
}: {
  label: string;
  value: string;
  options: SeriesOption[];
  noneLabel: string;
  onChange: (value: string) => void;
}) {
  return (
    <label className="multi-view-series-select">
      {label}{" "}
      <select aria-label={label} value={value} onChange={(event) => onChange(event.target.value)}>
        <option value="">{noneLabel}</option>
        {options.map((option: SeriesOption) => (
          <option key={option.object.objectId} value={option.object.objectId}>
            {`${option.object.logicalName ?? option.series.modality} · ${option.series.modality} · ${option.series.seriesInstanceUid}`}
          </option>
        ))}
      </select>
    </label>
  );
}

function SeriesViewport({
  option,
  roleName,
  linkedCrosshair,
}: {
  option: SeriesOption;
  roleName: "primary" | "secondary";
  linkedCrosshair?: { xMm: number; yMm: number; zMm: number };
}) {
  const { t } = useLocalization();
  return (
    <div
      data-testid={`viewport-${roleName}`}
      data-frame={option.frameOfReferenceUid ?? ""}
      data-revision-id={option.object.latestRevisionId ?? ""}
      data-linked={linkedCrosshair ? "true" : "false"}
    >
      <p>
        <strong>{option.object.logicalName ?? option.series.modality}</strong> · {option.series.modality} ·{" "}
        <code>{option.series.seriesInstanceUid}</code>
      </p>
      <p>
        {t("explorer.frame")}:{" "}
        {option.frameOfReferenceUid ? <code>{option.frameOfReferenceUid}</code> : t("multiview.frameUnknown")} ·{" "}
        {t("explorer.revision")}:{" "}
        {option.object.latestRevisionNo !== null
          ? `v${option.object.latestRevisionNo} (${option.object.approvalState})`
          : t("explorer.noRevision")}{" "}
        · {t("object.source")}: {option.object.sourceKind}
      </p>
      {linkedCrosshair ? (
        <p data-testid={`linked-crosshair-${roleName}`}>
          {t("multiview.linked")} ·{" "}
          <CoordinateReadout
            xMm={linkedCrosshair.xMm}
            yMm={linkedCrosshair.yMm}
            zMm={linkedCrosshair.zMm}
          />
        </p>
      ) : (
        <p>{t("multiview.unlinked")}</p>
      )}
    </div>
  );
}

function CoordinateInput({
  label,
  value,
  onChange,
}: {
  label: string;
  value: number;
  onChange: (value: number) => void;
}) {
  return (
    <label>
      {label}{" "}
      <input
        type="number"
        step="1"
        aria-label={label}
        value={value}
        onChange={(event) => {
          const parsed = Number(event.target.value);
          if (Number.isFinite(parsed)) onChange(parsed);
        }}
      />
    </label>
  );
}

function DoseComparison({
  doses,
  objectsById,
  selectedA,
  selectedB,
  gate,
  onSelectA,
  onSelectB,
}: {
  doses: ExplorerObject[];
  objectsById: Map<string, ExplorerObject>;
  selectedA: string;
  selectedB: string;
  gate: FrameGateResult | null;
  onSelectA: (value: string) => void;
  onSelectB: (value: string) => void;
}) {
  const { t } = useLocalization();
  const describe = (objectId: string): string => {
    const dose = objectsById.get(objectId);
    if (!dose) return objectId;
    const revision =
      dose.latestRevisionNo !== null
        ? `v${dose.latestRevisionNo} (${dose.approvalState})`
        : t("explorer.noRevision");
    return `${dose.logicalName ?? objectId} · ${dose.frameOfReferenceUid ?? t("multiview.frameUnknown")} · ${revision}`;
  };
  const selection = (label: string, value: string, onChange: (value: string) => void) => (
    <label>
      {label}{" "}
      <select aria-label={label} value={value} onChange={(event) => onChange(event.target.value)}>
        <option value="">{t("multiview.noneSeries")}</option>
        {doses.map((dose: ExplorerObject) => (
          <option key={dose.objectId} value={dose.objectId}>
            {dose.logicalName ?? dose.objectId}
          </option>
        ))}
      </select>
    </label>
  );
  return (
    <section aria-label={t("multiview.dosesHeading")} data-testid="dose-section">
      <h3>{t("multiview.dosesHeading")}</h3>
      {doses.length < 2 ? <p>{t("multiview.noDoses")}</p> : null}
      {selection(t("multiview.doseA"), selectedA, onSelectA)}
      {selection(t("multiview.doseB"), selectedB, onSelectB)}
      {selectedA && selectedB && selectedA === selectedB ? (
        <p role="alert" data-testid="dose-same-selection">
          {t("multiview.sameDoseSelected")}
        </p>
      ) : null}
      {selectedA && selectedB && gate ? (
        gate.allowed ? (
          <div data-testid="dose-comparison" role="status">
            <p>
              {gate.reason === "validated_registration" ? t("multiview.doseRegistered") : t("multiview.doseSameFrame")}{" "}
              {gate.registrationObjectId ? <code>{gate.registrationObjectId}</code> : null}
            </p>
            <p>
              {t("multiview.doseA")}: {describe(selectedA)}
            </p>
            <p>
              {t("multiview.doseB")}: {describe(selectedB)}
            </p>
          </div>
        ) : (
          <p role="alert" data-testid="frame-gate">
            {t(FRAME_REASON_KEYS[gate.reason])}
          </p>
        )
      ) : null}
    </section>
  );
}

