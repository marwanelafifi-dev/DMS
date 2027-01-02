import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { apiClient } from '../../utils/api';
import { Reminders } from './Reminders';

vi.mock('../../hooks/usePageAccess', () => ({ usePageAccess: () => ({ canDeleteReminders: true }) }));

describe('reminder task selection', () => {
  beforeEach(() => {
    vi.spyOn(apiClient, 'getReminders').mockResolvedValue({ success: true, data: [] });
    vi.spyOn(apiClient, 'getUsers').mockResolvedValue({ success: true, data: [] });
  });

  it('shows incomplete tasks from every page and hides both completed status forms', async () => {
    vi.spyOn(apiClient, 'getTasks').mockImplementation(async (params) => params?.page === 1
      ? { success: true, totalPages: 2, data: [{ canManage: true, taskId: 'done', title: 'Finished task', status: 'done' }, { canManage: true, taskId: 'open', title: 'Open task', status: 'open' }, { canManage: false, taskId: 'private', title: 'Unmanaged task', status: 'open' }] } as never
      : { success: true, totalPages: 2, data: [{ canManage: true, taskId: 'completed', title: 'Completed task', status: 'completed' }, { canManage: true, taskId: 'working', title: 'In progress task', status: 'in_progress' }, { canManage: true, taskId: 'submitted', title: 'Awaiting verification', status: 'submitted' }] } as never);
    const user = userEvent.setup();
    render(<Reminders />);
    await user.click(await screen.findByRole('button', { name: 'New Reminder' }));
    const select = screen.getByRole('combobox', { name: /Task/ });
    expect(await within(select).findByRole('option', { name: 'In progress task' })).toBeInTheDocument();
    expect(within(select).getByRole('option', { name: 'Open task' })).toBeInTheDocument();
    expect(within(select).getByRole('option', { name: 'Awaiting verification' })).toBeInTheDocument();
    expect(within(select).queryByRole('option', { name: 'Finished task' })).not.toBeInTheDocument();
    expect(within(select).queryByRole('option', { name: 'Completed task' })).not.toBeInTheDocument();
    expect(within(select).queryByRole('option', { name: 'Unmanaged task' })).not.toBeInTheDocument();
    expect(apiClient.getTasks).toHaveBeenCalledWith({ page: 2, pageSize: 200 });
  });

  it('refreshes on reopening and reports when all tasks are completed', async () => {
    const getTasks = vi.spyOn(apiClient, 'getTasks').mockResolvedValue({ success: true, data: [{ canManage: true, taskId: 'task', title: 'Review file', status: 'open' }], totalPages: 1 } as never);
    const user = userEvent.setup();
    render(<Reminders />);
    await user.click(await screen.findByRole('button', { name: 'New Reminder' }));
    expect(await screen.findByRole('option', { name: 'Review file' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    getTasks.mockResolvedValue({ success: true, data: [{ canManage: true, taskId: 'task', title: 'Review file', status: 'done' }], totalPages: 1 } as never);
    await user.click(screen.getByRole('button', { name: 'New Reminder' }));
    expect(await screen.findByText('No incomplete tasks are available.')).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: 'Review file' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Create' })).toBeDisabled();
  });

  it('does not present a partial list as complete when a page fails and allows retry', async () => {
    const getTasks = vi.spyOn(apiClient, 'getTasks').mockImplementation(async (params) => params?.page === 1
      ? { success: true, data: [{ canManage: true, taskId: 'open', title: 'Open task', status: 'open' }], totalPages: 2 } as never
      : Promise.reject(new Error('network error')));
    const user = userEvent.setup();
    render(<Reminders />);
    await user.click(await screen.findByRole('button', { name: 'New Reminder' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Could not load tasks');
    expect(screen.queryByRole('option', { name: 'Open task' })).not.toBeInTheDocument();
    getTasks.mockResolvedValue({ success: true, data: [{ canManage: true, taskId: 'open', title: 'Open task', status: 'open' }], totalPages: 1 } as never);
    await user.click(screen.getByRole('button', { name: 'Retry' }));
    await waitFor(() => expect(screen.getByRole('option', { name: 'Open task' })).toBeInTheDocument());
  });
});
