import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { apiClient } from '../../utils/api';
import { EditFolderModal } from './EditFolderModal';

vi.mock('./TagSelector', () => ({ TagSelector: () => null }));

const folderId = '11111111-1111-4111-8111-111111111111';
const ownerId = '22222222-2222-4222-8222-222222222222';

describe('EditFolderModal manager selection', () => {
  beforeEach(() => {
    vi.spyOn(apiClient, 'getUsers').mockResolvedValue({ success: true, data: [
      { userId: ownerId, fullName: 'Belal Magdy', role: 'User', isActive: true },
      { userId: '33333333-3333-4333-8333-333333333333', fullName: 'Manager User', role: 'Manager', isActive: true },
    ] });
    vi.spyOn(apiClient, 'getDropdownList').mockResolvedValue({ success: true, data: [] });
    vi.spyOn(apiClient, 'getFolder').mockResolvedValue({ success: true, data: { folderId, managerIds: [] } });
    vi.spyOn(apiClient, 'getMyEffectivePermissions').mockResolvedValue({ success: true, data: { canChangeFolderOwner: true, managePermissions: true } });
    vi.spyOn(apiClient, 'updateFolderMetadata').mockResolvedValue({ success: true, data: {} });
  });

  afterEach(() => vi.restoreAllMocks());

  it('allows the folder owner to be explicitly selected and saved as a manager', async () => {
    const user = userEvent.setup();
    render(<EditFolderModal folderId={folderId} folderName="Customer Support" initialOwnerId={ownerId} onClose={vi.fn()} onSaved={vi.fn()} />);
    const search = await screen.findByPlaceholderText('Search managers…');
    await user.type(search, 'belal');
    await user.click(screen.getByRole('checkbox', { name: 'Belal Magdy' }));
    await user.click(screen.getByRole('button', { name: 'Save Changes' }));
    await waitFor(() => expect(apiClient.updateFolderMetadata).toHaveBeenCalledWith(folderId, expect.objectContaining({ ownerId, managerIds: [ownerId] })));
  });
});

describe('folder VP assignments', () => {
  afterEach(() => vi.restoreAllMocks());

  it('loads saved reviewers and submits the selected VP assignments', async () => {
    vi.spyOn(apiClient, 'getUsers').mockResolvedValue({ success: true, data: [
      { userId: 'vp1', fullName: 'First VP', role: 'VP', isActive: true },
      { userId: 'vp2', fullName: 'Second VP', role: 'VP', isActive: true },
    ] } as any);
    vi.spyOn(apiClient, 'getDropdownList').mockResolvedValue({ success: true, data: [] } as any);
    vi.spyOn(apiClient, 'getFolder').mockResolvedValue({ success: true, data: { managerIds: [], vpIds: ['vp1'] } } as any);
    vi.spyOn(apiClient, 'getMyEffectivePermissions').mockResolvedValue({ success: true, data: { managePermissions: true } } as any);
    const save = vi.spyOn(apiClient, 'updateFolderMetadata').mockResolvedValue({ success: true } as any);
    render(<EditFolderModal folderId="folder-1" folderName="Procedures" onClose={vi.fn()} onSaved={vi.fn()} />);
    const user = userEvent.setup();
    const first = await screen.findByRole('checkbox', { name: 'First VP (VP)' });
    expect(first).toBeChecked();
    await user.click(first);
    await user.click(screen.getByRole('checkbox', { name: 'Second VP (VP)' }));
    await user.click(screen.getByRole('button', { name: 'Save Changes' }));
    await waitFor(() => expect(save).toHaveBeenCalledWith('folder-1', expect.objectContaining({ vpIds: ['vp2'] })));
  });

  it('does not allow saving if folder assignments failed to load', async () => {
    vi.spyOn(apiClient, 'getUsers').mockResolvedValue({ success: true, data: [] } as any);
    vi.spyOn(apiClient, 'getDropdownList').mockResolvedValue({ success: true, data: [] } as any);
    vi.spyOn(apiClient, 'getFolder').mockRejectedValue(new Error('unavailable'));
    vi.spyOn(apiClient, 'getMyEffectivePermissions').mockResolvedValue({ success: true, data: { managePermissions: true } } as any);
    render(<EditFolderModal folderId="folder-1" folderName="Procedures" onClose={vi.fn()} onSaved={vi.fn()} />);
    expect(await screen.findByText('Could not load folder settings. Close this window and try again.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save Changes' })).toBeDisabled();
  });

  it('offers only active VP users while retaining previously assigned reviewers', async () => {
    vi.spyOn(apiClient, 'getUsers').mockResolvedValue({ success: true, data: [
      { userId: 'vp1', fullName: 'Active VP', role: 'VP', isActive: true },
      { userId: 'other', fullName: 'Ordinary User', role: 'User', isActive: true },
      { userId: 'inactive', fullName: 'Inactive VP', role: 'VP', isActive: false },
      { userId: 'previous', fullName: 'Previous Reviewer', role: 'Manager', isActive: false },
    ] } as any);
    vi.spyOn(apiClient, 'getDropdownList').mockResolvedValue({ success: true, data: [] } as any);
    vi.spyOn(apiClient, 'getFolder').mockResolvedValue({ success: true, data: { managerIds: [], vpIds: ['previous'] } } as any);
    vi.spyOn(apiClient, 'getMyEffectivePermissions').mockResolvedValue({ success: true, data: { managePermissions: true } } as any);
    const save = vi.spyOn(apiClient, 'updateFolderMetadata').mockResolvedValue({ success: true } as any);
    render(<EditFolderModal folderId="folder-1" folderName="Procedures" onClose={vi.fn()} onSaved={vi.fn()} />);
    expect(await screen.findByRole('checkbox', { name: 'Active VP (VP)' })).not.toBeChecked();
    expect(screen.getByRole('checkbox', { name: /Previous Reviewer.*existing assignment/ })).toBeChecked();
    expect(screen.queryByRole('checkbox', { name: /Ordinary User/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('checkbox', { name: /Inactive VP/ })).not.toBeInTheDocument();
    const user = userEvent.setup();
    await user.click(screen.getByRole('checkbox', { name: /Previous Reviewer.*existing assignment/ }));
    await user.click(screen.getByRole('checkbox', { name: 'Active VP (VP)' }));
    await user.click(screen.getByRole('button', { name: 'Save Changes' }));
    await waitFor(() => expect(save).toHaveBeenCalledWith('folder-1', expect.objectContaining({ vpIds: ['vp1'] })));
  });

  it('lets users edit folder metadata without changing reviewer assignments', async () => {
    vi.spyOn(apiClient, 'getUsers').mockResolvedValue({ success: true, data: [
      { userId: 'manager', fullName: 'Manager User', role: 'Manager', isActive: true },
      { userId: 'vp', fullName: 'VP User', role: 'VP', isActive: true },
    ] } as any);
    vi.spyOn(apiClient, 'getDropdownList').mockResolvedValue({ success: true, data: [] } as any);
    vi.spyOn(apiClient, 'getFolder').mockResolvedValue({ success: true, data: { managerIds: ['manager'], vpIds: ['vp'] } } as any);
    vi.spyOn(apiClient, 'getMyEffectivePermissions').mockResolvedValue({ success: true, data: { managePermissions: false } } as any);
    const save = vi.spyOn(apiClient, 'updateFolderMetadata').mockResolvedValue({ success: true } as any);
    render(<EditFolderModal folderId="folder-1" folderName="Procedures" onClose={vi.fn()} onSaved={vi.fn()} />);
    expect(await screen.findByRole('checkbox', { name: 'Manager User' })).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: 'VP User (VP)' })).toBeDisabled();
    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: 'Save Changes' }));
    await waitFor(() => expect(save).toHaveBeenCalledWith('folder-1', expect.objectContaining({ managerIds: ['manager'], vpIds: ['vp'] })));
  });
});
