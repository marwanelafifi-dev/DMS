import { readFileSync } from 'node:fs';
import { describe, expect, it } from 'vitest';
import type { PageAccessRoleFlags } from '../../utils/api';
import { featureSections } from './featureGuides';
import { featureTargets, type GuideSnapshot } from './guideTypes';
import { guideRoutes } from './guideRoutes';

const access = { canViewIso9001Workspace: true, canViewIso9001AuditPlan: true, canViewIso27001Workspace: true, canViewPcar: true, canViewHistoricalPcars: true, canManageTaskReminderPolicy: true, canViewAdminPanel: false, canCreatePcars: false, canDeleteTasks: false, canViewAllIsoReadiness: false, canImportHistoricalPcars: false, canManageAllTasks: false, canViewAllHistoricalPcars: false } as PageAccessRoleFlags;
const readiness: GuideSnapshot = { page: 'readiness', state: { standard: 'ISO 9001:2015', loading: false, loadError: false, activeCycle: true, openPcars: 2, openTasks: 3, evidence: 4, gaps: 1, departmentSearch: '' }, actions: [] };
const textFor = (key: string, snapshot: GuideSnapshot | null, flags = access) => JSON.stringify(featureSections(key, snapshot, flags, 'help@example.org'));

describe('guides for the seven missing routes', () => {
  it('has an available route and content for every requested page', () => {
    for (const key of ['iso-workspace', 'iso-readiness', 'iso27001', 'audits', 'history', 'policy', 'programme']) {
      expect(guideRoutes.find((route) => route.key === key)?.available).toBe(true);
      expect(featureSections(key, null, access, 'support').length).toBeGreaterThan(1);
      const text = textFor(key, null).toLowerCase();
      for (const phrase of ['may be available', 'can include', 'when available to', 'depending on your access', 'if available to your account']) expect(text).not.toContain(phrase);
    }
  });
  it('uses the same readiness content for the workspace tab and standalone route', () => {
    const workspace = featureSections('iso-workspace', readiness, access, 'support');
    const standalone = featureSections('iso-readiness', readiness, access, 'support');
    expect(workspace.find((section) => section.id === 'about-readiness')).toEqual(standalone.find((section) => section.id === 'about-readiness'));
    expect(textFor('iso-workspace', readiness)).toContain('Active-cycle PCARs: 2');
    expect(textFor('iso-readiness', readiness)).toContain('processes without evidence: 1');
    expect(textFor('iso27001', null)).toContain('ISO 27001:2022');
    expect(textFor('iso-readiness', readiness, { ...access, bypassFolderPermissions: true })).toContain('can view all ISO department readiness');
  });
  it('reports loading and load errors without inventing zero counts', () => {
    expect(textFor('iso-readiness', { ...readiness, state: { ...readiness.state, loading: true } })).toContain('Loading readiness');
    expect(textFor('iso-readiness', { ...readiness, state: { ...readiness.state, loadError: true } })).toContain('Some readiness data did not load');
  });
  it('reports a department search and offers the registered view-only reset', () => {
    const reset = { label: 'Clear department search', run: () => {} };
    const filtered: GuideSnapshot = { ...readiness, state: { ...readiness.state, departmentSearch: 'Quality' }, actions: [reset] };
    const sections = featureSections('iso-readiness', filtered, access, 'support');
    expect(JSON.stringify(sections[0])).toContain('Department search: “Quality”');
    expect(sections[0].actions).toEqual([reset]);
  });
  it('shares stage-record instructions but respects plan and record permissions', () => {
    const plan: GuideSnapshot = { page: 'audit-plan', state: { standard: 'ISO 9001:2015', cycleName: 'Test cycle', stageCount: 4, recordOpen: true }, actions: [] };
    const workspace = featureSections('iso-workspace', plan, access, 'support');
    const register = featureSections('audits', null, access, 'support');
    expect(workspace.find((section) => section.id === 'audit-records')).toEqual(register.find((section) => section.id === 'audit-records'));
    expect(JSON.stringify(workspace)).toContain('does not include Admin Panel access');
    expect(JSON.stringify(register)).toContain('does not include Create PCAR Findings');
    const allowed = { ...access, canViewAdminPanel: true, canCreatePcars: true, canDeleteTasks: true };
    expect(textFor('iso-workspace', plan, allowed)).toContain('Your role includes Admin Panel access');
    expect(textFor('audits', null, allowed)).toContain('Your role includes Create PCAR Findings');
  });
  it('describes historical promotion and restricts action guidance', () => {
    const base = textFor('history', null);
    expect(base).toContain('creates a live RCA task');
    expect(base).toContain('does not include Import Historical PCARs');
    const allowed = { ...access, canImportHistoricalPcars: true, canManageAllTasks: true };
    expect(textFor('history', null, allowed)).toContain('You can use **Import history**');
    expect(textFor('history', null, allowed)).toContain('You can use **Move eligible open PCARs**');
  });
  it('shows policy values as form state rather than claiming they are saved', () => {
    const policy: GuideSnapshot = { page: 'reminder-policy', state: { loading: false, enabled: false, enabledStages: ['When created'], firstDays: 3, secondDays: 1 }, actions: [] };
    expect(textFor('policy', policy)).toContain('form currently shows automatic reminders disabled');
    expect(textFor('policy', policy)).toContain('save changes to apply them');
  });
  it('uses unique shared targets that are rendered once in the page sources', () => {
    const files = ['src/components/pages/IsoWorkspace.tsx', 'src/components/pages/Iso27001Workspace.tsx', 'src/components/pages/IsoReadiness.tsx', 'src/components/pages/DepartmentReadinessPanel.tsx', 'src/components/custom/AuditProgramme.tsx', 'src/components/pages/AuditRegister.tsx', 'src/components/pages/HistoricalPcarRegister.tsx', 'src/components/pages/TaskReminderPolicy.tsx', 'src/components/custom/AuditCycleManager.tsx'];
    const sources = files.map((file) => readFileSync(file, 'utf8')).join('\n');
    expect(new Set(Object.values(featureTargets)).size).toBe(Object.values(featureTargets).length);
    for (const key of Object.keys(featureTargets).filter((item) => item !== 'policyStages' && item !== 'planStages' && item !== 'historyList' && item !== 'readinessSummary')) expect((sources.match(new RegExp(`data-guide-target=\\{featureTargets\\.${key}\\}`, 'g')) ?? []), key).toHaveLength(1);
    expect(sources).toContain("data-guide-target={key === 'creation' ? featureTargets.policyStages : undefined}");
    expect(sources).toContain('data-guide-target={index === 0 ? featureTargets.planStages : undefined}');
    expect(sources).toContain('data-guide-target={index === 0 ? featureTargets.historyList : undefined}');
    expect(sources).toContain('<Metric target={featureTargets.readinessSummary}');
    expect(sources).toContain("data-guide-target={item.id === 'readiness' ? featureTargets.workspaceReadiness : featureTargets.workspacePlan}");
  });
});
