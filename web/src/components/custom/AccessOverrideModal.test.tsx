import { render, screen } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { apiClient } from '../../utils/api';
import { AccessOverrideModal } from './AccessOverrideModal';

describe('folder permission explanations', () => {
  beforeEach(() => {
    vi.spyOn(apiClient, 'getAccessOverrides').mockResolvedValue({ success: true, data: [] });
    vi.spyOn(apiClient, 'getUsers').mockResolvedValue({ success: true, data: [{ userId: 'vp', fullName: 'VP User', role: 'VP', isActive: true }] });
    vi.spyOn(apiClient, 'getGroups').mockResolvedValue({ success: true, data: [] });
  });

  it('describes the same administrator access and deny rules for Owner and VP', async () => {
    render(<AccessOverrideModal scope={{ folderId: 'folder' }} resourceName="Test" resourceKind="folder" ownerName="Folder Owner" vpIds={['vp']} onClose={vi.fn()} />);
    expect((await screen.findByText(/Owner: Folder Owner/)).parentElement).toHaveTextContent('automatically receives folder administrator access while assigned, like an assigned VP. Explicit deny permissions still apply.');
    expect((await screen.findByText(/Assigned VP\(s\): VP User/)).parentElement).toHaveTextContent('automatically receive folder administrator access while assigned. Explicit deny permissions still apply.');
    const vp = screen.getByText(/Assigned VP\(s\): VP User/);
    const owner = screen.getByText(/Owner: Folder Owner/);
    const manager = screen.getByText(/Assigned Manager\(s\): None/);
    expect(vp.compareDocumentPosition(owner) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(owner.compareDocumentPosition(manager) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });
});
