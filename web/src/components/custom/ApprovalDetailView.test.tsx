import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import userEvent from '@testing-library/user-event';
import { apiClient } from '../../utils/api';
import { ApprovalDetailView } from './ApprovalDetailView';

vi.mock('../../hooks/usePageAccess', () => ({ usePageAccess: () => ({ canApprove: true, canReject: true }) }));

describe('VP review detail', () => {
  beforeEach(() => {
    vi.spyOn(apiClient, 'getApproval').mockResolvedValue({ success: true, data: {
      approvalId: 'approval', documentId: 'doc', versionId: 'version', fileName: 'Procedure.pdf',
      ownerName: 'Owner', createdAt: '2026-12-11T00:00:00Z', currentStage: 'vp_approval', status: 'pending',
      canMakeVpDecision: false,
    } });
  });

  const show = () => render(<MemoryRouter><ApprovalDetailView approvalId="approval" documentId="doc" users={[]} groups={[]} onClose={vi.fn()} onChanged={vi.fn()} /></MemoryRouter>);

  it('shows monitoring access without VP decision controls', async () => {
    show();
    expect(await screen.findByText(/Only an assigned VP reviewer can approve or request correction/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Approve & Release/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Request Correction/i })).not.toBeInTheDocument();
  });

  it('offers the decision controls to an assigned VP', async () => {
    vi.mocked(apiClient.getApproval).mockResolvedValue({ success: true, data: { fileName: 'Procedure.pdf', createdAt: '2026-12-11', currentStage: 'vp_approval', status: 'pending', canMakeVpDecision: true } });
    show();
    expect(await screen.findByRole('button', { name: /Approve & Release/i })).toBeEnabled();
    expect(screen.getByRole('button', { name: /Request Correction/i })).toBeEnabled();
  });

  it('shows the requester reason and a final obsolete decision for an obsolete request', async () => {
    vi.mocked(apiClient.getApproval).mockResolvedValue({ success: true, data: {
      fileName: 'Procedure.pdf', createdAt: '2026-12-11', currentStage: 'final_release', status: 'released',
      isObsoleteRequest: true, submissionNote: 'Process retired.',
    } });
    const approve = vi.spyOn(apiClient, 'qaFinalRelease').mockResolvedValue({ success: true });
    show();
    expect(await screen.findByText(/Process retired/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Route to VP Approval' })).toBeEnabled();
    expect(screen.getByRole('button', { name: 'Reject Obsolete Request' })).toBeEnabled();
    await userEvent.click(screen.getByRole('button', { name: 'Mark Obsolete' }));
    await userEvent.click(screen.getByRole('button', { name: 'Confirm Obsolete' }));
    expect(approve).toHaveBeenCalledWith('approval', 'doc', undefined);
    approve.mockRestore();
  });
});
