import { apiClient } from '../../utils/api';

import './changes.css';

export async function changeApi<T>(
  path = '',
  method = 'GET',
  body?: unknown,
  params?: Record<string, unknown>,
  file = false,
): Promise<T> {
  return apiClient.changeRequests<T>(path, method, body, params, file);
}
export const externalNotice =
  'IT infrastructure changes are recorded in SolarWinds Service Desk and product or design changes in Arena PLM. Raise a DMS change request only when the change also affects other departments, the QMS, the organization or the objectives.';
export const planningFields = {
  purposeBenefit: 'Purpose and expected benefit',
  description: 'Description',
  affectedProcesses: 'Affected processes',
  affectedDocuments: 'Affected documents',
  affectedSystems: 'Affected systems',
  affectedCustomers: 'Affected customers',
  affectedSuppliers: 'Affected suppliers',
  consequencesRisks: 'Potential consequences and risks',
  riskRegisterReference: 'Risk and Opportunity Register reference',
  qmsIntegrity: 'Updates needed to maintain QMS integrity',
  resourcesInformation: 'Resources and information needed',
  responsibilitiesAuthorities: 'Responsibilities and authorities',
  communicationTraining: 'Communication and training plan',
  implementationPlan: 'Implementation plan',
  effectivenessCriteria: 'Effectiveness criteria',
} as const;
export type Option = { id: string; name: string };
export type Options = {
  departments: Option[];
  users: Option[];
  heads: { departmentId: string; userId: string }[];
  categories: string[];
  sources: string[];
  canCreate: boolean;
  admin: boolean;
  managePolicy: boolean;
};
export type Plan = Record<keyof typeof planningFields, string> & {
  title: string;
  departmentId: string;
  ownerId: string;
  classification: string;
  source: string;
  category: string;
  affectedDepartmentIds: string[];
  noOtherDepartments: boolean;
  productDesign: boolean;
  externalReference: string;
  targetDate: string | null;
  reviewDate: string | null;
  documentId: string | null;
  auditRecordId: string | null;
};
export type Row = Plan & {
  id: string;
  number: string;
  status: string;
  stage: string;
  version: number;
  revision: number;
  requesterId: string;
  evaluation: string;
  evaluatedAt?: string;
  followUpId?: string;
  followUpPcarId?: string;
};
export type Register = {
  rows: Row[];
  total: number;
  page: number;
  counts: { status: string; count: number }[];
  overdue: number;
};
export type Pcar = { taskId: string; findingNumber?: string; title: string };
export type Detail = {
  cr: Row;
  actions: string[];
  pcars: Pcar[];
  attachments: { id: string; fileName: string; implementation: boolean; revision: number }[];
  reviews: { id: string; revision: number; departmentId: string; reviewerId: string; decidedAt?: string }[];
  history: {
    action: string;
    createdAt: string;
    userId: string;
    metadata: { Notes?: string; Changes?: Record<string, { from: unknown; to: unknown }> };
  }[];
};
export const statuses = [
  'draft',
  'submitted',
  'returned',
  'approved',
  'rejected',
  'implemented',
  'closed',
  'further_action',
  'cancelled',
];
export const label = (s: string) => s.replace(/_/g, ' ').replace(/^./, (c) => c.toUpperCase());
export const named = (items: Option[], id: string) => items.find((o) => o.id === id)?.name ?? id;
export const stageLabel: Record<string, string> = {
  quality: 'Quality review',
  minor: 'Department head approval',
  heads: 'Affected department reviews',
  management: 'Top Management approval',
  confirmation: 'Quality confirmation',
};
export const message = (e: unknown) =>
  (e as { response?: { data?: { error?: string } } })?.response?.data?.error ||
  (e instanceof Error ? e.message : 'Request failed');
export function blankPlan(userId: string): Plan {
  return {
    ...(Object.fromEntries(Object.keys(planningFields).map((k) => [k, ''])) as Record<
      keyof typeof planningFields,
      string
    >),
    title: '',
    departmentId: '',
    ownerId: userId,
    category: '',
    source: '',
    classification: '',
    affectedDepartmentIds: [],
    noOtherDepartments: false,
    productDesign: false,
    externalReference: '',
    targetDate: null,
    reviewDate: null,
    documentId: null,
    auditRecordId: null,
  };
}
export function saveFile(blob: Blob, name: string) {
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = name;
  a.click();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}
