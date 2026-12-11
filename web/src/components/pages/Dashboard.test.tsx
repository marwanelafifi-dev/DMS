import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { apiClient } from '../../utils/api';
import { Dashboard } from './Dashboard';
import { AuthContext, type AuthContextValue } from '../../hooks/useAuth';

const { mockUsePageAccess } = vi.hoisted(() => ({ mockUsePageAccess: vi.fn() }));

vi.mock('../../hooks/usePageAccess', () => ({ usePageAccess: mockUsePageAccess }));
vi.mock('../custom/AuditCalendarCard', () => ({ AuditCalendarCard: () => <div data-testid="audit-calendar" /> }));
vi.mock('../custom/IsoSurveillanceJourney', () => ({ IsoSurveillanceJourney: () => <div data-testid="iso-journey" /> }));

const TEST_USER_ID = '00000000-0000-0000-0000-000000000001';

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

const inDays = (days: number) => new Date(Date.now() + days * 24 * 60 * 60 * 1000).toISOString();

const tasks = [
  {
    taskId: 'task-open',
    title: 'Review calibration evidence',
    taskType: 'correction',
    assignedTo: TEST_USER_ID,
    assignedBy: 'manager-1',
    status: 'open',
    priority: 'critical',
    dueDate: inDays(3),
    createdAt: inDays(-1),
  },
  {
    taskId: 'task-overdue',
    title: 'Close out audit finding',
    taskType: 'audit_action',
    assignedTo: TEST_USER_ID,
    assignedBy: 'manager-1',
    status: 'in_progress',
    priority: 'high',
    dueDate: inDays(-2),
    createdAt: inDays(-9),
  },
  {
    taskId: 'task-someone-else',
    title: 'Not mine',
    taskType: 'correction',
    assignedTo: 'other-user',
    assignedBy: TEST_USER_ID,
    status: 'open',
    priority: 'low',
    dueDate: inDays(5),
    createdAt: inDays(-1),
  },
];

const documents = [
  {
    documentId: 'doc-mine-in-review',
    folderId: 'folder-1',
    name: 'Training Records Q3',
    title: 'Training Records Q3',
    fileName: 'training-records-q3.xlsx',
    fileSize: 2048,
    status: 'pending_approval',
    uploadedBy: TEST_USER_ID,
    uploadedAt: inDays(-1),
    updatedAt: inDays(-1),
  },
  {
    documentId: 'doc-mine-locked',
    folderId: 'folder-1',
    name: 'Calibration Procedure SOP-204',
    title: 'Calibration Procedure SOP-204',
    fileName: 'sop-204.pdf',
    fileSize: 4096,
    status: 'released',
    uploadedBy: TEST_USER_ID,
    uploadedAt: inDays(-4),
    updatedAt: inDays(-4),
    checkoutStatus: 'checked_out',
    checkedOutBy: TEST_USER_ID,
  },
];

const approvals = [
  {
    approvalId: 'approval-from-colleague',
    createdBy: 'colleague-1',
    documents: [{ documentId: 'doc-colleague', fileName: 'Vendor Onboarding Form', ownerName: 'Omar Hassan' }],
  },
  {
    // Submitted by the signed-in user, so it belongs in "My Submissions in Review".
    approvalId: 'approval-from-me',
    createdBy: TEST_USER_ID,
    documents: [{ documentId: 'doc-mine-in-review', fileName: 'Training Records Q3', ownerName: 'System Admin' }],
  },
];

function renderDashboard() {
  function CurrentLocation() { const location = useLocation(); return <output data-testid="current-location">{location.pathname}{location.search}</output>; }
  return render(
    <MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
      <AuthContext.Provider value={authContextValue}>
        <Dashboard />
        <CurrentLocation />
      </AuthContext.Provider>
    </MemoryRouter>,
  );
}

const metricValue = (label: string) => screen.getByTestId(`metric-${label}`).textContent;

describe('dashboard', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    mockUsePageAccess.mockReturnValue({ canApprove: true, canViewQaStage: true, canViewManagerStage: true, canViewFinalReleaseStage: true, canViewVpApprovalStage: false });
    vi.spyOn(apiClient, 'getTasks').mockResolvedValue({ success: true, data: tasks } as never);
    vi.spyOn(apiClient, 'getDocuments').mockResolvedValue({ success: true, data: documents } as never);
    vi.spyOn(apiClient, 'getQaReviewQueue').mockResolvedValue({ success: true, data: approvals } as never);
    vi.spyOn(apiClient, 'getManagerReviewQueue').mockResolvedValue({ success: true, data: [] } as never);
    vi.spyOn(apiClient, 'getFinalReleaseQueue').mockResolvedValue({ success: true, data: [] } as never);
    vi.spyOn(apiClient, 'getAnnouncements').mockResolvedValue({ success: true, data: [] } as never);
  });

  it('derives personal metrics from the real API responses', async () => {
    renderDashboard();

    expect(await screen.findByText('My Open Tasks')).toBeInTheDocument();
    expect(apiClient.getTasks).toHaveBeenCalled();

    // Only the two tasks assigned to the signed-in user count, one of them overdue.
    expect(metricValue('My Open Tasks')).toBe('2');
    expect(metricValue('My Overdue Tasks')).toBe('1');
    // The approval the user submitted themselves is excluded from their review queue.
    expect(metricValue('Awaiting My Approval')).toBe('1');
    expect(metricValue('My Submitted Documents')).toBe('1');
    expect(metricValue('My Checked-Out Docs')).toBe('1');
  });

  it('lists only the current user tasks, incoming approvals, and own submissions', async () => {
    renderDashboard();

    expect(await screen.findByText('Review calibration evidence')).toBeInTheDocument();
    expect(screen.getByText('Close out audit finding')).toBeInTheDocument();
    expect(screen.queryByText('Not mine')).not.toBeInTheDocument();

    expect(screen.getByText('Vendor Onboarding Form')).toBeInTheDocument();
    expect(screen.getByText('Submitted by Omar Hassan')).toBeInTheDocument();
    expect(screen.getByText('Training Records Q3')).toBeInTheDocument();
  });

  it('keeps the dashboard usable when an approval queue cannot load', async () => {
    vi.spyOn(apiClient, 'getQaReviewQueue').mockRejectedValue(new Error('Network Error'));
    renderDashboard();

    expect(await screen.findByText('Review calibration evidence')).toBeInTheDocument();
    expect(screen.getByText(/Some approval queues could not be loaded/)).toBeInTheDocument();
    expect(metricValue('Awaiting My Approval')).toBe('—');
  });

  it('hides approval work and does not request approval queues without approve permission', async () => {
    mockUsePageAccess.mockReturnValue({ canApprove: false });
    renderDashboard();

    expect(await screen.findByText('Review calibration evidence')).toBeInTheDocument();
    expect(screen.queryByText('Awaiting My Approval')).not.toBeInTheDocument();
    expect(screen.queryByTestId('metric-Awaiting My Approval')).not.toBeInTheDocument();
    expect(apiClient.getQaReviewQueue).not.toHaveBeenCalled();
  });

  it('shows assigned VP approvals and links to the VP queue', async () => {
    mockUsePageAccess.mockReturnValue({ canApprove: true, canViewVpApprovalStage: true });
    vi.spyOn(apiClient, 'getVpApprovalQueue').mockResolvedValue({ success: true, data: [{ approvalId: 'vp-approval', createdBy: TEST_USER_ID, canMakeVpDecision: true, documents: [{ documentId: 'vp-doc', fileName: 'VP procedure', ownerName: 'Owner' }] }] } as never);
    renderDashboard();
    const user = userEvent.setup();
    await user.click(await screen.findByText('VP procedure'));
    expect(metricValue('Awaiting My Approval')).toBe('1');
    expect(screen.getByTestId('current-location')).toHaveTextContent('/approvals?tab=vp-queue&approvalId=vp-approval&documentId=vp-doc');
    expect(apiClient.getQaReviewQueue).not.toHaveBeenCalled();
  });

  it('counts group assignments and retrieves subsequent task pages', async () => {
    vi.mocked(apiClient.getTasks).mockImplementation(async (params) => params?.page === 1
      ? { success: true, data: [tasks[0]], totalPages: 2 } as never
      : { success: true, data: [{ ...tasks[1], taskId: 'group-task', assignedTo: undefined, assignedToGroupId: 'group-1', assignedToGroupMemberIds: [TEST_USER_ID] }], totalPages: 2 } as never);
    renderDashboard();
    expect(await screen.findByText('Review calibration evidence')).toBeInTheDocument();
    expect(metricValue('My Open Tasks')).toBe('2');
    expect(metricValue('My Overdue Tasks')).toBe('1');
    expect(apiClient.getTasks).toHaveBeenCalledWith({ page: 2, pageSize: 200 });
  });

  it('does not count VP items visible only for monitoring as personal approvals', async () => {
    mockUsePageAccess.mockReturnValue({ canApprove: true, canViewVpApprovalStage: true });
    vi.spyOn(apiClient, 'getVpApprovalQueue').mockResolvedValue({ success: true, data: [{ approvalId: 'vp-other', canMakeVpDecision: false, documents: [{ documentId: 'vp-doc', fileName: 'Another VP procedure' }] }] } as never);
    renderDashboard();
    expect(await screen.findByText('Nothing waiting on your review.')).toBeInTheDocument();
    expect(metricValue('Awaiting My Approval')).toBe('0');
    expect(screen.queryByText('Another VP procedure')).not.toBeInTheDocument();
  });
});
