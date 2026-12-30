import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { AuthContext, type AuthContextValue } from '../../hooks/useAuth';
import { apiClient, setCurrentUserId } from '../../utils/api';
import { Tasks } from './Tasks';

const userId = '00000000-0000-0000-0000-000000000001';
const task = {
  taskId: '10000000-0000-0000-0000-000000000001',
  title: 'PCAR modal behavior probe',
  description: 'Issue description',
  tags: ['Quality'],
  taskType: 'pcar',
  approvalId: '30000000-0000-0000-0000-000000000001',
  documentId: '20000000-0000-0000-0000-000000000001',
  assignedToId: userId,
  assignedBy: userId,
  status: 'open',
  priority: 'medium',
  dueDate: '2026-12-31',
  createdAt: '2026-01-01T00:00:00Z',
};

const auth: AuthContextValue = {
  user: { userId, fullName: 'System Admin', email: 'system@si-ware.com', role: 'Full Access', isActive: true, createdAt: '2026-01-01' },
  isLoading: false,
  error: null,
  login: vi.fn(),
  loginWithGoogle: vi.fn(),
  logout: vi.fn(),
};

describe('PCAR true modal behavior', () => {
  beforeEach(() => {
    const storage = new Map<string, string>();
    Object.defineProperty(window, 'localStorage', {
      configurable: true,
      value: {
        getItem: (key: string) => storage.get(key) ?? null,
        setItem: (key: string, value: string) => storage.set(key, value),
        removeItem: (key: string) => storage.delete(key),
        clear: () => storage.clear(),
      } as unknown as Storage,
    });
    setCurrentUserId(userId);
    vi.spyOn(apiClient, 'getTasks').mockResolvedValue({ success: true, data: [task], totalCount: 1, totalPages: 1 } as any);
    vi.spyOn(apiClient, 'getUsers').mockResolvedValue({ success: true, data: [{ userId, fullName: 'System Admin' }] } as any);
    vi.spyOn(apiClient, 'getGroups').mockResolvedValue({ success: true, data: [] } as any);
    vi.spyOn(apiClient, 'getGroupsForUser').mockResolvedValue({ success: true, data: [] } as any);
    vi.spyOn(apiClient, 'getDocuments').mockResolvedValue({ success: true, data: [{ documentId: task.documentId, folderId: 'folder', name: 'document.pdf', title: 'document.pdf', fileName: 'document.pdf', currentVersionId: 'version' }] } as any);
    vi.spyOn(apiClient, 'getFolders').mockResolvedValue({ success: true, data: [] } as any);
    vi.spyOn(apiClient, 'getTaskAttachments').mockResolvedValue({ success: true, data: [] } as any);
    vi.spyOn(apiClient, 'getTask').mockResolvedValue({ success: true, data: { ...task, linkedDocuments: [], linkedFolders: [] } } as any);
    vi.spyOn(apiClient, 'updateTask').mockResolvedValue({ success: true, data: {} } as any);
    vi.spyOn(apiClient, 'verifyPcar').mockResolvedValue({ success: true, data: {} } as any);
    vi.spyOn(apiClient, 'getDropdownList').mockResolvedValue({ success: true, data: [{ label: 'Quality' }, { label: 'Review' }] } as any);
    vi.spyOn(apiClient, 'getCurrentPageAccessRole').mockResolvedValue({ success: true, data: { role: 'Full Access', canViewPcar: true, canManageAllTasks: true, canCreateTasks: true } } as any);
  });

  const renderHighlightedPcar = () => render(
    <MemoryRouter initialEntries={[`/pcars?highlight=${task.taskId}`]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
      <AuthContext.Provider value={auth}><Tasks mode="pcar" /></AuthContext.Provider>
    </MemoryRouter>,
  );

  it('counts the entire Tasks register and resets to filtered page one from a later page', async () => {
    const user = userEvent.setup();
    const completed = Array.from({ length: 10 }, (_, index) => ({
      ...task, taskId: `completed-${index}`, taskType: 'task', title: `Completed task ${index}`, status: 'done',
    }));
    const open = Array.from({ length: 3 }, (_, index) => ({
      ...task, taskId: `open-${index}`, taskType: 'task', title: `Open task ${index}`, status: 'open',
    }));
    const registerStats = { total: 13, open: 3, done: 10, inProgress: 0, overdue: 0 };
    vi.mocked(apiClient.getTasks).mockImplementation(async (params) => ({
      success: true,
      data: params.status === 'open' || params.page === 2 ? open : completed,
      totalCount: params.status === 'open' ? 3 : 13,
      totalPages: params.status === 'open' ? 1 : 2,
      registerStats,
    }));

    render(
      <MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <AuthContext.Provider value={auth}><Tasks mode="tasks" /></AuthContext.Provider>
      </MemoryRouter>,
    );
    expect(await screen.findByText('Page 1 of 2 (13 total tasks)')).toBeInTheDocument();
    expect(within(screen.getByText('Open', { exact: true, selector: 'p' }).parentElement!).getByText('3')).toBeInTheDocument();
    expect(screen.queryByText('Open task 0')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Next' }));
    expect(await screen.findByText('Page 2 of 2 (13 total tasks)')).toBeInTheDocument();
    await user.selectOptions(screen.getByRole('combobox', { name: 'Filter tasks by status' }), 'open');

    expect(await screen.findByText('Page 1 of 1 (3 matching tasks)')).toBeInTheDocument();
    expect(screen.getByText('Open task 0')).toBeInTheDocument();
    expect(apiClient.getTasks).toHaveBeenLastCalledWith(expect.objectContaining({ register: 'tasks', page: 1, status: 'open' }));
    expect(within(screen.getByText('Completed', { exact: true, selector: 'p' }).parentElement!).getByText('10')).toBeInTheDocument();
  });

  it('does not close on backdrop click and closes from its X control', async () => {
    const user = userEvent.setup();
    renderHighlightedPcar();

    expect(await screen.findByRole('heading', { name: task.title })).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('button', { name: 'Remove tag Quality' })).toBeInTheDocument());
    const overlay = document.querySelector<HTMLElement>('[data-modal-overlay="true"]');
    expect(overlay).not.toBeNull();
    await user.click(overlay!);
    expect(screen.getByText('Issue Description')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByText('Issue Description')).not.toBeInTheDocument());
  });

  it('closes on Escape', async () => {
    renderHighlightedPcar();
    expect(await screen.findByRole('heading', { name: task.title })).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('button', { name: 'Remove tag Quality' })).toBeInTheDocument());

    fireEvent.keyDown(window, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByText('Issue Description')).not.toBeInTheDocument());
  });

  it('saves tag changes and displays them again after reopening the PCAR', async () => {
    const user = userEvent.setup();
    let storedTags = ['Quality'];
    vi.mocked(apiClient.getTasks).mockImplementation(async () => ({ success: true, data: [{ ...task, tags: storedTags }], totalCount: 1, totalPages: 1 } as any));
    vi.mocked(apiClient.updateTask).mockImplementation(async (_taskId, payload) => {
      storedTags = payload.tags;
      return { success: true, data: {} } as any;
    });
    renderHighlightedPcar();

    expect(await screen.findByRole('heading', { name: task.title })).toBeInTheDocument();
    await user.click(await screen.findByRole('button', { name: 'Add tag Review' }));
    await user.click(screen.getByRole('button', { name: 'Save Documentation' }));
    await waitFor(() => expect(apiClient.updateTask).toHaveBeenCalledWith(task.taskId, expect.objectContaining({ tags: ['Quality', 'Review'] })));

    await user.click(screen.getByRole('button', { name: 'Close' }));
    await user.click(await screen.findByText(task.title));
    expect(await screen.findByRole('button', { name: 'Remove tag Review' })).toBeInTheDocument();
  });

  it('requires evidence before a PCAR can be submitted for verification', async () => {
    const pcar = { ...task, taskType: 'pcar', approvalId: undefined, status: 'open' };
    vi.mocked(apiClient.getTasks).mockResolvedValue({ success: true, data: [pcar], totalCount: 1, totalPages: 1 } as any);
    vi.mocked(apiClient.getTask).mockResolvedValue({ success: true, data: { ...pcar, linkedDocuments: [], linkedFolders: [] } } as any);
    render(
      <MemoryRouter initialEntries={[`/pcars?highlight=${pcar.taskId}`]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <AuthContext.Provider value={auth}><Tasks mode="pcar" /></AuthContext.Provider>
      </MemoryRouter>,
    );

    expect(await screen.findByText(/No evidence attached yet/i)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Submit evidence for verification' })).toBeDisabled();
  });

  it('keeps normal task completion separate from PCAR fields and requires an attachment only for evidence actions', async () => {
    const normalTask = { ...task, taskType: 'correction', approvalId: undefined, title: 'Correct a document title' };
    vi.mocked(apiClient.getTasks).mockResolvedValue({ success: true, data: [normalTask], totalCount: 1, totalPages: 1 } as any);
    vi.mocked(apiClient.getTask).mockResolvedValue({ success: true, data: { ...normalTask, linkedDocuments: [], linkedFolders: [] } } as any);
    render(
      <MemoryRouter initialEntries={[`/tasks?highlight=${normalTask.taskId}`]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <AuthContext.Provider value={auth}><Tasks /></AuthContext.Provider>
      </MemoryRouter>,
    );

    expect(await screen.findByRole('heading', { name: normalTask.title })).toBeInTheDocument();
    expect(screen.queryByText('Root Cause Analysis')).not.toBeInTheDocument();
    expect(screen.queryByText('PCAR Status')).not.toBeInTheDocument();
    expect(screen.getByLabelText(/Completion comment/i)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Add attachment' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Complete task' })).toBeDisabled();
  });

  it('allows a General task to complete without an attachment', async () => {
    const normalTask = { ...task, taskType: 'task', approvalId: undefined, title: 'Review team documents' };
    vi.mocked(apiClient.getTasks).mockResolvedValue({ success: true, data: [normalTask], totalCount: 1, totalPages: 1 } as any);
    vi.mocked(apiClient.getTask).mockResolvedValue({ success: true, data: { ...normalTask, linkedDocuments: [], linkedFolders: [] } } as any);
    render(
      <MemoryRouter initialEntries={[`/tasks?highlight=${normalTask.taskId}`]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <AuthContext.Provider value={auth}><Tasks /></AuthContext.Provider>
      </MemoryRouter>,
    );

    expect(await screen.findByRole('heading', { name: normalTask.title })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Complete task' })).toBeEnabled();
  });

  it('keeps an unfinished completion comment after the task dialog is closed', async () => {
    const user = userEvent.setup();
    const normalTask = { ...task, taskType: 'task', approvalId: undefined, title: 'Draft completion notes' };
    vi.mocked(apiClient.getTasks).mockResolvedValue({ success: true, data: [normalTask], totalCount: 1, totalPages: 1 } as any);
    vi.mocked(apiClient.getTask).mockResolvedValue({ success: true, data: { ...normalTask, linkedDocuments: [], linkedFolders: [] } } as any);
    render(
      <MemoryRouter initialEntries={[`/tasks?highlight=${normalTask.taskId}`]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <AuthContext.Provider value={auth}><Tasks /></AuthContext.Provider>
      </MemoryRouter>,
    );

    const comment = await screen.findByLabelText(/Completion comment/i);
    await user.type(comment, 'Waiting for final evidence upload.');
    await user.click(screen.getByRole('button', { name: 'Close' }));
    await user.click(await screen.findByText(normalTask.title));

    expect(await screen.findByLabelText(/Completion comment/i)).toHaveValue('Waiting for final evidence upload.');
    expect(screen.getByText('Saved automatically for this task on this device.')).toBeInTheDocument();
  });

  it('turns a pasted numbered task description into readable steps', async () => {
    const normalTask = {
      ...task,
      taskType: 'task',
      approvalId: undefined,
      title: 'Update controlled documents',
      description: '1-Download the current documents.&#x20; 2-Update the process documents.&#x20; 3-Add the review-table entry.4-Upload the approved versions.',
    };
    vi.mocked(apiClient.getTasks).mockResolvedValue({ success: true, data: [normalTask], totalCount: 1, totalPages: 1 } as any);
    vi.mocked(apiClient.getTask).mockResolvedValue({ success: true, data: { ...normalTask, linkedDocuments: [], linkedFolders: [] } } as any);
    render(
      <MemoryRouter initialEntries={[`/tasks?highlight=${normalTask.taskId}`]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <AuthContext.Provider value={auth}><Tasks /></AuthContext.Provider>
      </MemoryRouter>,
    );

    await screen.findByRole('heading', { name: normalTask.title });
    const steps = screen.getByRole('list', { name: 'Task steps' });
    expect(steps).toHaveTextContent('Download the current documents.');
    expect(steps).toHaveTextContent('Update the process documents.');
    expect(steps).toHaveTextContent('Add the review-table entry.');
    expect(steps).toHaveTextContent('Upload the approved versions.');
    expect(steps).not.toHaveTextContent('4-Upload the approved versions.');
    expect(screen.getByText('4 steps')).toBeInTheDocument();
  });

  it('preserves headings, paragraphs and evidence lines in a saved description', async () => {
    const normalTask = {
      ...task,
      taskType: 'task',
      approvalId: undefined,
      title: 'Customer Support changes and evidence',
      description: [
        '1-SOP Updates:',
        'Ensure the SOP includes quarterly meetings.',
        '',
        'Add a new section titled Templates.',
        '',
        '2-Required Evidence:',
        'Monthly KPI reports.',
        'Quarterly review records.',
        'Blank copies of all templates listed in the SOP.',
      ].join('\r\n'),
    };
    vi.mocked(apiClient.getTasks).mockResolvedValue({ success: true, data: [normalTask], totalCount: 1, totalPages: 1 });
    vi.mocked(apiClient.getTask).mockResolvedValue({ success: true, data: { ...normalTask, linkedDocuments: [], linkedFolders: [] } });
    render(
      <MemoryRouter initialEntries={[`/tasks?highlight=${normalTask.taskId}`]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <AuthContext.Provider value={auth}><Tasks /></AuthContext.Provider>
      </MemoryRouter>,
    );

    const steps = within(await screen.findByRole('list', { name: 'Task steps' }));
    expect(steps.getByText('SOP Updates:').tagName).toBe('STRONG');
    expect(steps.getByText('Required Evidence:').tagName).toBe('STRONG');
    const instructions = steps.getByText(/Ensure the SOP/);
    expect(instructions).toHaveClass('whitespace-pre-wrap');
    expect(instructions.textContent).toBe('Ensure the SOP includes quarterly meetings.\n\nAdd a new section titled Templates.');
    const evidence = steps.getByText(/Monthly KPI reports/);
    expect(evidence).toHaveClass('whitespace-pre-wrap');
    expect(evidence.textContent).toBe('Monthly KPI reports.\nQuarterly review records.\nBlank copies of all templates listed in the SOP.');
  });

  it('shows Quality/Auditor verification controls only when the dedicated permission is granted', async () => {
    const pcar = { ...task, taskType: 'pcar', approvalId: undefined, status: 'submitted', submittedById: 'response-author', assignedToId: 'assigned-user' };
    vi.mocked(apiClient.getTasks).mockResolvedValue({ success: true, data: [pcar], totalCount: 1, totalPages: 1 } as any);
    vi.mocked(apiClient.getTask).mockResolvedValue({ success: true, data: { ...pcar, linkedDocuments: [], linkedFolders: [] } } as any);
    vi.mocked(apiClient.getTaskAttachments).mockResolvedValue({ success: true, data: [{ attachmentId: 'evidence', fileName: 'evidence.pdf', createdAt: '2026-01-01' }] } as any);
    vi.mocked(apiClient.getCurrentPageAccessRole).mockResolvedValue({ success: true, data: { role: 'Full Access', canViewPcar: true, canManageAllTasks: true, canCreateTasks: true, canVerifyPcars: true } } as any);
    render(
      <MemoryRouter initialEntries={[`/pcars?highlight=${pcar.taskId}`]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <AuthContext.Provider value={auth}><Tasks mode="pcar" /></AuthContext.Provider>
      </MemoryRouter>,
    );

    expect(await screen.findByRole('button', { name: 'Approve and close' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Return with notes' })).toBeInTheDocument();
    expect(screen.getByLabelText(/Corrective-action effectiveness/i)).toBeInTheDocument();

    await userEvent.setup().click(screen.getByRole('button', { name: 'Return with notes' }));
    expect(apiClient.verifyPcar).not.toHaveBeenCalled();
  });

  it('closes the folder search results when the user clicks elsewhere or presses Escape', async () => {
    const user = userEvent.setup();
    vi.mocked(apiClient.getFolders).mockResolvedValue({
      success: true,
      data: [{ folderId: 'folder-1', name: 'Quality Management System' }],
    } as any);
    vi.mocked(apiClient.getCurrentPageAccessRole).mockResolvedValue({
      success: true,
      data: { role: 'Full Access', canViewPcar: true, canManageAllTasks: true, canCreateTasks: true, canCreatePcars: true },
    } as any);
    render(
      <MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <AuthContext.Provider value={auth}><Tasks mode="pcar" /></AuthContext.Provider>
      </MemoryRouter>,
    );

    const raisePcar = await screen.findByRole('button', { name: /Raise PCAR/i });
    await user.click(raisePcar);
    const folderSearch = screen.getByPlaceholderText('Search folder name or full path...');
    await user.click(folderSearch);
    expect(await screen.findByRole('button', { name: 'Quality Management System' })).toBeInTheDocument();

    fireEvent.mouseDown(document.body);
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Quality Management System' })).not.toBeInTheDocument());

    await user.click(folderSearch);
    expect(await screen.findByRole('button', { name: 'Quality Management System' })).toBeInTheDocument();
    fireEvent.keyDown(folderSearch, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Quality Management System' })).not.toBeInTheDocument());
  });

  it('limits PCAR files to released documents in the selected folder', async () => {
    const user = userEvent.setup();
    vi.mocked(apiClient.getFolders).mockResolvedValue({
      success: true,
      data: [
        { folderId: 'quality-folder', name: 'Quality' },
        { folderId: 'engineering-folder', name: 'Engineering' },
      ],
    } as any);
    vi.mocked(apiClient.getDocuments).mockResolvedValue({
      success: true,
      data: [
        { documentId: 'released-quality', folderId: 'quality-folder', name: 'released-procedure.pdf', title: 'Released procedure', fileName: 'released-procedure.pdf', status: 'released' },
        { documentId: 'draft-quality', folderId: 'quality-folder', name: 'draft-procedure.pdf', title: 'Draft procedure', fileName: 'draft-procedure.pdf', status: 'draft' },
        { documentId: 'released-engineering', folderId: 'engineering-folder', name: 'released-design.pdf', title: 'Released design', fileName: 'released-design.pdf', status: 'released' },
      ],
    } as any);
    vi.mocked(apiClient.getCurrentPageAccessRole).mockResolvedValue({
      success: true,
      data: { role: 'Full Access', canViewPcar: true, canManageAllTasks: true, canCreateTasks: true, canCreatePcars: true },
    } as any);
    render(
      <MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <AuthContext.Provider value={auth}><Tasks mode="pcar" /></AuthContext.Provider>
      </MemoryRouter>,
    );

    await user.click(await screen.findByRole('button', { name: /Raise PCAR/i }));
    await user.click(screen.getByPlaceholderText('Search folder name or full path...'));
    await user.click(await screen.findByRole('button', { name: 'Quality' }));

    await user.click(screen.getByPlaceholderText('Search file name, folder path, or Document ID...'));
    expect(await screen.findByRole('button', { name: 'Quality / released-procedure.pdf' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /draft-procedure\.pdf/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Engineering / released-design.pdf' })).not.toBeInTheDocument();
  });

  it('shows only released files and supports document-ID search when no folder is selected', async () => {
    const user = userEvent.setup();
    vi.mocked(apiClient.getDocuments).mockResolvedValue({
      success: true,
      data: [
        { documentId: 'released-file', folderId: 'folder', name: 'released.pdf', title: 'Released file', fileName: 'released.pdf', originalDocumentId: 'SWS-25120007', status: 'released' },
        { documentId: 'draft-file', folderId: 'folder', name: 'draft.pdf', title: 'Draft file', fileName: 'draft.pdf', originalDocumentId: 'SWS-25120008', status: 'draft' },
      ],
    } as any);
    vi.mocked(apiClient.getCurrentPageAccessRole).mockResolvedValue({
      success: true,
      data: { role: 'Full Access', canViewPcar: true, canManageAllTasks: true, canCreateTasks: true, canCreatePcars: true },
    } as any);
    render(
      <MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <AuthContext.Provider value={auth}><Tasks mode="pcar" /></AuthContext.Provider>
      </MemoryRouter>,
    );

    await user.click(await screen.findByRole('button', { name: /Raise PCAR/i }));
    const documentSearch = screen.getByPlaceholderText('Search file name, folder path, or Document ID...');
    await user.type(documentSearch, 'SWS-25120007');

    expect(await screen.findByRole('button', { name: /released\.pdf.*SWS-25120007/i })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /draft\.pdf/i })).not.toBeInTheDocument();
  });

  it('lets a normal task link any file from the selected folder and dismisses the file picker', async () => {
    const user = userEvent.setup();
    vi.mocked(apiClient.getFolders).mockResolvedValue({
      success: true,
      data: [
        { folderId: 'quality-folder', name: 'Quality' },
        { folderId: 'engineering-folder', name: 'Engineering' },
      ],
    } as any);
    vi.mocked(apiClient.getDocuments).mockResolvedValue({
      success: true,
      data: [
        { documentId: 'draft-quality', folderId: 'quality-folder', name: 'draft-procedure.pdf', title: 'Draft procedure', fileName: 'draft-procedure.pdf', status: 'draft' },
        { documentId: 'released-engineering', folderId: 'engineering-folder', name: 'released-design.pdf', title: 'Released design', fileName: 'released-design.pdf', status: 'released' },
      ],
    } as any);
    render(
      <MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <AuthContext.Provider value={auth}><Tasks mode="tasks" /></AuthContext.Provider>
      </MemoryRouter>,
    );

    await user.click(await screen.findByRole('button', { name: /New Task/i }));
    await user.click(screen.getByPlaceholderText('Search folder name or full path...'));
    await user.click(await screen.findByRole('button', { name: 'Quality' }));

    const documentSearch = screen.getByPlaceholderText('Search file name, folder path, or Document ID...');
    await user.click(documentSearch);
    expect(await screen.findByRole('button', { name: 'Quality / draft-procedure.pdf' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Engineering / released-design.pdf' })).not.toBeInTheDocument();

    fireEvent.mouseDown(document.body);
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Quality / draft-procedure.pdf' })).not.toBeInTheDocument());
    await user.click(documentSearch);
    fireEvent.keyDown(documentSearch, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Quality / draft-procedure.pdf' })).not.toBeInTheDocument());
    await user.type(documentSearch, 'Draft procedure');
    await user.click(await screen.findByRole('button', { name: 'Quality / draft-procedure.pdf' }));
    expect(screen.getByRole('button', { name: /Quality \/ draft-procedure\.pdf ×/ })).toBeInTheDocument();
  });

  it('lets a normal task search every file by document ID when no folder is selected', async () => {
    const user = userEvent.setup();
    vi.mocked(apiClient.getDocuments).mockResolvedValue({
      success: true,
      data: [{ documentId: 'draft-file', folderId: 'folder', name: 'draft.pdf', title: 'Draft file', fileName: 'draft.pdf', originalDocumentId: 'SWS-25120008', status: 'draft' }],
    } as any);
    render(
      <MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <AuthContext.Provider value={auth}><Tasks mode="tasks" /></AuthContext.Provider>
      </MemoryRouter>,
    );

    await user.click(await screen.findByRole('button', { name: /New Task/i }));
    const documentSearch = screen.getByPlaceholderText('Search file name, folder path, or Document ID...');
    await user.type(documentSearch, 'SWS-25120008');
    expect(await screen.findByRole('button', { name: /draft\.pdf.*SWS-25120008/i })).toBeInTheDocument();
  });
});
