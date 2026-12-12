export const reminderTargets = {
  summary: 'reminders.summary', search: 'reminders.search', status: 'reminders.statusFilter',
  list: 'reminders.list', newButton: 'reminders.newButton', task: 'reminders.create.task',
  recipient: 'reminders.create.recipient', delivery: 'reminders.create.delivery',
  date: 'reminders.create.dateTime', repeat: 'reminders.create.repeat',
  detailsRecipient: 'reminders.details.recipient', send: 'reminders.details.sendNow',
  delete: 'reminders.details.delete',
} as const;
export const featureTargets = {
  readinessSummary: 'readiness.summary', readinessDepartments: 'readiness.departments', readinessSearch: 'readiness.search',
  workspaceReadiness: 'isoWorkspace.readiness', workspacePlan: 'isoWorkspace.plan',
  planCycle: 'auditPlan.cycle', planStages: 'auditPlan.stages', planSave: 'auditPlan.save',
  registerForm: 'auditRegister.form', registerHistory: 'auditRegister.history',
  historySearch: 'history.search', historyOwner: 'history.owner', historyList: 'history.list', historyImport: 'history.import', historyPromote: 'history.promote',
  policyEnable: 'reminderPolicy.enable', policyStages: 'reminderPolicy.stages', policySave: 'reminderPolicy.save',
  cycleCreate: 'auditProgramme.create', cycleList: 'auditProgramme.list',
} as const;
export type GuideTarget = typeof reminderTargets[keyof typeof reminderTargets] | typeof featureTargets[keyof typeof featureTargets];
export interface RemindersSnapshot {
  loading: boolean;
  total: number;
  pending: number;
  sent: number;
  shown: number;
  search: string;
  filter: 'all' | 'pending' | 'sent';
  canDelete: boolean | null;
  dialog: 'create' | 'details' | null;
  taskListFailed: boolean;
}
export interface GuideAction { label: string; run: () => void }
export type GuideSnapshot =
  | { page: 'reminders'; state: RemindersSnapshot; actions: GuideAction[] }
  | { page: 'readiness'; state: { standard: string; loading: boolean; loadError: boolean; activeCycle: boolean; openPcars: number | null; openTasks: number | null; evidence: number | null; gaps: number | null; departmentSearch: string }; actions: GuideAction[] }
  | { page: 'audit-plan'; state: { standard: string; cycleName: string | null; stageCount: number; recordOpen: boolean }; actions: GuideAction[] }
  | { page: 'audit-register'; state: { standard: string; recordCount: number; editing: boolean }; actions: GuideAction[] }
  | { page: 'history'; state: { loading: boolean; count: number; shown: number; page: number; search: string; owner: string; canImport: boolean; canPromote: boolean; detailsOpen: boolean }; actions: GuideAction[] }
  | { page: 'reminder-policy'; state: { loading: boolean; enabled: boolean; enabledStages: string[]; firstDays: number; secondDays: number }; actions: GuideAction[] }
  | { page: 'audit-programme'; state: { count: number; standard: string; editing: boolean }; actions: GuideAction[] };
export interface GuideItem { text: string; target?: GuideTarget; hint?: string }
export interface LiveGuideSection {
  id: string;
  title: string;
  paragraphs?: string[];
  steps?: GuideItem[];
  bullets?: string[];
  actions?: GuideAction[];
  media?: { src: string; alt: string; caption?: string }[];
}
