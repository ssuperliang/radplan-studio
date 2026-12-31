import { createContext, useContext, useEffect, useMemo, useState, type ReactNode } from "react";

export const supportedLocales = ["en", "zh-CN"] as const;
export type Locale = (typeof supportedLocales)[number];

const messages = {
  en: {
    "app.name": "RadPlan Studio",
    "app.demo": "Demonstration workspace · no clinical data",
    "nav.workspace": "Workspace",
    "nav.patients": "Patients",
    "nav.contour": "Contour",
    "nav.plan": "Plan",
    "nav.review": "Review",
    "nav.settings": "Settings",
    "nav.label": "Clinical tasks",
    "context.patient": "Patient",
    "context.course": "Course",
    "context.prescription": "Prescription",
    "context.revision": "Plan revision",
    "context.approval": "Approval",
    "context.machine": "Machine",
    "context.readonly": "Read-only",
    "context.demoPatient": "Demo Patient",
    "context.demoId": "DEMO-001",
    "help.open": "Contextual help",
    "help.title": "Help for this workspace",
    "help.version": "Shell version 0.1.0 · instructions and limitations for this version",
    "help.body": "This shell demonstrates navigation and safety context only. It does not calculate dose or authorize clinical treatment.",
    "help.close": "Close help",
    "language.label": "Language",
    "language.english": "English",
    "language.chinese": "简体中文",
    "workspace.title": "Task-oriented workspace",
    "workspace.subtitle": "Move between contour, plan and review without reimporting data.",
    "workspace.next": "Continue to contour",
    "workspace.capabilities": "Site capabilities",
    "patients.title": "Patient worklist",
    "patients.body": "The shared patient identity and worklist will be connected by the clinical data workstream.",
    "contour.title": "Contour",
    "contour.body": "Image review and structure editing will appear here. View-only is the default state.",
    "plan.title": "Plan",
    "plan.body": "Beam setup and planning controls will appear here. Advanced parameters remain progressively disclosed.",
    "review.title": "Review",
    "review.body": "Plan review and approval will appear here. Approved plans remain read-only.",
    "settings.title": "Workspace settings",
    "settings.body": "Local preferences do not change clinical units, DICOM semantics or approved revisions.",
    "advanced.summary": "Advanced parameters",
    "advanced.body": "No advanced clinical parameters are enabled in this shell.",
    "common.notSelected": "Not selected",
    "common.retry": "Retry",
    "error.title": "The workspace could not be displayed",
    "error.consequence": "No clinical change was made.",
    "error.action": "Reload the workspace. If the problem continues, contact support with the diagnostic identifier.",
    "capability.loading": "Loading site capabilities…",
    "capability.enabled": "Enabled",
    "capability.blocked": "Blocked",
    "capability.errorTitle": "Site capabilities are unavailable",
    "capability.errorConsequence": "Optional workflows stay hidden because availability cannot be confirmed.",
    "capability.errorAction": "Check the server connection, then retry. Contact the site administrator if this persists.",
    "permission.denied.title": "Permission required",
    "permission.denied.body": "Your session does not include this permission.",
    "permission.denied.action": "Ask a site administrator if you need access. No clinical change was made.",
    "session.title": "Session access",
    "session.signInRequired": "Sign in to load your session and permissions.",
    "session.loading": "Loading session…",
    "session.roles": "Roles",
    "session.permissions": "Permissions",
    "session.errorTitle": "Session could not be loaded",
    "session.errorConsequence": "Permission-gated actions stay unavailable because your access cannot be confirmed.",
    "session.errorAction": "Sign in again, then retry. Contact the site administrator if this persists.",
    "session.schemaAction": "Check database schema",
    "session.schemaUnavailable": "Schema status requires the system.schema.read permission.",
    "session.schemaErrorTitle": "Schema status is unavailable",
    "session.schemaErrorConsequence": "The schema check did not complete. No clinical data was changed.",
    "session.schemaErrorAction": "Retry the check. Contact the site administrator if it persists.",
    "session.schemaVersion": "Schema version",
    "session.schemaCompatible": "Compatible",
    "session.schemaIncompatible": "Incompatible",
    "status.demo": "Demo",
  },
  "zh-CN": {
    "app.name": "RadPlan Studio",
    "app.demo": "演示工作区 · 无临床数据",
    "nav.workspace": "工作区",
    "nav.patients": "患者",
    "nav.contour": "勾画",
    "nav.plan": "计划",
    "nav.review": "审核",
    "nav.settings": "设置",
    "nav.label": "临床任务",
    "context.patient": "患者",
    "context.course": "疗程",
    "context.prescription": "处方",
    "context.revision": "计划版本",
    "context.approval": "批准状态",
    "context.machine": "治疗机",
    "context.readonly": "只读",
    "context.demoPatient": "演示患者",
    "context.demoId": "DEMO-001",
    "help.open": "上下文帮助",
    "help.title": "当前工作区帮助",
    "help.version": "外壳版本 0.1.0 · 与本版本匹配的使用说明和限制",
    "help.body": "本外壳仅演示导航和安全上下文，不计算剂量，也不授权临床治疗。",
    "help.close": "关闭帮助",
    "language.label": "语言",
    "language.english": "English",
    "language.chinese": "简体中文",
    "workspace.title": "面向任务的工作区",
    "workspace.subtitle": "在勾画、计划和审核之间切换，无需重新导入数据。",
    "workspace.next": "继续勾画",
    "workspace.capabilities": "站点能力",
    "patients.title": "患者工作列表",
    "patients.body": "共享患者身份与工作列表将由临床数据工作流接入。",
    "contour.title": "勾画",
    "contour.body": "图像查看与结构编辑将在此处提供，默认保持只读。",
    "plan.title": "计划",
    "plan.body": "射束设置与计划控制将在此处提供，高级参数按需展开。",
    "review.title": "审核",
    "review.body": "计划审核与批准将在此处提供，已批准计划保持只读。",
    "settings.title": "工作区设置",
    "settings.body": "本地偏好不会改变临床单位、DICOM 语义或已批准版本。",
    "advanced.summary": "高级参数",
    "advanced.body": "当前外壳未启用高级临床参数。",
    "common.notSelected": "未选择",
    "common.retry": "重试",
    "error.title": "无法显示工作区",
    "error.consequence": "未进行任何临床更改。",
    "error.action": "重新加载工作区；若问题持续，请携带诊断标识联系支持人员。",
    "capability.loading": "正在加载站点能力…",
    "capability.enabled": "已启用",
    "capability.blocked": "已阻止",
    "capability.errorTitle": "无法获取站点能力",
    "capability.errorConsequence": "由于无法确认可用性，可选工作流保持隐藏。",
    "capability.errorAction": "检查服务器连接后重试；若问题持续，请联系站点管理员。",
    "permission.denied.title": "需要权限",
    "permission.denied.body": "当前会话不包含此权限。",
    "permission.denied.action": "如需访问请联系站点管理员。未进行任何临床更改。",
    "session.title": "会话访问",
    "session.signInRequired": "登录后加载会话与权限。",
    "session.loading": "正在加载会话…",
    "session.roles": "角色",
    "session.permissions": "权限",
    "session.errorTitle": "无法加载会话",
    "session.errorConsequence": "由于无法确认权限，受权限控制的操作保持不可用。",
    "session.errorAction": "重新登录后重试；若问题持续，请联系站点管理员。",
    "session.schemaAction": "检查数据库模式",
    "session.schemaUnavailable": "模式状态需要 system.schema.read 权限。",
    "session.schemaErrorTitle": "无法获取模式状态",
    "session.schemaErrorConsequence": "模式检查未完成，未更改任何临床数据。",
    "session.schemaErrorAction": "重试检查；若问题持续，请联系站点管理员。",
    "session.schemaVersion": "模式版本",
    "session.schemaCompatible": "兼容",
    "session.schemaIncompatible": "不兼容",
    "status.demo": "演示",
  },
} as const;

export type MessageKey = keyof (typeof messages)["en"];

interface LocalizationValue {
  locale: Locale;
  setLocale: (locale: Locale) => void;
  t: (key: MessageKey) => string;
}

const LocalizationContext = createContext<LocalizationValue | null>(null);

export function LocalizationProvider({ children }: { children: ReactNode }) {
  const [locale, setLocale] = useState<Locale>("en");

  useEffect(() => {
    document.documentElement.lang = locale;
  }, [locale]);

  const value = useMemo<LocalizationValue>(
    () => ({
      locale,
      setLocale,
      // A missing translation falls back to English rather than rendering an identifier.
      t: (key) => messages[locale][key] ?? messages.en[key],
    }),
    [locale],
  );

  return <LocalizationContext.Provider value={value}>{children}</LocalizationContext.Provider>;
}

export function useLocalization(): LocalizationValue {
  const value = useContext(LocalizationContext);
  if (!value) throw new Error("useLocalization must be used inside LocalizationProvider");
  return value;
}

/** Clinical numbers use explicit units and a locale-independent decimal separator. */
export function formatClinicalNumber(value: number, unit: string, fractionDigits = 2): string {
  if (!Number.isFinite(value)) throw new RangeError("Clinical numbers must be finite");
  return `${value.toFixed(fractionDigits)} ${unit}`;
}
