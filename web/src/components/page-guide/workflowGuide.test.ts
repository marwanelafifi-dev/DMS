import { describe, expect, it } from 'vitest';
import type { PageAccessRoleFlags } from '../../utils/api';
import { resolveGuide, selectVisibleSections } from './guideRegistry';
import { guideRoute } from './guideRoutes';

describe('Document Workflow guide', () => {
  const guide = resolveGuide('/approvals')!;
  it('describes Quality routing and the VP decision for users who can see the stage', () => {
    const sections = selectVisibleSections(guide, { canViewFinalReleaseStage: true, canViewVpApprovalStage: true } as PageAccessRoleFlags);
    const text = JSON.stringify(sections);
    expect(text).toContain('Route to VP Approval');
    expect(text).toContain('Approve & Release');
    expect(text).toContain('VP Approval — Stage 4');
    expect(text).toContain('releases the document without VP Approval');
    expect(text).not.toContain('workflow contains three stages');
    expect(guideRoute('/approvals')?.version).toBe(guide.version);
  });
  it('does not show VP decision details to a role without VP-stage access', () => {
    const sections = selectVisibleSections(guide, { canViewVpApprovalStage: false } as PageAccessRoleFlags);
    expect(sections.some((section) => section.id === 'vp-approval-stage')).toBe(false);
  });
});
