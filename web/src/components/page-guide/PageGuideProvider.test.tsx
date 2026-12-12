import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { PageGuideProvider, supportContact, usePageGuide, usePublishGuideState } from './PageGuideProvider';
import { reminderTargets, type GuideSnapshot } from './guideTypes';

const user = { userId: 'guide-user', role: 'Manager' };
let access = { canViewReminders: true, canDeleteReminders: false };
vi.mock('../../hooks/useAuth', () => ({ useAuth: () => ({ user }) }));
vi.mock('../../hooks/usePageAccess', () => ({ usePageAccess: () => access }));
function OpenGuide() {
  const { openCurrentGuide, guideUpdated, hasCurrentGuide } = usePageGuide();
  return <button type="button" onClick={() => openCurrentGuide()} disabled={!hasCurrentGuide}>{guideUpdated ? 'Guide updated' : 'Open guide'}</button>;
}
function renderGuide() { return render(<MemoryRouter initialEntries={['/reminders']}><PageGuideProvider><OpenGuide /></PageGuideProvider></MemoryRouter>); }
const snapshot: GuideSnapshot = { page: 'reminders', state: { loading: false, total: 0, pending: 0, sent: 0, shown: 0, filter: 'all', search: '', canDelete: false, dialog: null, taskListFailed: false }, actions: [] };
function Page() { usePublishGuideState(snapshot); return <><OpenGuide /><button data-guide-target={reminderTargets.newButton}>New Reminder</button></>; }

describe('guide version and access', () => {
  beforeEach(() => { localStorage.clear(); access = { canViewReminders: true, canDeleteReminders: false }; });
  it('automatically opens the first visit and remembers it on close', async () => {
    const userEventInstance = userEvent.setup();
    renderGuide();
    expect(await screen.findByRole('dialog', { name: 'Reminders Guide' })).toBeInTheDocument();
    await userEventInstance.click(screen.getByRole('button', { name: 'Got it' }));
    await waitFor(() => expect(JSON.parse(localStorage.getItem('dms.pageGuides.seen.guide-user') || '{}').reminders).toBe(2));
  });
  it('shows the updated indicator without auto-opening a previously seen guide', async () => {
    localStorage.setItem('dms.pageGuides.seen.guide-user', JSON.stringify({ reminders: 1 }));
    const userEventInstance = userEvent.setup();
    renderGuide();
    expect(screen.getByRole('button', { name: 'Guide updated' })).toBeEnabled();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    await userEventInstance.click(screen.getByRole('button', { name: 'Guide updated' }));
    expect(await screen.findByRole('dialog', { name: 'Reminders Guide' })).toBeInTheDocument();
    await userEventInstance.click(screen.getByRole('button', { name: 'Got it' }));
    expect(screen.getByRole('button', { name: 'Open guide' })).toBeInTheDocument();
  });
  it('provides only access information when the route is denied', async () => {
    access = { canViewReminders: false, canDeleteReminders: false };
    const userEventInstance = userEvent.setup();
    renderGuide();
    await userEventInstance.click(screen.getByRole('button', { name: 'Open guide' }));
    expect(await screen.findByText(/You do not have access to Reminders/)).toBeInTheDocument();
    expect(screen.queryByText('Create a reminder')).not.toBeInTheDocument();
  });
  it('rejects empty and obvious placeholder support addresses', () => {
    expect(supportContact('')).toBe('your DMS administrator');
    expect(supportContact('support@example.com')).toBe('your DMS administrator');
    expect(supportContact('ithelpdesk@si-ware.com')).toBe('ithelpdesk@si-ware.com');
  });
  it('returns to the guide and its initiating control after highlighting', async () => {
    vi.spyOn(HTMLElement.prototype, 'getClientRects').mockImplementation(() => [{ top: 10, left: 10, right: 110, bottom: 40, width: 100, height: 30, x: 10, y: 10, toJSON: () => ({}) }] as unknown as DOMRectList);
    vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(() => ({ top: 10, left: 10, right: 110, bottom: 40, width: 100, height: 30, x: 10, y: 10, toJSON: () => ({}) }));
    localStorage.setItem('dms.pageGuides.seen.guide-user', JSON.stringify({ reminders: 2 }));
    const userEventInstance = userEvent.setup();
    render(<MemoryRouter initialEntries={['/reminders']}><PageGuideProvider><Page /></PageGuideProvider></MemoryRouter>);
    await userEventInstance.click(screen.getByRole('button', { name: 'Open guide' }));
    const [show] = await screen.findAllByRole('button', { name: 'Show me' });
    await userEventInstance.click(show);
    expect(await screen.findByRole('dialog', { name: 'Highlighted control' })).toBeInTheDocument();
    await userEventInstance.keyboard('{Escape}');
    expect(await screen.findByRole('dialog', { name: 'Reminders Guide' })).toBeInTheDocument();
    await waitFor(() => expect(screen.getAllByRole('button', { name: 'Show me' })[0]).toHaveFocus());
  });
  it('lets the highlighted control receive a click', async () => {
    vi.spyOn(HTMLElement.prototype, 'getClientRects').mockImplementation(() => [{ top: 10, left: 10, right: 110, bottom: 40, width: 100, height: 30, x: 10, y: 10, toJSON: () => ({}) }] as unknown as DOMRectList);
    vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(() => ({ top: 10, left: 10, right: 110, bottom: 40, width: 100, height: 30, x: 10, y: 10, toJSON: () => ({}) }));
    const activate = vi.fn();
    function ClickablePage() { usePublishGuideState(snapshot); return <><OpenGuide /><button onClick={activate} data-guide-target={reminderTargets.newButton}>New Reminder</button></>; }
    localStorage.setItem('dms.pageGuides.seen.guide-user', JSON.stringify({ reminders: 2 }));
    const userEventInstance = userEvent.setup();
    render(<MemoryRouter initialEntries={['/reminders']}><PageGuideProvider><ClickablePage /></PageGuideProvider></MemoryRouter>);
    await userEventInstance.click(screen.getByRole('button', { name: 'Open guide' }));
    await userEventInstance.click((await screen.findAllByRole('button', { name: 'Show me' }))[0]);
    await screen.findByRole('dialog', { name: 'Highlighted control' });
    await userEventInstance.click(screen.getByRole('button', { name: 'New Reminder' }));
    expect(activate).toHaveBeenCalledOnce();
    expect(screen.queryByRole('dialog', { name: 'Highlighted control' })).not.toBeInTheDocument();
  });
});
