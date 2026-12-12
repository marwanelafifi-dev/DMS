export const reminderTargets = {
  summary: 'reminders.summary', search: 'reminders.search', status: 'reminders.statusFilter',
  list: 'reminders.list', newButton: 'reminders.newButton', task: 'reminders.create.task',
  recipient: 'reminders.create.recipient', delivery: 'reminders.create.delivery',
  date: 'reminders.create.dateTime', repeat: 'reminders.create.repeat',
  detailsRecipient: 'reminders.details.recipient', send: 'reminders.details.sendNow',
  delete: 'reminders.details.delete',
} as const;
export type GuideTarget = typeof reminderTargets[keyof typeof reminderTargets];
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
export interface GuideSnapshot { page: 'reminders'; state: RemindersSnapshot; actions: GuideAction[] }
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
