import { describe, expect, it } from 'vitest';
import type { PageAccessRoleFlags } from '../../utils/api';
import { guideRegistry, resolveGuide, selectVisibleSections } from './guideRegistry';
import { guideRoute, guideRoutes } from './guideRoutes';

function guideText(path: string, flags: Partial<PageAccessRoleFlags> = {}): string {
  const guide = resolveGuide(path);
  expect(guide).not.toBeNull();
  return JSON.stringify(selectVisibleSections(guide!, flags as PageAccessRoleFlags));
}

describe('priority guide corrections', () => {
  it('explains library-wide metadata search and the VP status consistently', () => {
    const library = guideText('/documents');
    expect(library).toContain('across the folders you can access');
    expect(library).toContain('VP Approval');
    expect(library).not.toContain('search works within the current library view');
    expect(guideText('/search')).toContain('metadata across accessible folders');
  });

  it('recognizes document workflow correction tasks', () => {
    const text = guideText('/tasks');
    expect(text).toContain('correction task can be linked to a document approval');
    expect(text).not.toContain('never enter the document-approval workflow');
  });

  it('shows historical viewing, import and promotion guidance for the right permissions', () => {
    const viewer = { canViewHistoricalPcars: true };
    const viewerText = guideText('/pcars', viewer);
    expect(viewerText).toContain('separate page');
    expect(viewerText).not.toContain('Import history accepts');
    expect(viewerText).not.toContain('Move eligible open PCARs creates');
    expect(guideText('/pcars', { ...viewer, canImportHistoricalPcars: true })).toContain('Import history accepts');
    expect(guideText('/pcars', { ...viewer, canImportHistoricalPcars: true, canManageAllTasks: true })).toContain('Move eligible open PCARs creates');
    expect(guideText('/pcars', { canManageAllTasks: true })).not.toContain('separate page for records');
  });

  it('distinguishes database backup contents and the configured time zone', () => {
    const text = guideText('/admin/database');
    expect(text).toContain('does not include the stored document files');
    expect(text).toContain('time zone displayed by the page');
    expect(text).toContain('scheduler falls back to UTC');
    expect(text).not.toContain('set the local Africa/Cairo schedule time');
  });

  it('covers workflow permissions, blocking and VP eligibility', () => {
    const text = guideText('/approvals', { canViewQaStage: true, canResolveDocumentId: true, canViewFinalReleaseStage: true, canViewVpApprovalStage: true });
    for (const phrase of ['folder owner or an assigned manager', 'Resolve Document ID', 'submitting it for verification', 'active assigned VP', 'folder and document', 'Can Reject']) expect(text).toContain(phrase);
    expect(text).toContain('Troubleshoot workflow reviews');
  });

  it('covers VP role setup and excludes monitoring-only VP items from the dashboard count', () => {
    const roles = guideText('/admin/roles');
    expect(roles).toContain('VP Approval (Stage 4)');
    expect(roles).toContain('Assign the user as a VP reviewer in Edit Folder');
    const dashboard = guideText('/', { canViewVpApprovalStage: true });
    expect(dashboard).toContain('Documents you can only monitor are not included');
  });

  it('keeps route and content versions synchronized', () => {
    for (const route of guideRoutes.filter((entry) => entry.available && entry.key !== 'reminders')) {
      const definition = guideRegistry.find((entry) => entry.key === route.key);
      if (definition) expect(definition.version, route.path).toBe(route.version);
      expect(guideRoute(route.path)?.version).toBe(route.version);
    }
  });
});
