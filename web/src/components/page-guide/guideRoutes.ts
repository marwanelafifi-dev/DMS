import type { PageAccessRoleFlags } from '../../utils/api';

export interface GuideRoute { path: string; key: string; title: string; version: number; access?: keyof PageAccessRoleFlags; additionalAccess?: keyof PageAccessRoleFlags; available?: boolean }
export const guideRoutes: GuideRoute[] = [
  { path: '/', key: 'dashboard', title: 'Dashboard', version: 4, access: 'canViewDashboard', available: true },
  { path: '/documents', key: 'documents', title: 'Document Library', version: 3, access: 'canViewDocumentLibrary', available: true },
  { path: '/approvals', key: 'document-workflow', title: 'Approvals', version: 3, access: 'canViewApprovals', available: true },
  { path: '/changes', key: 'changes', title: 'Change Requests', version: 1, available: true },
  { path: '/tasks', key: 'tasks', title: 'Tasks (Internal Use)', version: 3, access: 'canViewTasks', available: true },
  { path: '/pcars', key: 'pcar', title: 'PCAR (Auditor Findings)', version: 5, access: 'canViewPcar', available: true },
  { path: '/reminders', key: 'reminders', title: 'Reminders', version: 2, access: 'canViewReminders', available: true },
  { path: '/send-announcement', key: 'announcements', title: 'Send Announcement', version: 1, access: 'canSendAnnouncements', available: true },
  { path: '/search', key: 'search', title: 'Global Search', version: 2, available: true },
  ...([['users', 'Users', 1], ['roles', 'Roles', 2], ['groups', 'Groups', 1], ['audit', 'Audit Trail', 1], ['settings', 'Settings', 1], ['notifications', 'Notifications', 2], ['company-data', 'Company Data', 1], ['database', 'Database', 3], ['api-keys', 'API Keys', 1]] as const).map(([key, title, version]) => ({ path: `/admin/${key}`, key: `admin-${key}`, title, version, access: 'canViewAdminPanel' as const, available: true })),
  { path: '/iso-workspace', key: 'iso-workspace', title: 'ISO 9001 Workspace', version: 1, access: 'canViewIso9001Workspace', available: true },
  { path: '/iso-readiness', key: 'iso-readiness', title: 'ISO 9001 Readiness', version: 1, access: 'canViewIso9001Workspace', available: true },
  { path: '/iso27001-readiness', key: 'iso27001', title: 'ISO 27001 Workspace', version: 1, access: 'canViewIso27001Workspace', available: true },
  { path: '/audits', key: 'audits', title: 'Audit Plan & Register', version: 1, access: 'canViewIso9001AuditPlan', available: true },
  { path: '/tasks/history', key: 'history', title: 'Historical PCAR Archive', version: 1, access: 'canViewPcar', additionalAccess: 'canViewHistoricalPcars', available: true },
  { path: '/reminders/policy', key: 'policy', title: 'Task / PCAR Reminder Policy', version: 1, access: 'canManageTaskReminderPolicy', available: true },
  { path: '/admin/audit-programme', key: 'programme', title: 'Audit Programme', version: 1, access: 'canViewAdminPanel', available: true },
];

export function guideRoute(path: string): GuideRoute | undefined {
  if (path.startsWith('/changes/')) return guideRoutes.find(route => route.key === 'changes');
  // The legacy settings route renders the Users tab by default.
  if (path === '/settings' || path.startsWith('/settings/')) return guideRoutes.find((route) => route.key === 'admin-users');
  return guideRoutes.find((route) => route.path === path);
}
