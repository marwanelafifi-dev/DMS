import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { apiClient } from '../../utils/api';
import { EvidenceLinksModal } from './EvidenceLinksModal';

describe('EvidenceLinksModal', () => {
  beforeEach(() => {
    vi.spyOn(apiClient, 'getEvidenceLinks').mockResolvedValue({ success: true, data: [{ evidenceLinkId: 'link-1', documentId: 'old', title: 'Old process', programmeYear: 2026, deletedAt: '2026-12-01' }] });
    vi.spyOn(apiClient, 'getDocuments').mockResolvedValue({ success: true, data: [{ documentId: 'new', folderId: 'parent', title: 'New process', fileName: 'New process.pdf' }] });
    vi.spyOn(apiClient, 'getAuditCycles').mockResolvedValue({ success: true, data: [{ auditCycleId: 'cycle', name: 'Audit 2027', standard: 'ISO 9001:2015', status: 'active' }] });
    vi.spyOn(apiClient, 'createEvidenceLink').mockResolvedValue({ success: true });
    vi.spyOn(apiClient, 'deleteEvidenceLink').mockResolvedValue({ success: true });
  });

  const open = (canEdit = true) => render(<EvidenceLinksModal documentId="evidence" parentFolderId="parent" standard="ISO 9001:2015" currentCycleId="cycle" canEdit={canEdit} onClose={vi.fn()} onChanged={vi.fn()} />);

  it('shows a deleted target and adds a link for the selected cycle', async () => {
    const user = userEvent.setup();
    open();
    expect(await screen.findByText('Old process')).toBeInTheDocument();
    expect(screen.getByText(/In Recycle Bin/)).toBeInTheDocument();
    await user.selectOptions(screen.getByLabelText('Policy or process document'), 'new');
    await user.click(screen.getByRole('button', { name: 'Add link' }));
    await waitFor(() => expect(apiClient.createEvidenceLink).toHaveBeenCalledWith({ evidenceDocumentId: 'evidence', relatedDocumentId: 'new', auditCycleId: 'cycle' }));
  });

  it('requires confirmation before removing a link', async () => {
    const user = userEvent.setup();
    open();
    await user.click(await screen.findByRole('button', { name: 'Remove link to Old process' }));
    expect(apiClient.deleteEvidenceLink).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: 'Confirm remove' }));
    await waitFor(() => expect(apiClient.deleteEvidenceLink).toHaveBeenCalledWith('link-1'));
  });

  it('does not offer changes without edit permission', async () => {
    open(false);
    expect(await screen.findByText('Old process')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Remove link/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add link' })).not.toBeInTheDocument();
  });
});
