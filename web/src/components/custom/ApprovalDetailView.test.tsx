import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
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
});
