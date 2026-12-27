import { act, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import userEvent from '@testing-library/user-event';
import { Documents, mergeRefreshedLibraryDocument } from './Documents';
import { apiClient, setCurrentUserId } from '../../utils/api';
import { mockLibraryDocuments, mockLibraryFolders } from '../../fixtures/documentLibrary';
import { doclingApi } from '../../services/doclingApi';
import { AuthContext, type AuthContextValue } from '../../hooks/useAuth';

const TEST_USER_ID = '00000000-0000-0000-0000-000000000001';

describe('mergeRefreshedLibraryDocument', () => {
  it('discards cached preview content when the current version changes', () => {
    const current = {
      ...mockLibraryDocuments[0],
      currentVersionId: 'old-version',
      sourceUrl: 'blob:old-version',
      preview: { kind: 'pdf' as const, url: 'blob:old-version' },
    };
    const refreshed = {
      ...current,
      currentVersionId: 'new-version',
      originalDocumentId: 'SWS-26010001',
      sourceUrl: undefined,
      preview: { kind: 'unavailable' as const, message: 'Reload the current version' },
    };

    const merged = mergeRefreshedLibraryDocument(current, refreshed);

    expect(merged.originalDocumentId).toBe('SWS-26010001');
    expect(merged.preview).toEqual(refreshed.preview);
    expect(merged.sourceUrl).toBeUndefined();
  });
});

const authContextValue: AuthContextValue = {
  user: {
    userId: TEST_USER_ID,
    fullName: 'System Admin',
    email: 'admin@si-ware.com',
    role: 'Admin',
    isActive: true,
    createdAt: new Date().toISOString(),
  },
  isLoading: false,
  error: null,
  login: vi.fn(),
  loginWithGoogle: vi.fn(),
  logout: vi.fn(),
};

function LibraryLocation() {
  const location = useLocation();
  return <output data-testid="library-url">{location.pathname}{location.search}</output>;
}

function renderDocumentLibrary(initialEntry = '/documents') {
  return render(
    <MemoryRouter initialEntries={[initialEntry]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
      <AuthContext.Provider value={authContextValue}>
        <Documents />
        <LibraryLocation />
      </AuthContext.Provider>
    </MemoryRouter>,
  );
}

describe('Document Library', () => {
  beforeEach(() => {
    window.localStorage.removeItem('dms.documentLibrary.lastPreviewId');
    window.localStorage.removeItem('dms.documentLibrary.lastFolderId');
    window.localStorage.removeItem('dms.documentLibrary.lastLibraryPreviewId');
    window.localStorage.removeItem('dms.documentLibrary.lastLibraryFolderId');
    window.sessionStorage.clear();
    // Documents.tsx reads DEV_USER_ID directly (not just through useAuth) for
    // default owner/permission checks — keep it in sync with the fixed test user.
    setCurrentUserId(TEST_USER_ID);
    vi.spyOn(apiClient, 'getCurrentPageAccessRole').mockResolvedValue({
      success: true,
      data: { bypassFolderPermissions: false, canReadWriteAllFolders: true },
    });
    vi.spyOn(apiClient, 'getFolders').mockResolvedValue({
      success: true,
      data: mockLibraryFolders,
    });
    vi.spyOn(apiClient, 'getDocuments').mockResolvedValue({
      success: true,
      data: [],
    });
    vi.spyOn(apiClient, 'getDropdownLists').mockResolvedValue({
      success: true,
      data: { department: [{ label: 'Operations' }], category: [{ label: 'Process' }], tag: [] },
    });
    // Existing client-conversion tests deliberately exercise the fallback.
    // The dedicated server-preview test overrides this with a successful PDF.
    vi.spyOn(apiClient, 'getDocumentPreview').mockRejectedValue({ response: { status: 502 } });
    // Mock fixture documents are native New-DMS records by default, so the
    // optional KnowledgeTree archive action remains hidden unless a test opts
    // a specific fixture into legacy history.
    vi.spyOn(apiClient, 'getLegacyMetadataHistory').mockResolvedValue({
      success: true,
      data: {
        hasLegacyMetadataHistory: false,
        legacyDocumentId: null,
        sourceSystem: null,
        snapshots: [],
      },
    });
    vi.spyOn(apiClient, 'getUserPermissions').mockResolvedValue({
      success: true,
      data: [],
    });
    vi.spyOn(apiClient, 'getUsers').mockResolvedValue({
      success: true,
      data: [{ userId: TEST_USER_ID, fullName: 'System Admin', isActive: true }],
    });
    vi.spyOn(apiClient, 'getAuditCycles').mockResolvedValue({ success: true, data: [] });
    vi.spyOn(apiClient, 'getLibraryShortcuts').mockResolvedValue({ success: true, data: [] } as never);
    vi.spyOn(apiClient, 'extractDocId').mockResolvedValue({ success: true, data: { found: false } } as never);
    // These tests act as the seeded System Admin — grant every permission flag
    // so Upload/Rename/Delete/Submit-for-Approval stay enabled like they were
    // before per-permission UI gating existed, unless a test overrides this.
    vi.spyOn(apiClient, 'getMyEffectivePermissions').mockResolvedValue({
      success: true,
      data: {
        role: 'Admin',
        viewOnly: true, downloadReadOnly: true, downloadForEditing: true,
        upload: true, updateFile: true, updateFolder: true,
        createSubfolder: true, createParentFolder: true, addTask: true,
        deleteParentFolder: true, deleteSubfolder: true, deleteFile: true,
        submitForApproval: true, approve: true, reject: true, adminForceUnlock: true,
        copy: true, cut: true, downloadZip: true, fileCopy: true, fileCut: true,
        viewMetadataHistory: true, viewHistory: true,
        canManageBulkActions: true,
      },
    });
    vi.spyOn(doclingApi, 'uploadDocument').mockImplementation(async (file) => ({
      id: file.name.length,
      filename: file.name,
      content: `# Parsed ${file.name}\n\nLocally extracted document content.`,
    }));
    vi.spyOn(doclingApi, 'convertDocument').mockImplementation(async (file) => ({
      filename: file.name,
      content: `# Parsed ${file.name}\n\nLocally extracted document content.`,
    }));
    // The Word/PowerPoint preview path health-checks the local sidecar before
    // attempting live PDF rendering — without this mock, the health check falls
    // through to a real `fetch()` against the /ocr service that hangs/times out
    // under jsdom. Defaulting to "unavailable" matches these tests' existing
    // assumption that Office files fall back to text/markdown extraction.
    vi.spyOn(doclingApi, 'isAvailable').mockResolvedValue(false);
  });

  const fillUploadMetadata = async (user: ReturnType<typeof userEvent.setup>, description: string) => {
    await user.type(screen.getByLabelText(/Description/), description);
    await user.type(screen.getByLabelText(/^Version/), 'Rev A');
    await user.selectOptions(screen.getByLabelText(/Document Category/), 'Process');
    await user.selectOptions(screen.getByLabelText(/^Department/), 'Operations');
  };

  it('shows both mock folders', async () => {
    renderDocumentLibrary();

    expect(await screen.findByRole('button', { name: 'Folder 1' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Folder 2' })).toBeInTheDocument();
  });

  it('requires a reason before submitting an obsolete request for a released document', async () => {
    const user = userEvent.setup();
    const documentId = '1c4073b6-b0ff-4df7-a37b-e7587b3114e1';
    const versionId = '071baab6-0aa5-4f46-8c11-774574d26d4a';
    const fileName = 'Released Procedure.pdf';
    const date = '2026-12-26T10:00:00Z';
    vi.mocked(apiClient.getDocuments).mockResolvedValue({ success: true, data: [{
      documentId, currentVersionId: versionId, folderId: mockLibraryFolders[0].folderId, name: fileName, fileName,
      status: 'released', createdAt: date, updatedAt: date, uploadedAt: date,
    }] });
    const request = vi.spyOn(apiClient, 'requestObsoleteDocument').mockResolvedValue({ success: true });

    renderDocumentLibrary();
    await user.click(await screen.findByRole('button', { name: `More actions for ${fileName}` }));
    await user.click(await screen.findByRole('menuitem', { name: 'Obsolete Request' }));
    const dialog = await screen.findByRole('dialog', { name: 'Obsolete Request' });
    const reason = within(dialog).getByRole('textbox', { name: 'Reason for obsolescence' });
    const submit = within(dialog).getByRole('button', { name: 'Submit request' });
    expect(submit).toBeDisabled();
    await user.type(reason, '   ');
    expect(submit).toBeDisabled();
    expect(request).not.toHaveBeenCalled();
    await user.type(reason, 'Replaced by the revised procedure.');
    await user.click(submit);

    expect(request).toHaveBeenCalledWith(documentId, versionId, 'Replaced by the revised procedure.');
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Obsolete Request' })).not.toBeInTheDocument());
    request.mockRestore();
  });

  it('keeps the master list export hidden for a folder administrator without Full Access', async () => {
    renderDocumentLibrary();

    await screen.findByRole('navigation', { name: 'Folder location' });
    expect(screen.queryByRole('button', { name: 'Export master list' })).not.toBeInTheDocument();
  });

  it('exports the selected folder for a Full Access user', async () => {
    vi.mocked(apiClient.getCurrentPageAccessRole).mockResolvedValue({
      success: true,
      data: { bypassFolderPermissions: true },
    });
    const download = vi.spyOn(apiClient, 'downloadDocumentMasterList').mockResolvedValue(undefined);
    const folder = mockLibraryFolders[1];
    renderDocumentLibrary(`/documents?folder=${folder.folderId}`);

    await waitFor(() => expect(screen.getByRole('navigation', { name: 'Folder location' })).toHaveTextContent(folder.name));
    await userEvent.click(await screen.findByRole('button', { name: 'Export master list' }));

    expect(download).toHaveBeenCalledWith(folder.folderId);
    download.mockRestore();
  });

  it('ignores the obsolete folder key instead of restoring a stale deep folder', async () => {
    window.localStorage.setItem('dms.documentLibrary.lastFolderId', 'nested-folder');
    vi.mocked(apiClient.getFolders).mockResolvedValue({
      success: true,
      data: [
        { folderId: 'root-folder', name: 'Root Folder', ownerId: TEST_USER_ID, createdAt: '', updatedAt: '', isArchived: false },
        { folderId: 'nested-folder', parentFolderId: 'root-folder', name: 'Nested Folder', ownerId: TEST_USER_ID, createdAt: '', updatedAt: '', isArchived: false },
      ],
    });

    renderDocumentLibrary();

    expect(await screen.findByRole('button', { name: 'Root Folder' })).toHaveAttribute('aria-current', 'page');
    expect(screen.queryByRole('button', { name: 'Nested Folder' })).not.toBeInTheDocument();
  });

  it('restores the last document opened from inside the Document Library', async () => {
    window.localStorage.setItem('dms.documentLibrary.lastLibraryPreviewId', mockLibraryDocuments[0].documentId);

    renderDocumentLibrary();

    expect(await screen.findByRole('button', { name: 'Close document preview' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: mockLibraryDocuments[0].fileName })).toBeInTheDocument();
  });

  it('restores the last folder selected inside the Document Library', async () => {
    window.localStorage.setItem('dms.documentLibrary.lastLibraryFolderId', 'nested-folder');
    vi.mocked(apiClient.getFolders).mockResolvedValue({
      success: true,
      data: [
        { folderId: 'root-folder', name: 'Root Folder', ownerId: TEST_USER_ID, createdAt: '', updatedAt: '', isArchived: false },
        { folderId: 'nested-folder', parentFolderId: 'root-folder', name: 'Nested Folder', ownerId: TEST_USER_ID, createdAt: '', updatedAt: '', isArchived: false },
      ],
    });

    renderDocumentLibrary();

    expect(await screen.findByRole('button', { name: 'Nested Folder' })).toHaveAttribute('aria-current', 'page');
    await waitFor(() => expect(screen.getByTestId('library-url')).toHaveTextContent('/documents?folder=nested-folder'));
  });

  it('keeps the selected folder URL when clearing My Submissions', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary('/documents?mine=1');

    await user.click(await screen.findByRole('button', { name: /^Folder 2$/ }));

    await waitFor(() => {
      const url = screen.getByTestId('library-url').textContent ?? '';
      expect(new URL(url, 'http://localhost').searchParams.get('folder')).toBe('folder-2');
      expect(new URL(url, 'http://localhost').searchParams.has('mine')).toBe(false);
    });
    expect(screen.getByRole('button', { name: /^Folder 2$/ })).toHaveAttribute('aria-current', 'page');
  });

  it('updates the folder URL when switching from an explicit folder link', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary('/documents?folder=folder-1');
    await screen.findByRole('button', { name: /^Folder 1$/ });

    await user.click(screen.getByRole('button', { name: /^Folder 2$/ }));

    await waitFor(() => expect(screen.getByTestId('library-url')).toHaveTextContent('/documents?folder=folder-2'));
    expect(screen.getByRole('button', { name: /^Folder 2$/ })).toHaveAttribute('aria-current', 'page');
  });

  it('keeps the folder section responsive next to the document table', async () => {
    renderDocumentLibrary();

    const folderSection = await screen.findByTestId('folder-section');
    const table = await screen.findByRole('table', { name: 'Documents' });

    // The desktop width is user-resizable (draggable divider), so it comes from a
    // CSS custom property with a 14rem default rather than a fixed `md:w-56`.
    expect(folderSection).toHaveClass('w-full', 'max-h-56', 'md:w-[var(--dms-folder-pane-width,14rem)]', 'md:max-h-none');
    expect(folderSection).toBeInTheDocument();
    expect(table).toBeInTheDocument();
    expect(screen.getByRole('separator', { name: 'Resize the folder panel' })).toBeInTheDocument();
  });

  it('opens the multiple file picker from the primary Upload button', async () => {
    const user = userEvent.setup();
    const inputClick = vi.spyOn(HTMLInputElement.prototype, 'click');
    renderDocumentLibrary();

    await user.click(await screen.findByRole('button', { name: 'Upload files' }));

    expect(inputClick).toHaveBeenCalledOnce();
    expect(screen.getByLabelText('Select documents to upload')).toHaveAttribute('multiple');
  });

  it('requires metadata before saving an uploaded document', async () => {
    const user = userEvent.setup();
    const createDocument = vi.spyOn(apiClient, 'createDocument');
    renderDocumentLibrary();
    await user.upload(await screen.findByLabelText('Select documents to upload'), new File(['content'], 'Test.txt', { type: 'text/plain' }));
    await user.click(screen.getByRole('button', { name: 'Save as Draft' }));
    expect(await screen.findByText('Description is required.')).toBeInTheDocument();
    expect(createDocument).not.toHaveBeenCalled();
  });

  it.each([
    ['Evidence', 'Internal'],
    ['Template', 'Internal'],
    ['Process', 'External'],
  ])('releases %s (%s) directly in a regular folder without assigning a Doc ID', async (category, origin) => {
    const user = userEvent.setup();
    vi.mocked(apiClient.getDropdownLists).mockResolvedValue({
      success: true,
      data: { department: [{ label: 'Operations' }], category: ['Process', 'Evidence', 'Template'].map(label => ({ label })), tag: [] },
    });
    const create = vi.spyOn(apiClient, 'createDocument').mockResolvedValue({ success: true, data: { documentId: 'released-upload', status: 'draft' } });
    const upload = vi.spyOn(apiClient, 'uploadDocument').mockResolvedValue({ success: true, data: { versionId: 'released-version', status: 'released' } });
    const submit = vi.spyOn(apiClient, 'submitDocumentsForApproval').mockResolvedValue({ success: true });
    renderDocumentLibrary();
    await user.upload(await screen.findByLabelText('Select documents to upload'), new File(['DOC.NO: SWS-26090001'], 'Direct Release.txt', { type: 'text/plain' }));
    await fillUploadMetadata(user, 'File for direct release');
    await user.selectOptions(screen.getByLabelText(/Document Category/), category);
    await user.selectOptions(screen.getByRole('combobox', { name: 'Document Origin' }), origin);
    await user.click(screen.getByRole('button', { name: 'Upload and Release' }));

    const table = await screen.findByRole('table', { name: 'Documents' });
    const row = (await within(table).findByText('Direct Release.txt')).closest('tr');
    expect(row).not.toBeNull();
    expect(within(row!).getByText('Released')).toBeInTheDocument();
    expect(create).toHaveBeenCalledWith(expect.objectContaining({ category, documentOrigin: origin }));
    expect(upload).toHaveBeenCalled();
    expect(apiClient.extractDocId).not.toHaveBeenCalled();
    expect(submit).not.toHaveBeenCalled();
    create.mockRestore();
    upload.mockRestore();
    submit.mockRestore();
  });
  it('shows the requested searchable metadata columns without Size', async () => {
    renderDocumentLibrary();
    await screen.findByText('Production Shift Handover.txt');

    const headers = screen.getAllByRole('columnheader').map((header) => header.textContent?.trim());
    expect(headers).toEqual([
      '',
      'Doc ID',
      'File name',
      'Folder',
      'Department',
      'Category',
      'Owner',
      'Modified date',
      'Tags',
      'Status',
      'Actions',
    ]);
    expect(screen.getByRole('textbox', { name: 'Search documents' })).toHaveAttribute('placeholder', 'Search name, extension, owner, tags...');
    expect(screen.getAllByText('Operations').length).toBeGreaterThan(0);
    expect(screen.getAllByText('Production', { selector: 'span' }).length).toBeGreaterThan(0);
    expect(screen.getAllByText(/\d{2} \w{3} 2026, \d{2}:\d{2}/).length).toBeGreaterThanOrEqual(2);
  });

  it('truncates a long file name to one line (with the full name in a title tooltip) but wraps a long folder name', async () => {
    vi.mocked(apiClient.getFolders).mockResolvedValue({
      success: true,
      data: [
        ...mockLibraryFolders,
        {
          folderId: 'information-security-policies',
          name: 'Information Security Policies and Procedures',
          parentFolderId: 'folder-1',
          createdAt: '2026-08-25T08:00:00.000Z',
        },
      ],
    });
    renderDocumentLibrary();

    const table = await screen.findByRole('table', { name: 'Documents' });
    const fileName = within(table).getByText('Production Shift Handover.txt');
    const folderName = within(table).getByText('Information Security Policies and Procedures');

    // Truncated to keep a long name from pushing the Actions column off
    // screen (see DocumentList.tsx) — the full name is still available via
    // the title attribute rather than being silently cut off with no way to
    // read it.
    expect(fileName).toHaveClass('truncate');
    expect(fileName).toHaveAttribute('title', 'Production Shift Handover.txt');
    expect(folderName).toHaveClass('whitespace-normal', 'break-words');
    expect(folderName).not.toHaveClass('truncate');
  });

  it('keeps filenames on one line and summarizes older tags behind a tooltip', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();

    const openButton = await screen.findByRole('button', { name: /Open Calibration Procedure SOP-204\.pdf/ });
    const row = openButton.closest('tr');
    expect(row).not.toBeNull();

    expect(within(row!).getByText('Calibration Procedure SOP-204.pdf')).toHaveClass('truncate');
    expect(within(row!).getByText('Production')).toBeInTheDocument();
    expect(within(row!).getByText('Quality')).toBeInTheDocument();
    expect(within(row!).queryByText('Controlled')).not.toBeInTheDocument();

    const remainingTags = within(row!).getByLabelText(/1 more tag.*Controlled, Quality, Production/i);
    expect(remainingTags).toHaveTextContent('+1');
    expect(remainingTags.parentElement).toHaveClass('min-w-0', 'flex-wrap');
    await user.hover(remainingTags);
    expect(remainingTags).toHaveAttribute('title', 'All tags: Controlled, Quality, Production');
  });

  it('keeps Actions as the final right-aligned column inside the table scroller', async () => {
    renderDocumentLibrary();
    const table = await screen.findByRole('table', { name: 'Documents' });
    const headers = within(table).getAllByRole('columnheader');
    const firstRowCells = within(within(table).getAllByRole('row')[1]).getAllByRole('cell');

    expect(headers.at(-1)).toHaveTextContent('Actions');
    expect(headers.at(-1)).toHaveClass('text-right');
    expect(firstRowCells.at(-1)).toHaveClass('text-right');
    expect(table.parentElement).toHaveClass('overflow-x-auto');
    expect(table).toHaveClass('min-w-[1100px]', 'table-fixed');
    expect(within(table).queryByRole('columnheader', { name: 'Size' })).not.toBeInTheDocument();
  });

  it('renders icon-only Preview and a row actions menu for every visible file', async () => {
    renderDocumentLibrary();
    const table = await screen.findByRole('table', { name: 'Documents' });
    const previewButtons = within(table).getAllByRole('button', { name: /^Preview / });
    const rowMenuButtons = within(table).getAllByRole('button', { name: /^More actions for / });

    expect(previewButtons).toHaveLength(7);
    expect(rowMenuButtons).toHaveLength(7);
    previewButtons.forEach((button) => {
      expect(button).toHaveAttribute('title', 'Preview file');
      expect(button).toHaveTextContent('');
    });
    rowMenuButtons.forEach((button) => {
      expect(button).toHaveAttribute('title', 'More actions');
      expect(button).toHaveTextContent('');
    });
    expect(within(table).queryByText('View Only')).not.toBeInTheDocument();
    expect(within(table).queryByText('Download')).not.toBeInTheDocument();
  });

  it('searches case-insensitively across department, owner, tags, and folder', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();
    const search = await screen.findByRole('textbox', { name: 'Search documents' });

    await user.type(search, 'mOnA sAlEh');
    expect(screen.getByText('Quality Management Manual.docx')).toBeInTheDocument();
    expect(screen.queryByText('Production Shift Handover.txt')).not.toBeInTheDocument();

    await user.clear(search);
    await user.type(search, 'audit');
    expect(screen.getByText('Supplier Audit Checklist.doc')).toBeInTheDocument();
  });

  it('shows bulk actions for selected documents and lists every operation', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();

    await user.click(await screen.findByRole('checkbox', { name: 'Select Production Shift Handover.txt' }));
    expect(screen.getByText('1 item selected')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Actions for selected items' }));
    expect(screen.getByRole('menuitem', { name: 'Copy' })).toBeInTheDocument();
    expect(screen.getByRole('menuitem', { name: 'Delete' })).toBeInTheDocument();
    expect(screen.getByRole('menuitem', { name: 'Move' })).toBeInTheDocument();
    expect(screen.getByRole('menuitem', { name: 'Rename' })).toBeEnabled();
  });

  it('shows folder context menu with rename, copy, move, and delete options', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();

    const folder1Button = await screen.findByRole('button', { name: /Actions for Folder 1/i });
    await user.click(folder1Button);

    expect(screen.getByRole('menuitem', { name: 'Rename' })).toBeInTheDocument();
    expect(screen.getByRole('menuitem', { name: 'Copy' })).toBeInTheDocument();
    // Labeled "Move" for consistency with the same action elsewhere (the
    // document row menu already called it Move) — the underlying action key
    // is still 'cut'.
    expect(screen.getByRole('menuitem', { name: 'Move' })).toBeInTheDocument();
    expect(screen.getByRole('menuitem', { name: 'Delete' })).toBeInTheDocument();
  });

  it('selects all visible documents from the header and disables multi-item rename', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();
    await screen.findByText('Production Shift Handover.txt');

    await user.click(screen.getByRole('checkbox', { name: 'Select all visible documents' }));
    expect(screen.getByText('7 items selected')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Actions for selected items' }));
    expect(screen.getByRole('menuitem', { name: 'Rename' })).toHaveAttribute('aria-disabled', 'true');
  });

  it('lets users hide and restore optional metadata columns', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();
    await screen.findByText('Production Shift Handover.txt');

    await user.click(screen.getByRole('button', { name: 'Columns' }));
    await user.click(screen.getByRole('menuitemcheckbox', { name: 'Owner' }));
    expect(screen.queryByRole('columnheader', { name: 'Owner' })).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Columns' }));
    await user.click(screen.getByRole('menuitemcheckbox', { name: 'Owner' }));
    expect(screen.getByRole('columnheader', { name: 'Owner' })).toBeInTheDocument();
  });

  it('uploads multiple files through the existing API flow into the selected folder', async () => {
    const user = userEvent.setup();
    vi.spyOn(apiClient, 'createDocument')
      .mockResolvedValueOnce({ success: true, data: { documentId: 'uploaded-one', status: 'draft' } })
      .mockResolvedValueOnce({ success: true, data: { documentId: 'uploaded-two', status: 'draft' } });
    const upload = vi.spyOn(apiClient, 'uploadDocument')
      .mockResolvedValueOnce({ success: true, data: { versionId: 'version-one' } })
      .mockResolvedValueOnce({ success: true, data: { versionId: 'version-two' } });
    renderDocumentLibrary();

    const files = [
      new File(['first'], 'Incoming Audit.pdf', { type: 'application/pdf' }),
      new File(['second'], 'Training Pack.pdf', { type: 'application/pdf' }),
    ];
    await user.upload(screen.getByLabelText('Select documents to upload'), files);
    await fillUploadMetadata(user, 'Test upload batch');
    await user.click(screen.getByRole('button', { name: 'Save as Draft' }));

    expect(await screen.findByText('Incoming Audit.pdf')).toBeInTheDocument();
    expect(screen.getByText('Training Pack.pdf')).toBeInTheDocument();
    expect(upload).toHaveBeenCalledTimes(2);
    expect(upload).toHaveBeenNthCalledWith(1, 'uploaded-one', files[0], 'Rev A', undefined, undefined);
    expect(upload).toHaveBeenNthCalledWith(2, 'uploaded-two', files[1], 'Rev A', undefined, undefined);
    expect(doclingApi.convertDocument).toHaveBeenCalledTimes(2);

    await user.click(screen.getByRole('button', { name: 'Preview Incoming Audit.pdf' }));
    expect(await screen.findByRole('heading', { name: 'Incoming Audit.pdf' })).toBeInTheDocument();
  });

  it('shows an uploaded image itself instead of Docling placeholder Markdown', async () => {
    const user = userEvent.setup();
    vi.spyOn(apiClient, 'createDocument').mockResolvedValue({
      success: true,
      data: { documentId: 'uploaded-image', status: 'draft' },
    });
    vi.spyOn(apiClient, 'uploadDocument').mockResolvedValue({
      success: true,
      data: { versionId: 'uploaded-image-version' },
    });
    vi.mocked(doclingApi.uploadDocument).mockResolvedValue({
      id: 81,
      filename: 'Si-Ware Logo.jpg',
      content: '<!-- image -->',
    });
    renderDocumentLibrary();
    const image = new File(['image-bytes'], 'Si-Ware Logo.jpg', { type: 'image/jpeg' });

    await user.upload(screen.getByLabelText('Select documents to upload'), image);
    await fillUploadMetadata(user, 'Logo image upload');
    await user.click(screen.getByRole('button', { name: 'Save as Draft' }));
    await user.click(await screen.findByRole('button', { name: 'Preview Si-Ware Logo.jpg' }));

    expect(screen.getByRole('img', { name: 'Si-Ware Logo.jpg' })).toBeInTheDocument();
    expect(screen.queryByText('<!-- image -->')).not.toBeInTheDocument();
  });

  it('shows active Docling conversion progress while a file is being parsed', async () => {
    const user = userEvent.setup();
    vi.spyOn(apiClient, 'createDocument').mockResolvedValue({
      success: true,
      data: { documentId: 'processing-document', status: 'draft' },
    });
    vi.spyOn(apiClient, 'uploadDocument').mockResolvedValue({
      success: true,
      data: { versionId: 'processing-version' },
    });
    let finishParsing!: (document: { id: number; filename: string; content: string }) => void;
    vi.mocked(doclingApi.convertDocument).mockImplementation(
      () => new Promise((resolve) => {
        finishParsing = resolve;
      }),
    );
    renderDocumentLibrary();
    const file = new File(['pending'], 'cpu-conversion.pdf', { type: 'application/pdf' });

    await user.upload(screen.getByLabelText('Select documents to upload'), file);
    await fillUploadMetadata(user, 'Pending conversion test');
    await user.click(screen.getByRole('button', { name: 'Save as Draft' }));

    const status = await screen.findByRole('status', { name: 'Converting document with Docling' });
    expect(status).toHaveTextContent('Converting cpu-conversion.pdf locally with Docling');
    expect(screen.getAllByRole('button', { name: 'Converting...' }).every((button) => button.hasAttribute('disabled'))).toBe(true);

    await act(async () => {
      finishParsing({
        id: 31,
        filename: file.name,
        content: '# CPU conversion complete',
      });
    });
    expect(await screen.findByText(file.name)).toBeInTheDocument();
  });

  it('restores an uploaded document from the API after the library remounts', async () => {
    const user = userEvent.setup();
    const uploadedAt = '2026-07-26T10:00:00.000Z';
    const persistedDocument = {
      documentId: 'persisted-upload',
      currentVersionId: 'persisted-version',
      folderId: 'folder-1',
      name: 'Persistent Upload',
      title: 'Persistent Upload',
      fileName: 'Persistent Upload.txt',
      fileSize: 18,
      contentType: 'text/plain',
      status: 'draft',
      uploadedBy: '00000000-0000-0000-0000-000000000001',
      uploadedAt,
      createdAt: uploadedAt,
      updatedAt: uploadedAt,
    };
    vi.mocked(apiClient.getDocuments)
      .mockResolvedValueOnce({ success: true, data: [] })
      .mockResolvedValue({ success: true, data: [persistedDocument] });
    vi.spyOn(apiClient, 'createDocument').mockResolvedValue({
      success: true,
      data: { documentId: persistedDocument.documentId, status: 'draft', createdAt: uploadedAt },
    });
    vi.spyOn(apiClient, 'uploadDocument').mockResolvedValue({
      success: true,
      data: { versionId: persistedDocument.currentVersionId },
    });
    const fetchDocumentFile = vi.spyOn(apiClient, 'getDocumentFile').mockResolvedValue({
      blob: new Blob(['Persistent source restored after reload'], { type: persistedDocument.contentType }),
      fileName: persistedDocument.fileName,
    });

    const firstRender = renderDocumentLibrary();
    await user.upload(
      await screen.findByLabelText('Select documents to upload'),
      new File(['persistent upload'], persistedDocument.fileName, { type: persistedDocument.contentType }),
    );
    await fillUploadMetadata(user, 'Persistent upload test');
    await user.click(screen.getByRole('button', { name: 'Save as Draft' }));
    expect(await screen.findByText(persistedDocument.fileName)).toBeInTheDocument();

    firstRender.unmount();
    renderDocumentLibrary();

    expect(await screen.findByText(persistedDocument.fileName)).toBeInTheDocument();
    expect(apiClient.getDocuments).toHaveBeenCalledTimes(3);

    await user.click(screen.getByRole('button', { name: `Preview ${persistedDocument.fileName}` }));

    expect(await screen.findByText('Persistent source restored after reload', { selector: 'pre' })).toBeInTheDocument();
    expect(screen.queryByText('Preview unavailable')).not.toBeInTheDocument();
    expect(fetchDocumentFile).toHaveBeenCalledWith(
      persistedDocument.documentId,
      persistedDocument.currentVersionId,
      expect.any(AbortSignal),
    );
    expect(doclingApi.convertDocument).toHaveBeenCalledOnce();
  });

  it('restores a persisted Office preview through Docling', async () => {
    const user = userEvent.setup();
    const persistedOfficeDocument = {
      documentId: 'persisted-presentation',
      currentVersionId: 'persisted-presentation-version',
      folderId: 'folder-1',
      name: 'Persisted Operations Review Q3',
      title: 'Persisted Operations Review Q3',
      fileName: 'Persisted Operations Review Q3.pptx',
      fileSize: 24,
      contentType: 'application/vnd.openxmlformats-officedocument.presentationml.presentation',
      status: 'draft',
      uploadedBy: '00000000-0000-0000-0000-000000000001',
      uploadedAt: '2026-07-27T08:00:00.000Z',
      createdAt: '2026-07-27T08:00:00.000Z',
      updatedAt: '2026-07-27T08:00:00.000Z',
    };
    vi.mocked(apiClient.getDocuments).mockResolvedValue({
      success: true,
      data: [persistedOfficeDocument],
    });
    const fetchDocumentFile = vi.spyOn(apiClient, 'getDocumentFile').mockResolvedValue({
      blob: new Blob(['stored-presentation'], { type: persistedOfficeDocument.contentType }),
      fileName: persistedOfficeDocument.fileName,
    });

    renderDocumentLibrary();
    await user.click(await screen.findByRole('button', { name: `Preview ${persistedOfficeDocument.fileName}` }));

    expect(await screen.findByRole('heading', { name: `Parsed ${persistedOfficeDocument.fileName}` })).toBeInTheDocument();
    expect(screen.queryByText('Preview unavailable')).not.toBeInTheDocument();
    expect(fetchDocumentFile).toHaveBeenCalledWith(
      persistedOfficeDocument.documentId,
      persistedOfficeDocument.currentVersionId,
      expect.any(AbortSignal),
    );
    expect(doclingApi.convertDocument).toHaveBeenCalledWith(
      expect.objectContaining({ name: persistedOfficeDocument.fileName }),
      expect.any(AbortSignal),
    );
    expect(doclingApi.uploadDocument).not.toHaveBeenCalled();
  });

  it('routes a persisted macro-enabled Word document through PDF conversion', async () => {
    const user = userEvent.setup();
    const persistedMacroDocument = {
      documentId: 'persisted-word-macro',
      currentVersionId: 'persisted-word-macro-version',
      folderId: 'folder-1',
      name: 'PAC Phase 1 Test Report',
      title: 'PAC Phase 1 Test Report',
      fileName: 'PAC_Phase1_TestReport_20121216_rev1p0.docm',
      fileSize: 6584044,
      contentType: 'application/vnd.ms-word.document.macroenabled.12',
      status: 'draft',
      uploadedBy: TEST_USER_ID,
      uploadedAt: '2012-11-20T09:40:00.000Z',
      createdAt: '2012-11-20T09:40:00.000Z',
      updatedAt: '2012-12-18T13:36:00.000Z',
    };
    vi.mocked(apiClient.getDocuments).mockResolvedValue({
      success: true,
      data: [persistedMacroDocument],
    });
    vi.spyOn(apiClient, 'getDocumentFile').mockResolvedValue({
      blob: new Blob(['macro-enabled-word'], { type: persistedMacroDocument.contentType }),
      fileName: persistedMacroDocument.fileName,
    });
    vi.mocked(doclingApi.isAvailable).mockResolvedValue(true);
    const convertToPdf = vi.spyOn(doclingApi, 'convertToPdf').mockResolvedValue(
      new Blob(['converted-pdf'], { type: 'application/pdf' }),
    );

    renderDocumentLibrary();
    await user.click(await screen.findByRole('button', { name: `Preview ${persistedMacroDocument.fileName}` }));

    await waitFor(() => {
      expect(convertToPdf).toHaveBeenCalledWith(
        expect.any(Blob),
        persistedMacroDocument.fileName,
      );
    });
    expect(doclingApi.convertDocument).not.toHaveBeenCalled();
  });

  it('loads a persisted Office preview through the server without downloading the source into the browser', async () => {
    const persistedOfficeDocument = {
      documentId: '11111111-1111-4111-8111-111111111111',
      currentVersionId: '22222222-2222-4222-8222-222222222222',
      ownerId: '33333333-3333-4333-8333-333333333333',
      owner: { userId: '33333333-3333-4333-8333-333333333333', fullName: 'Tamer Elsherif' },
      folderId: 'folder-1',
      name: 'Large legacy document',
      title: 'Large legacy document',
      fileName: 'Large legacy document.doc',
      fileSize: 8_000_000,
      contentType: 'application/msword',
      status: 'draft',
      uploadedBy: TEST_USER_ID,
      uploadedAt: '2012-11-20T09:40:00.000Z',
      createdAt: '2012-11-20T09:40:00.000Z',
      updatedAt: '2012-12-18T13:36:00.000Z',
    };
    vi.mocked(apiClient.getDocuments).mockReset().mockResolvedValue({ success: true, data: [] });
    vi.spyOn(apiClient, 'getDocument').mockResolvedValue({
      success: true,
      data: persistedOfficeDocument,
    });
    const fetchDocumentFile = vi.spyOn(apiClient, 'getDocumentFile').mockResolvedValue({
      blob: new Blob(['large-legacy-source'], { type: persistedOfficeDocument.contentType }),
      fileName: persistedOfficeDocument.fileName,
    });
    const fetchPreview = vi.mocked(apiClient.getDocumentPreview).mockResolvedValue(
      new Blob(['server-rendered-pdf'], { type: 'application/pdf' }),
    );
    const clientConversion = vi.spyOn(doclingApi, 'convertToPdf');

    renderDocumentLibrary(`/documents?preview=${persistedOfficeDocument.documentId}`);

    await waitFor(() => expect(fetchPreview).toHaveBeenCalledWith(
      persistedOfficeDocument.documentId,
      persistedOfficeDocument.currentVersionId,
      expect.any(AbortSignal),
    ));
    expect(fetchDocumentFile).not.toHaveBeenCalled();
    expect(clientConversion).not.toHaveBeenCalled();
    expect(apiClient.getDocuments).not.toHaveBeenCalled();
    expect(await screen.findByText('Tamer Elsherif')).toBeInTheDocument();
    expect(screen.queryByText('A. Khaled')).not.toBeInTheDocument();
  });

  it('routes a persisted legacy Excel workbook through PDF conversion', async () => {
    const user = userEvent.setup();
    const persistedLegacyWorkbook = {
      documentId: 'persisted-legacy-workbook',
      currentVersionId: 'persisted-legacy-workbook-version',
      folderId: 'folder-1',
      name: 'NeoMEMS Gyro Workbook',
      title: 'NeoMEMS Gyro Workbook',
      fileName: 'CW.NeoMEMS.2-Axis Gyro.4-21-13.xls',
      fileSize: 35328,
      contentType: 'application/vnd.ms-excel',
      status: 'draft',
      uploadedBy: TEST_USER_ID,
      uploadedAt: '2014-03-03T22:09:00.000Z',
      createdAt: '2013-12-21T01:45:00.000Z',
      updatedAt: '2014-03-03T22:09:00.000Z',
    };
    vi.mocked(apiClient.getDocuments).mockResolvedValue({
      success: true,
      data: [persistedLegacyWorkbook],
    });
    vi.spyOn(apiClient, 'getDocumentFile').mockResolvedValue({
      blob: new Blob(['legacy-excel'], { type: persistedLegacyWorkbook.contentType }),
      fileName: persistedLegacyWorkbook.fileName,
    });
    vi.mocked(doclingApi.isAvailable).mockResolvedValue(true);
    const convertToPdf = vi.spyOn(doclingApi, 'convertToPdf').mockResolvedValue(
      new Blob(['converted-pdf'], { type: 'application/pdf' }),
    );

    renderDocumentLibrary();
    await user.click(await screen.findByRole('button', { name: `Preview ${persistedLegacyWorkbook.fileName}` }));

    await waitFor(() => {
      expect(convertToPdf).toHaveBeenCalledWith(
        expect.any(Blob),
        persistedLegacyWorkbook.fileName,
      );
    });
    expect(doclingApi.convertDocument).not.toHaveBeenCalled();
  });

  it('cancels a persisted Office conversion when the preview closes', async () => {
    const user = userEvent.setup();
    const persistedOfficeDocument = {
      documentId: 'pending-presentation',
      currentVersionId: 'pending-presentation-version',
      folderId: 'folder-1',
      name: 'Pending Operations Review',
      title: 'Pending Operations Review',
      fileName: 'Pending Operations Review.pptx',
      fileSize: 24,
      contentType: 'application/vnd.openxmlformats-officedocument.presentationml.presentation',
      status: 'draft',
      uploadedBy: '00000000-0000-0000-0000-000000000001',
      uploadedAt: '2026-07-27T08:00:00.000Z',
      createdAt: '2026-07-27T08:00:00.000Z',
      updatedAt: '2026-07-27T08:00:00.000Z',
    };
    vi.mocked(apiClient.getDocuments).mockResolvedValue({
      success: true,
      data: [persistedOfficeDocument],
    });
    vi.spyOn(apiClient, 'getDocumentFile').mockResolvedValue({
      blob: new Blob(['stored-presentation'], { type: persistedOfficeDocument.contentType }),
      fileName: persistedOfficeDocument.fileName,
    });
    let conversionSignal: AbortSignal | undefined;
    vi.mocked(doclingApi.convertDocument).mockImplementation((_file, signal) => {
      conversionSignal = signal;
      return new Promise((_resolve, reject) => {
        signal?.addEventListener('abort', () => reject(new DOMException('Aborted', 'AbortError')));
      });
    });

    renderDocumentLibrary();
    await user.click(await screen.findByRole('button', { name: `Preview ${persistedOfficeDocument.fileName}` }));
    await waitFor(() => expect(doclingApi.convertDocument).toHaveBeenCalledOnce());
    await user.click(screen.getByRole('button', { name: 'Close document preview' }));

    expect(conversionSignal?.aborted).toBe(true);
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('copies selected documents to a destination with a safe name', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();
    await user.click(await screen.findByRole('checkbox', { name: 'Select Production Shift Handover.txt' }));
    await user.click(screen.getByRole('button', { name: 'Actions for selected items' }));
    await user.click(screen.getByRole('menuitem', { name: 'Copy' }));
    await user.type(screen.getByRole('combobox', { name: 'Search destination folders' }), 'Folder 2');
    await user.click(screen.getByRole('option', { name: /Folder 2/i }));
    await user.click(screen.getByRole('button', { name: 'Copy items' }));
    await user.click(screen.getByRole('button', { name: 'Folder 2' }));

    expect(await screen.findByText('Production Shift Handover Copy.txt')).toBeInTheDocument();
  });

  it('moves selected documents to the chosen folder', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();
    await user.click(await screen.findByRole('checkbox', { name: 'Select Production Shift Handover.txt' }));
    await user.click(screen.getByRole('button', { name: 'Actions for selected items' }));
    await user.click(screen.getByRole('menuitem', { name: 'Move' }));
    await user.type(screen.getByRole('combobox', { name: 'Search destination folders' }), 'Folder 2');
    await user.click(screen.getByRole('option', { name: /Folder 2/i }));
    await user.click(screen.getByRole('button', { name: 'Move items' }));

    expect(screen.queryByText('Production Shift Handover.txt')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Folder 2' }));
    expect(await screen.findByText('Production Shift Handover.txt')).toBeInTheDocument();
  });

  it('wraps full matching and selected destination paths in the move dialog', async () => {
    const user = userEvent.setup();
    vi.mocked(apiClient.getFolders).mockResolvedValue({
      success: true,
      data: [
        ...mockLibraryFolders,
        { ...mockLibraryFolders[1], folderId: 'procedures', parentFolderId: 'folder-2', name: 'Quality Management Procedures' },
        { ...mockLibraryFolders[1], folderId: 'hr', parentFolderId: 'procedures', name: 'Human Resources and Administration' },
        { ...mockLibraryFolders[1], folderId: 'hiring-forms', parentFolderId: 'hr', name: 'Hiring Forms' },
        { ...mockLibraryFolders[1], folderId: 'hiring-records', parentFolderId: 'hr', name: 'Hiring Records' },
      ],
    });
    renderDocumentLibrary();
    await user.click(await screen.findByRole('checkbox', { name: 'Select Production Shift Handover.txt' }));
    await user.click(screen.getByRole('button', { name: 'Actions for selected items' }));
    await user.click(screen.getByRole('menuitem', { name: 'Move' }));

    const dialog = within(screen.getByRole('dialog', { name: 'Move selected item' }));
    await user.type(dialog.getByRole('combobox', { name: 'Search destination folders' }), 'hiring');
    const path = 'Folder 2 / Quality Management Procedures / Human Resources and Administration / Hiring Forms';
    const option = dialog.getByRole('option', { name: path });
    expect(within(option).getByText(path)).toHaveClass('whitespace-normal', 'break-words');
    expect(dialog.getByRole('option', { name: path.replace('Forms', 'Records') })).toBeInTheDocument();

    await user.click(option);
    const selected = dialog.getByText('Selected:');
    expect(selected).toHaveTextContent(path);
    expect(selected).toHaveClass('whitespace-normal', 'break-words');
  });

  it('copies folders through the context menu to a destination', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();

    const folder1Menu = await screen.findByRole('button', { name: /Actions for Folder 1/i });
    await user.click(folder1Menu);
    await user.click(screen.getByRole('menuitem', { name: 'Copy' }));
    await user.type(screen.getByRole('combobox', { name: 'Search destination folders' }), 'Folder 2');
    await user.click(screen.getByRole('option', { name: /Folder 2/i }));
    await user.click(screen.getByRole('button', { name: 'Copy items' }));

    await user.click(screen.getByRole('button', { name: 'Expand all folders' }));
    expect(await screen.findByRole('button', { name: 'Folder 1 Copy' })).toBeInTheDocument();
  });

  it('deletes selected documents only after confirmation', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();
    await user.click(await screen.findByRole('checkbox', { name: 'Select Production Shift Handover.txt' }));
    await user.click(screen.getByRole('button', { name: 'Actions for selected items' }));
    await user.click(screen.getByRole('menuitem', { name: 'Delete' }));
    expect(screen.getByText(/Type/)).toBeInTheDocument();
    await user.type(screen.getByPlaceholderText('DELETE'), 'DELETE');
    await user.click(screen.getByRole('button', { name: 'Delete items' }));

    expect(screen.queryByText('Production Shift Handover.txt')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Actions for selected items' })).not.toBeInTheDocument();
  });

  it('renames one selected document while preserving its extension', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();
    await user.click(await screen.findByRole('checkbox', { name: 'Select Production Shift Handover.txt' }));
    await user.click(screen.getByRole('button', { name: 'Actions for selected items' }));
    await user.click(screen.getByRole('menuitem', { name: 'Rename' }));
    const nameInput = screen.getByRole('textbox', { name: 'New name' });
    await user.clear(nameInput);
    await user.type(nameInput, 'Updated Shift Handover.txt');
    await user.click(screen.getByRole('button', { name: 'Rename item' }));

    expect(await screen.findByText('Updated Shift Handover.txt')).toBeInTheDocument();
    expect(screen.queryByText('Production Shift Handover.txt')).not.toBeInTheDocument();
  });

  it('requires an explicit confirmation before changing a file extension', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();
    await user.click(await screen.findByRole('checkbox', { name: 'Select Production Shift Handover.txt' }));
    await user.click(screen.getByRole('button', { name: 'Actions for selected items' }));
    await user.click(screen.getByRole('menuitem', { name: 'Rename' }));
    const nameInput = screen.getByRole('textbox', { name: 'New name' });
    await user.clear(nameInput);
    await user.type(nameInput, 'Updated Shift Handover.pdf');
    await user.click(screen.getByRole('button', { name: 'Rename item' }));

    expect(screen.getByRole('alert')).toHaveTextContent(/extension can make the file unreadable/i);
    expect(screen.getByText('Production Shift Handover.txt')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Change extension' }));
    expect(await screen.findByText('Updated Shift Handover.pdf')).toBeInTheDocument();
  });

  it('renames a selected folder and keeps its documents associated', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();

    await user.click(await screen.findByRole('button', { name: 'Actions for Folder 1' }));
    await user.click(screen.getByRole('menuitem', { name: 'Rename' }));
    const nameInput = screen.getByRole('textbox', { name: 'New name' });
    await user.clear(nameInput);
    await user.type(nameInput, 'Operations Records');
    await user.click(screen.getByRole('button', { name: 'Rename item' }));

    expect(screen.getByRole('button', { name: 'Operations Records' })).toBeInTheDocument();
    expect(screen.getAllByText('Operations Records').length).toBeGreaterThan(1);
  });

  it('warns before deleting a selected non-empty folder', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();

    await user.click(await screen.findByRole('button', { name: 'Actions for Folder 1' }));
    await user.click(screen.getByRole('menuitem', { name: 'Delete' }));

    expect(screen.getByText(/selection contains a non-empty folder/i)).toBeInTheDocument();
  });

  it('disables uploads when every folder has been deleted', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();

    await user.click(await screen.findByRole('button', { name: 'Actions for Folder 1' }));
    await user.click(screen.getByRole('menuitem', { name: 'Delete' }));
    await user.type(screen.getByPlaceholderText('DELETE'), 'DELETE');
    await user.click(screen.getByRole('button', { name: 'Delete items' }));
    await user.click(await screen.findByRole('button', { name: 'Actions for Folder 2' }));
    await user.click(screen.getByRole('menuitem', { name: 'Delete' }));
    await user.type(screen.getByPlaceholderText('DELETE'), 'DELETE');
    await user.click(screen.getByRole('button', { name: 'Delete items' }));

    await waitFor(() => expect(screen.getByText('No folders yet')).toBeInTheDocument());
    expect(screen.getByRole('button', { name: 'Upload files' })).toBeDisabled();
  });

  it('does not add folder selection checkboxes', async () => {
    renderDocumentLibrary();
    await screen.findByRole('button', { name: 'Folder 1' });

    expect(screen.queryByRole('checkbox', { name: 'Select Folder 1' })).not.toBeInTheDocument();
    expect(screen.queryByRole('checkbox', { name: 'Select Folder 2' })).not.toBeInTheDocument();
  });

  it('shows only the documents in the selected folder', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();

    expect(await screen.findByText('Production Shift Handover.txt')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Folder 2' }));

    expect(await screen.findByText('Incident Response Notes.txt')).toBeInTheDocument();
    expect(screen.queryByText('Production Shift Handover.txt')).not.toBeInTheDocument();
  });

  it('opens a document preview without leaving the library', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();

    const previewButton = await screen.findByRole('button', { name: 'Preview Production Shift Handover.txt' });
    await user.click(previewButton);

    const dialog = await screen.findByRole(
      'dialog',
      { name: 'Production Shift Handover.txt' },
      { timeout: 10_000 },
    );
    expect(dialog).toBeInTheDocument();
    const url = new URL(screen.getByTestId('library-url').textContent ?? '', 'http://localhost');
    expect(url.searchParams.get('preview')).toBe('folder-1-txt');
    expect(url.searchParams.get('folder')).toBe('folder-1');
    const previewTitle = within(dialog).getByRole('heading', { name: 'Production Shift Handover.txt' });
    expect(previewTitle).toHaveClass('whitespace-nowrap');
    expect(previewTitle).not.toHaveClass('truncate');
    const actionToolbar = within(dialog).getByTestId('document-preview-actions');
    expect(actionToolbar).toHaveClass('flex-nowrap', 'overflow-x-auto');
    expect(actionToolbar).not.toHaveClass('flex-wrap');
    expect(screen.getByTestId('document-preview-overlay')).toHaveClass('lg:left-[var(--dms-sidebar-width,286px)]');
    expect(screen.getByTestId('document-preview-overlay')).not.toHaveClass('lg:left-[286px]');
    // The library remains mounted so closing the modal restores the same
    // selection/focus, but is correctly hidden from assistive technology while
    // the full-screen document dialog owns focus.
    expect(screen.getByTestId('folder-section')).toBeInTheDocument();
    expect(screen.getByText(/Production Shift Handover/, { selector: 'pre' })).toBeInTheDocument();
    expect(screen.getByText('3.4 KB')).toBeInTheDocument();
    expect(within(dialog).getByText('Daily production handover notes')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Close document preview' })).toHaveFocus();
    expect(screen.queryByRole('button', { name: 'Actions for selected items' })).not.toBeInTheDocument();
  });

  it('keeps the preview filename on one line and reveals all tags from the remainder badge', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();

    await user.click(await screen.findByRole('button', { name: 'Preview Calibration Procedure SOP-204.pdf' }));
    const dialog = await screen.findByRole('dialog', { name: 'Calibration Procedure SOP-204.pdf' });

    const previewTitle = within(dialog).getByRole('heading', { name: 'Calibration Procedure SOP-204.pdf' });
    expect(previewTitle).toHaveClass('whitespace-nowrap');
    expect(previewTitle).not.toHaveClass('truncate');
    expect(within(dialog).getByText('Production')).toBeInTheDocument();
    expect(within(dialog).getByText('Quality')).toBeInTheDocument();
    expect(within(dialog).queryByText('Controlled')).not.toBeInTheDocument();

    const remainingTags = within(dialog).getByLabelText(/1 more tag.*Controlled, Quality, Production/i);
    expect(remainingTags).toHaveTextContent('+1');
    await user.hover(remainingTags);
    expect(remainingTags).toHaveAttribute('title', 'All tags: Controlled, Quality, Production');
  });

  it('keeps native History separate and hides Metadata History for a native document', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();

    await user.click(await screen.findByRole('button', { name: 'Preview Production Shift Handover.txt' }));
    await waitFor(() => expect(apiClient.getLegacyMetadataHistory).toHaveBeenCalledWith('folder-1-txt'));

    expect(screen.getByRole('button', { name: 'View version history of Production Shift Handover.txt' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /legacy metadata history/i })).not.toBeInTheDocument();
  });

  it('places imported Metadata History beside but separate from native Version History', async () => {
    const user = userEvent.setup();
    vi.mocked(apiClient.getLegacyMetadataHistory).mockResolvedValue({
      success: true,
      data: {
        hasLegacyMetadataHistory: true,
        legacyDocumentId: 230,
        sourceSystem: 'KnowledgeTree',
        snapshots: [{
          metadataVersionId: 9316,
          metadataVersion: 15,
          snapshotDate: '2018-12-10T12:09:47Z',
          legacyContentVersionId: 3390,
          isCurrentAtMigration: true,
          sourceSystem: 'KnowledgeTree',
          fields: [{ name: 'Authors', value: 'Mostafa Medhat' }],
        }],
      },
    });
    vi.spyOn(apiClient, 'getDocument').mockResolvedValue({
      success: true,
      data: { versions: [] },
    });
    renderDocumentLibrary();

    await user.click(await screen.findByRole('button', { name: 'Preview Production Shift Handover.txt' }));
    const nativeHistory = screen.getByRole('button', { name: 'View version history of Production Shift Handover.txt' });
    const legacyHistory = await screen.findByRole('button', { name: 'View legacy metadata history of Production Shift Handover.txt' });
    expect(nativeHistory.compareDocumentPosition(legacyHistory) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();

    await user.click(legacyHistory);
    expect(screen.getByRole('heading', { name: 'Legacy Metadata History' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Version History' })).not.toBeInTheDocument();
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('heading', { name: 'Legacy Metadata History' })).not.toBeInTheDocument();
    expect(screen.getByRole('dialog', { name: 'Production Shift Handover.txt' })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'View version history of Production Shift Handover.txt' }));
    expect(await screen.findByRole('heading', { name: 'Version History' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Legacy Metadata History' })).not.toBeInTheDocument();
  });

  it('fills the preview workspace and gives the PDF viewer all remaining space', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();
    await user.click(await screen.findByRole('button', { name: 'Preview Calibration Procedure SOP-204.pdf' }));

    const overlay = await screen.findByTestId('document-preview-overlay', {}, { timeout: 10_000 });
    const body = screen.getByTestId('document-preview-body');
    const viewerWorkspace = document.getElementById('dms-printable-preview');

    expect(overlay).toHaveClass('fixed', 'inset-y-0', 'overflow-hidden');
    expect(body).toHaveClass('min-h-0', 'flex-1', 'overflow-hidden');
    expect(viewerWorkspace).toHaveClass('h-full', 'w-full');
    expect(viewerWorkspace?.className).not.toMatch(/65vh|min-h-\[/);
    expect(document.body.style.overflow).toBe('hidden');

  });

  it('keeps read-only document downloads working', async () => {
    const user = userEvent.setup();
    let downloadedFileName = '';
    const downloadClick = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      downloadedFileName = this.download;
    });
    renderDocumentLibrary();

    await user.click(await screen.findByRole('button', { name: 'More actions for Calibration Procedure SOP-204.pdf' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Download' }));

    expect(downloadClick).toHaveBeenCalledOnce();
    expect(downloadedFileName).toBe('Calibration Procedure SOP-204.pdf');
  });

  it('keeps row selection unchanged when Preview or Download actions are used', async () => {
    const user = userEvent.setup();
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
    renderDocumentLibrary();
    const checkbox = await screen.findByRole('checkbox', { name: 'Select Production Shift Handover.txt' });

    await user.click(screen.getByRole('button', { name: 'More actions for Production Shift Handover.txt' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Download' }));
    expect(checkbox).not.toBeChecked();
    await user.click(screen.getByRole('button', { name: 'Preview Production Shift Handover.txt' }));
    await user.click(screen.getByRole('button', { name: 'Close document preview' }));
    expect(checkbox).not.toBeChecked();
  });

  it('copies a direct file URL without workflow return parameters', async () => {
    const user = userEvent.setup();
    const writeText = vi.spyOn(navigator.clipboard, 'writeText').mockResolvedValue();
    renderDocumentLibrary('/documents?preview=folder-1-txt&returnTo=%2Fapprovals');

    await user.click(await screen.findByRole('button', { name: 'Copy file link' }));

    expect(writeText).toHaveBeenCalledWith(`${window.location.origin}/documents?preview=folder-1-txt`);
    expect(screen.getByRole('heading', { name: 'Production Shift Handover.txt' })).toBeInTheDocument();
  });

  it('closes the preview and returns to the normal library view', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();

    const previewButton = await screen.findByRole('button', { name: 'Preview Production Shift Handover.txt' });
    await user.click(previewButton);
    await user.click(screen.getByRole('button', { name: 'Close document preview' }));

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(screen.getByText('Production Shift Handover.txt')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByTestId('library-url')).toHaveTextContent('/documents?folder=folder-1'));
    expect(screen.getByTestId('library-url')).not.toHaveTextContent('preview=');
    expect(previewButton).toHaveFocus();
    expect(document.body.style.overflow).not.toBe('hidden');
  });

  it('keeps the name filter working with mock documents', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();
    await screen.findByText('Production Shift Handover.txt');

    await user.type(screen.getByRole('textbox', { name: 'Search documents' }), 'Calibration Procedure');

    expect(screen.getByText('Calibration Procedure SOP-204.pdf')).toBeInTheDocument();
    expect(screen.queryByText('Quality Management Manual.docx')).not.toBeInTheDocument();
  });

  it('keeps the status filter working with mock documents', async () => {
    const user = userEvent.setup();
    renderDocumentLibrary();
    await screen.findByText('Production Shift Handover.txt');

    await user.selectOptions(screen.getByRole('combobox', { name: 'Filter documents by status' }), 'draft');

    expect(screen.getByText('Operations Review Q2.pptx')).toBeInTheDocument();
    expect(screen.queryByText('Calibration Procedure SOP-204.pdf')).not.toBeInTheDocument();
  });

  it('shows an inline fallback when a linked live preview cannot be loaded', async () => {
    vi.spyOn(apiClient, 'getDocument').mockRejectedValue(new Error('offline'));
    renderDocumentLibrary('/documents?preview=live-document-id');

    expect(await screen.findByRole('dialog')).toBeInTheDocument();
    expect(screen.getByText(/server may be offline/i)).toBeInTheDocument();
  });
});
