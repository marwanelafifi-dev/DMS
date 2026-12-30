import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { apiClient } from '../../utils/api';
import { ChangeRequests } from '../pages/ChangeRequests';
import { blankPlan, externalNotice, type Options } from './changeModel';

vi.mock('../../hooks/useAuth', () => ({ useAuth: () => ({ user: { userId: 'owner' } }) }));
const options: Options = {
  departments: [
    { id: 'it', name: 'IT' },
    { id: 'design', name: 'MOEMS Design' },
  ],
  users: [{ id: 'owner', name: 'Owner' }],
  heads: [],
  categories: ['process_procedure'],
  sources: ['other'],
  canCreate: true,
  admin: false,
  managePolicy: false,
};
const cr = {
  ...blankPlan('owner'),
  id: 'one',
  number: 'CR-0001',
  title: 'Improve handover',
  departmentId: 'design',
  classification: 'minor',
  revision: 1,
  version: 1,
  status: 'implemented',
  stage: '',
  requesterId: 'owner',
  effectivenessCriteria: 'No missing records',
};
const register = { rows: [cr], counts: [{ status: 'implemented', count: 1 }], total: 1, page: 1, overdue: 0 };
const renderPage = (location: string) =>
  render(
    <MemoryRouter initialEntries={[location]}>
      <Routes>
        <Route path="/changes" element={<ChangeRequests />} />
        <Route path="/changes/:id" element={<ChangeRequests />} />
      </Routes>
    </MemoryRouter>,
  );

beforeEach(() => {
  vi.spyOn(apiClient, 'getDocuments').mockResolvedValue({ data: [] } as any);
  vi.spyOn(apiClient, 'getAuditRecords').mockResolvedValue({ data: [] } as any);
  vi.spyOn(apiClient, 'getTasks').mockResolvedValue({ data: [] } as any);
  vi.spyOn(apiClient, 'changeRequests').mockImplementation(async (path) =>
    path === '/options'
      ? options
      : path === '/one'
        ? { cr, actions: ['evaluate'], reviews: [], pcars: [], attachments: [], history: [] }
        : register,
  );
});
describe('Change Requests', () => {
  it('requires the external reference for IT or product/design and permits a design department process change', async () => {
    renderPage('/changes/new');
    const department = await screen.findByLabelText('Department', { selector: 'select' });
    fireEvent.change(department, { target: { value: 'it' } });
    expect(screen.getByText(externalNotice)).toBeInTheDocument();
    expect(screen.getByLabelText('External reference (required)')).toBeRequired();
    fireEvent.change(department, { target: { value: 'design' } });
    expect(screen.queryByText(externalNotice)).not.toBeInTheDocument();
    fireEvent.click(screen.getByLabelText('Product or design change'));
    expect(screen.getByText(externalNotice)).toBeInTheDocument();
  });
  it('loads a scoped register and applies department filters', async () => {
    renderPage('/changes');
    expect(await screen.findByRole('link', { name: 'CR-0001' })).toHaveAttribute('href', '/changes/one');
    fireEvent.change(screen.getByLabelText('Department'), { target: { value: 'design' } });
    await waitFor(() =>
      expect(
        vi.mocked(apiClient.changeRequests).mock.calls.some((call) => call[0]?.includes('department=design')),
      ).toBe(true),
    );
    expect(screen.getByRole('button', { name: 'Export PDF' })).toBeInTheDocument();
  });
  it('shows the owner evaluation action and records the results with the displayed version', async () => {
    renderPage('/changes/one');
    fireEvent.click(await screen.findByRole('button', { name: 'Record effectiveness evaluation' }));
    fireEvent.change(screen.getByLabelText('Results against the approved effectiveness criteria'), {
      target: { value: 'Criteria met' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    await waitFor(() =>
      expect(
        vi
          .mocked(apiClient.changeRequests)
          .mock.calls.some((c) => c[0] === '/one/actions/evaluate' && (c[2] as any).version === 1),
      ).toBe(true),
    );
    expect(screen.queryByRole('button', { name: 'Confirm effective and close' })).not.toBeInTheDocument();
  });
});
