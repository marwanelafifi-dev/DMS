import { render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { useMemo, useState } from 'react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { PageGuideProvider, usePublishGuideState } from './PageGuideProvider';
import type { GuideSnapshot } from './guideTypes';

const user = { userId: 'iso-user', role: 'Quality' };
const access = { canViewIso9001Workspace: true, canViewIso9001AuditPlan: true, canViewIso27001Workspace: true, canViewAllIsoReadiness: false, canViewAdminPanel: true, canCreatePcars: false, canDeleteTasks: false, canViewPcar: true, canViewHistoricalPcars: true, canViewAllHistoricalPcars: false, canImportHistoricalPcars: false, canManageAllTasks: false, canManageTaskReminderPolicy: true };
vi.mock('../../hooks/useAuth', () => ({ useAuth: () => ({ user }) }));
vi.mock('../../hooks/usePageAccess', () => ({ usePageAccess: () => access }));
const readiness: GuideSnapshot = { page: 'readiness', state: { standard: 'ISO 9001:2015', loading: false, loadError: false, activeCycle: true, openPcars: 2, openTasks: 3, evidence: 4, gaps: 1, departmentSearch: '' }, actions: [] };
const plan: GuideSnapshot = { page: 'audit-plan', state: { standard: 'ISO 9001:2015', cycleName: 'Current cycle', stageCount: 4, recordOpen: false }, actions: [] };
function Publish({ snapshot }: { snapshot: GuideSnapshot }) { usePublishGuideState(snapshot); return <p>Page content</p>; }
function App({ snapshot }: { snapshot: GuideSnapshot }) { return <MemoryRouter initialEntries={['/iso-workspace']}><PageGuideProvider><Publish snapshot={snapshot} /></PageGuideProvider></MemoryRouter>; }

describe('ISO workspace guide integration', () => {
  beforeEach(() => localStorage.clear());
  it('opens for the first visit and changes guidance when the active workspace tab changes', async () => {
    const rendered = render(<App snapshot={readiness} />);
    expect(await screen.findByRole('dialog', { name: 'ISO 9001 Workspace Guide' })).toBeInTheDocument();
    expect(await screen.findByText(/Active-cycle PCARs: 2/)).toBeInTheDocument();
    rendered.rerender(<App snapshot={plan} />);
    await waitFor(() => expect(screen.getByText(/Selected cycle: Current cycle/)).toBeInTheDocument());
    expect(screen.getByRole('heading', { name: 'Plan the audit cycle' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Understand readiness' })).not.toBeInTheDocument();
  });
  it('clears a filtered historical archive view without changing data', async () => {
    function HistoryPage() {
      const [search, setSearch] = useState('nothing');
      const state = useMemo<GuideSnapshot>(() => ({ page: 'history', state: { loading: false, count: 0, shown: 0, page: 1, search, owner: '', canImport: false, canPromote: false, detailsOpen: false }, actions: [{ label: 'Clear search', run: () => setSearch('') }] }), [search]);
      usePublishGuideState(state);
      return <input aria-label="Archive search" value={search} onChange={(event) => setSearch(event.target.value)} />;
    }
    const userEventInstance = userEvent.setup();
    render(<MemoryRouter initialEntries={['/tasks/history']}><PageGuideProvider><HistoryPage /></PageGuideProvider></MemoryRouter>);
    expect(await screen.findByRole('dialog', { name: 'Historical PCAR Archive Guide' })).toBeInTheDocument();
    await userEventInstance.click(await screen.findByRole('button', { name: 'Clear search' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(screen.getByRole('textbox', { name: 'Archive search' })).toHaveValue('');
  });
  it.each([
    ['/iso-workspace', 'ISO 9001 Workspace Guide', 'Understand readiness'],
    ['/iso-readiness', 'ISO 9001 Readiness Guide', 'Understand readiness'],
    ['/iso27001-readiness', 'ISO 27001 Workspace Guide', 'Understand readiness'],
    ['/audits', 'Audit Plan & Register Guide', 'Work with journey records'],
    ['/tasks/history', 'Historical PCAR Archive Guide', 'Understand the archive'],
    ['/reminders/policy', 'Task / PCAR Reminder Policy Guide', 'Understand automatic reminders'],
    ['/admin/audit-programme', 'Audit Programme Guide', 'Understand audit cycles'],
  ])('loads the actual guide for %s', async (path, title, heading) => {
    render(<MemoryRouter initialEntries={[path]}><PageGuideProvider><span>Page content</span></PageGuideProvider></MemoryRouter>);
    expect(await screen.findByRole('dialog', { name: title })).toBeInTheDocument();
    expect(await screen.findByRole('heading', { name: heading })).toBeInTheDocument();
  });
});
