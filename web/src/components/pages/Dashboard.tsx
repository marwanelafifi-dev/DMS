import { useEffect, useRef, useState } from 'react';
import { CheckCircle2, ClipboardCheck, Clock3, FileClock, Megaphone, TriangleAlert, X } from 'lucide-react';
import { Card, CardBody } from '../ui/Card';
import { SkeletonCard } from '../ui/Skeleton';
import type { Task, Document } from '../../types';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { useAuth } from '../../hooks/useAuth';
import { usePageAccess } from '../../hooks/usePageAccess';
import { apiClient } from '../../utils/api';
import { AuditCalendarCard } from '../custom/AuditCalendarCard';
import { IsoSurveillanceJourney } from '../custom/IsoSurveillanceJourney';
import { resolveLibraryStatus } from '../../fixtures/documentLibrary';
import { statusLabels } from '../../utils/documentStatus';
import { ModalOverlay } from '../ui/ModalOverlay';

const asArray = <T,>(value: unknown): T[] => (Array.isArray(value) ? (value as T[]) : []);

interface AnnouncementSummary {
  announcementId: string;
  title: string;
  message: string;
  postedByName?: string | null;
  createdAt: string;
  notifiedEmail?: boolean;
  notifiedApp?: boolean;
  recipientCount?: number;
}

// One document from a real Approvals stage queue — built straight
// from the same qa-review-queue/manager-review-queue/final-release-queue
// endpoints the actual Approvals page uses, not the old, disconnected
// "any document with status pending_approval" legacy endpoint this used to
// call, whose fabricated approvalId (= documentId) didn't match any real
// approval record, so it could never deep-link into the queue it came from.
interface PendingApprovalItem {
  approvalId: string;
  documentId: string;
  fileName: string;
  ownerName: string;
  createdBy?: string;
  canMakeVpDecision: boolean;
  stageKey: 'qa-queue' | 'manager-queue' | 'release-queue' | 'vp-queue';
}

// Task and approval endpoints are paginated. A partial page is not a reliable
// personal count, especially for users who can see the full register.
async function loadAllPages<T>(load: (page: number) => Promise<{ success?: boolean; error?: string; data?: T[]; totalPages?: number }>): Promise<{ data: T[] }> {
  const first = await load(1);
  if (first.success === false) throw new Error(first.error || 'Unable to load records');
  const data = [...asArray<T>(first.data)];
  const pages = Math.max(1, first.totalPages ?? 1);
  for (let page = 2; page <= pages; page++) {
    const next = await load(page);
    if (next.success === false) throw new Error(next.error || 'Unable to load records');
    data.push(...asArray<T>(next.data));
  }
  return { data };
}

function flattenQueueResult(
  result: PromiseSettledResult<{ data?: any[] }>,
  stageKey: PendingApprovalItem['stageKey'],
): PendingApprovalItem[] {
  if (result.status !== 'fulfilled') return [];
  return (result.value.data || [])
    .map((item: any): PendingApprovalItem | null => {
      const doc = item.documents?.[0];
      if (!doc?.documentId) return null;
      return {
        approvalId: item.approvalId,
        documentId: doc.documentId,
        fileName: doc.fileName ?? 'Document',
        ownerName: doc.ownerName ?? 'Unknown owner',
        createdBy: item.createdBy,
        canMakeVpDecision: item.canMakeVpDecision === true,
        stageKey,
      };
    })
    .filter((item): item is PendingApprovalItem => item !== null);
}

import { MyChangeTile } from '../changes/ChangeConnections';

export function Dashboard() {
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();
  const { user } = useAuth();
  const pageAccess = usePageAccess();
  const canApprove = pageAccess?.canApprove === true;
  const canViewQa = pageAccess?.canViewQaStage === true;
  const canViewManager = pageAccess?.canViewManagerStage === true;
  const canViewFinal = pageAccess?.canViewFinalReleaseStage === true;
  const canViewVp = pageAccess?.canViewVpApprovalStage === true;
  const [tasks, setTasks] = useState<Task[]>([]);
  const [recentDocs, setRecentDocs] = useState<Document[]>([]);
  const [pendingApprovals, setPendingApprovals] = useState<PendingApprovalItem[]>([]);
  const [approvalLoadFailed, setApprovalLoadFailed] = useState(false);
  const [taskLoadFailed, setTaskLoadFailed] = useState(false);
  const [announcements, setAnnouncements] = useState<AnnouncementSummary[]>([]);
  const [showAllAnnouncements, setShowAllAnnouncements] = useState(false);
  // Set when a real Announcement notification is clicked (see
  // NotificationsBell) — opens the same "All Announcements" modal and
  // scrolls/highlights the one it's about, instead of just dumping the user
  // on the Dashboard with no indication of what the notification was for.
  const highlightedAnnouncementId = searchParams.get('announcement');
  const highlightedAnnouncementRef = useRef<HTMLButtonElement | null>(null);
  // Set when a specific announcement is opened (either by clicking a row in
  // the list, or arriving via a notification) — shows its full details
  // instead of the truncated list-row preview.
  const [selectedAnnouncement, setSelectedAnnouncement] = useState<AnnouncementSummary | null>(null);
  const [isLoading, setIsLoading] = useState(true);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [lastSyncedAt, setLastSyncedAt] = useState<Date | null>(null);
  const currentUserId = user?.userId ?? '';

  useEffect(() => {
    if (!currentUserId) return;
    let cancelled = false;

    const loadDashboardData = async () => {
      setIsLoading(true);
      setLoadError(null);

      // Load permitted queues independently so a failed endpoint does not
      // prevent the rest of the dashboard from being displayed.
      const [taskResult, documentResult, qaResult, managerResult, releaseResult, vpResult, announcementResult] = await Promise.allSettled([
        loadAllPages<Task>((page) => apiClient.getTasks({ page, pageSize: 200 })),
        apiClient.getDocuments(),
        canApprove && canViewQa ? loadAllPages((page) => apiClient.getQaReviewQueue({ page, pageSize: 100 })) : Promise.resolve({ data: [] }),
        canApprove && canViewManager ? loadAllPages((page) => apiClient.getManagerReviewQueue({ page, pageSize: 100 })) : Promise.resolve({ data: [] }),
        canApprove && canViewFinal ? loadAllPages((page) => apiClient.getFinalReleaseQueue({ page, pageSize: 100 })) : Promise.resolve({ data: [] }),
        canApprove && canViewVp ? loadAllPages((page) => apiClient.getVpApprovalQueue({ page, pageSize: 100 })) : Promise.resolve({ data: [] }),
        apiClient.getAnnouncements(),
      ]);

      if (cancelled) return;

      setTasks(taskResult.status === 'fulfilled' ? asArray<Task>(taskResult.value.data) : []);
      setTaskLoadFailed(taskResult.status === 'rejected');
      setRecentDocs(documentResult.status === 'fulfilled' ? asArray<Document>(documentResult.value.data) : []);
      setPendingApprovals([
        ...flattenQueueResult(qaResult, 'qa-queue'),
        ...flattenQueueResult(managerResult, 'manager-queue'),
        ...flattenQueueResult(releaseResult, 'release-queue'),
        ...flattenQueueResult(vpResult, 'vp-queue'),
      ]);
      setApprovalLoadFailed([qaResult, managerResult, releaseResult, vpResult].some((result) => result.status === 'rejected'));
      setAnnouncements(announcementResult.status === 'fulfilled' ? asArray<AnnouncementSummary>(announcementResult.value.data) : []);

      const failed = [
        taskResult.status === 'rejected' ? 'tasks' : null,
        documentResult.status === 'rejected' ? 'documents' : null,
        [qaResult, managerResult, releaseResult, vpResult].some((result) => result.status === 'rejected') ? 'approval queues' : null,
      ].filter(Boolean);

      setLoadError(failed.length > 0 ? `Could not load ${failed.join(', ')}. Showing what is available.` : null);
      setLastSyncedAt(new Date());
      setIsLoading(false);
    };

    void loadDashboardData();
    return () => { cancelled = true; };
  }, [currentUserId, canApprove, canViewQa, canViewManager, canViewFinal, canViewVp]);

  useEffect(() => {
    if (!highlightedAnnouncementId || announcements.length === 0) return;
    setShowAllAnnouncements(true);
    // Jump straight to the full detail view for the one the notification was
    // about, rather than just scrolling to it in the list.
    const match = announcements.find((a) => a.announcementId === highlightedAnnouncementId);
    if (match) {
      setSelectedAnnouncement(match);
      return;
    }
    // Fallback (e.g. the announcement was somehow not found): scroll/highlight
    // in the list instead of doing nothing.
    const timer = window.setTimeout(() => {
      highlightedAnnouncementRef.current?.scrollIntoView({ block: 'center', behavior: 'smooth' });
    }, 50);
    return () => window.clearTimeout(timer);
  }, [highlightedAnnouncementId, announcements]);

  const closeAnnouncementsModal = () => {
    setShowAllAnnouncements(false);
    setSelectedAnnouncement(null);
    if (searchParams.has('announcement')) {
      const next = new URLSearchParams(searchParams);
      next.delete('announcement');
      setSearchParams(next, { replace: true });
    }
  };


  const dueTime = (value?: string) => {
    const time = value ? new Date(value).getTime() : Number.NaN;
    return Number.isNaN(time) ? null : time;
  };
  const shortDate = (value?: string) => {
    const time = dueTime(value);
    return time === null ? 'no date' : new Date(time).toLocaleDateString('en-GB', { day: '2-digit', month: 'short' });
  };
  const today = new Date();
  const localToday = `${today.getFullYear()}-${String(today.getMonth() + 1).padStart(2, '0')}-${String(today.getDate()).padStart(2, '0')}`;
  const isOverdue = (task: Task) => task.status !== 'done' && task.status !== 'completed' && task.status !== 'cancelled' && Boolean(task.dueDate) && task.dueDate.slice(0, 10) < localToday;

  const myTasks = tasks.filter((t) => t.assignedTo === currentUserId || (t.assignedToGroupId && t.assignedToGroupMemberIds?.includes(currentUserId)));
  const myNormalTasks = myTasks.filter((task) => task.taskType !== 'pcar');
  const myPcars = myTasks.filter((task) => task.taskType === 'pcar');
  const isClosedWorkItem = (task: Task) => task.status === 'done' || task.status === 'completed' || task.status === 'cancelled';
  const openPcars = myPcars.filter((task) => !isClosedWorkItem(task)).length;
  const overduePcars = myPcars.filter((task) => {
    return isOverdue(task);
  }).length;
  const openReadinessTasks = myNormalTasks.filter((task) => !isClosedWorkItem(task)).length;
  const overdueReadinessTasks = myNormalTasks.filter((task) => {
    return isOverdue(task);
  }).length;
  const taskStats = {
    open: myTasks.filter((t) => t.status === 'open').length,
    inProgress: myTasks.filter((t) => t.status === 'in_progress').length,
    done: myTasks.filter((t) => t.status === 'done').length,
    overdue: myTasks.filter(isOverdue).length,
  };
  const myCheckedOutDocs = recentDocs.filter((doc) => doc.checkoutStatus === 'checked_out' && doc.checkedOutBy === currentUserId);
  const mySubmissionsInReview = recentDocs.filter((doc) => doc.uploadedBy === currentUserId && doc.status === 'pending_approval');
  // Full Access can monitor the VP queue, but only assigned VP work belongs
  // in the personal approval count.
  const approvalsForMe = pendingApprovals.filter((approval) => approval.stageKey === 'vp-queue' ? approval.canMakeVpDecision : approval.createdBy !== currentUserId);
  const approvalDeepLink = (approval: PendingApprovalItem) =>
    `/approvals?tab=${approval.stageKey}&approvalId=${encodeURIComponent(approval.approvalId)}&documentId=${encodeURIComponent(approval.documentId)}`;
  // The real stage, not a department-based guess — same resolution the
  // Document Library/Search/Preview already use, so this panel never shows a
  // status that disagrees with what the document actually shows everywhere else.
  const reviewStageFor = (doc: Document) => statusLabels[resolveLibraryStatus(doc)];
  // "In Review" would be misleading as a blanket label — some of these are
  // actually sitting back with the submitter awaiting a fix, the opposite of
  // being under review, so the count/detail text stays neutral about that.
  const mySubmissionsNeedingCorrection = mySubmissionsInReview.filter((doc) => resolveLibraryStatus(doc) === 'correction_in_progress').length;

  if (isLoading) {
    return (
      <div className="space-y-6">
        <SkeletonCard />
        <SkeletonCard />
      </div>
    );
  }


  const metrics = [
    { label: 'My Open Tasks', value: taskLoadFailed ? '—' : taskStats.open + taskStats.inProgress, valueClass: 'text-[#2d3d80] dark:text-white', detail: taskLoadFailed ? 'Unable to load' : `${myTasks.filter((task) => task.priority === 'critical').length} critical`, detailClass: 'text-[#e24c53]', action: () => { const openTask = myTasks.find((t) => t.status === 'open' || t.status === 'in_progress'); navigate(openTask ? `/tasks?highlight=${encodeURIComponent(openTask.taskId)}` : '/tasks'); } },
    { label: 'My Overdue Tasks', value: taskLoadFailed ? '—' : taskStats.overdue, valueClass: taskStats.overdue > 0 ? 'text-[#e24c53]' : 'text-[#2d3d80] dark:text-white', detail: taskLoadFailed ? 'Unable to load' : taskStats.overdue > 0 ? 'Needs attention' : 'All on track', detailClass: taskStats.overdue > 0 ? 'text-[#e24c53]' : 'text-[#319d68]', action: () => { const overdueTask = myTasks.find(isOverdue); navigate(overdueTask ? `/tasks?highlight=${encodeURIComponent(overdueTask.taskId)}` : '/tasks'); } },
    { label: 'My Submitted Documents', value: mySubmissionsInReview.length, valueClass: 'text-[#6c4fd1] dark:text-[#b9a3f5]', detail: mySubmissionsNeedingCorrection > 0 ? `${mySubmissionsNeedingCorrection} need correction` : mySubmissionsInReview.length > 0 ? 'In the approval pipeline' : 'Nothing submitted', detailClass: mySubmissionsNeedingCorrection > 0 ? 'text-[#c73c44]' : 'text-[#6c4fd1] dark:text-[#b9a3f5]', action: () => navigate('/documents?mine=1') },
    { label: 'My Checked-Out Docs', value: myCheckedOutDocs.length, valueClass: 'text-[#2d3d80] dark:text-white', detail: myCheckedOutDocs.length > 0 ? '60-min lock window' : 'None checked out', detailClass: 'text-[#64748b] dark:text-slate-400', action: () => navigate(myCheckedOutDocs[0] ? `/documents?preview=${encodeURIComponent(myCheckedOutDocs[0].documentId)}` : '/documents') },
  ];
  if (canApprove) metrics.splice(2, 0, { label: 'Awaiting My Approval', value: approvalLoadFailed ? '—' : approvalsForMe.length, valueClass: 'text-[#d27a08]', detail: approvalLoadFailed ? 'Some queues unavailable' : approvalsForMe.length > 0 ? 'Review needed' : 'Nothing pending', detailClass: 'text-[#d27a08]', action: () => navigate(approvalsForMe[0] ? approvalDeepLink(approvalsForMe[0]) : '/approvals') });

  const taskIcons = [Clock3, CheckCircle2, TriangleAlert, ClipboardCheck];
  const taskColors = ['border-[#f2b51d] text-[#e4a400]', 'border-[#3f8bca] text-[#3f8bca]', 'border-[#ef6b70] text-[#ef5b61]', 'border-[#cbd5e3] text-[#8292aa]'];

  return (
    <div className="space-y-6">
      <div className="flex flex-col justify-between gap-4 sm:flex-row sm:items-center">
        <div>
          <h1 className="page-heading">Welcome back, {user?.fullName ?? 'there'}</h1>
          <p className="page-subtitle">
            Your personal workspace
            {lastSyncedAt && ` · Last sync ${lastSyncedAt.toLocaleDateString('en-GB', { day: '2-digit', month: 'short', year: 'numeric' })}, ${lastSyncedAt.toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' })}`}
          </p>
        </div>
      </div>

      {loadError && (
        <div role="status" className="rounded-[4px] border-l-2 border-[#e24c53] bg-[#fdf2f2] px-4 py-3 text-sm text-[#a13239] dark:bg-[#e24c53]/10 dark:text-[#f4a3a7]">
          {loadError}
        </div>
      )}

      <MyChangeTile />
      <IsoSurveillanceJourney
        openPcars={openPcars}
        overduePcars={overduePcars}
        openTasks={openReadinessTasks}
        overdueTasks={overdueReadinessTasks}
        onOpenPcars={() => navigate('/pcars')}
        onOpenTasks={() => navigate('/tasks')}
        onOpenAudits={() => navigate('/audits')}
      />

      <Card>
        <CardBody className="p-0">
          <div className="border-b border-[#e2e8f0] px-5 py-3.5 dark:border-white/10">
            <h2 className="text-sm font-semibold text-[#26334d] dark:text-white">My work</h2>
          </div>
          <div className={`grid sm:grid-cols-2 ${canApprove ? 'xl:grid-cols-5' : 'xl:grid-cols-4'}`}>
            {metrics.map((metric, index) => (
              <button
                key={metric.label}
                onClick={metric.action}
                className={`min-w-0 px-5 py-4 text-left transition-colors hover:bg-[#f8fbff] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-[#3f8bca] dark:hover:bg-white/5 ${index > 0 ? 'border-t border-[#e2e8f0] dark:border-white/10' : ''} ${index % 2 === 1 ? 'sm:border-l' : ''} ${index >= 2 ? 'sm:border-t' : ''} ${index > 0 ? 'xl:border-l xl:border-t-0' : ''}`}
                aria-label={`Navigate to ${metric.label}`}
              >
                <p className="truncate text-xs font-medium uppercase tracking-wide text-[#687a95] dark:text-slate-400">{metric.label}</p>
                <p data-testid={`metric-${metric.label}`} className={`mt-2 text-2xl font-semibold leading-none ${metric.valueClass}`}>{metric.value.toLocaleString()}</p>
                <p className={`mt-2 truncate text-xs ${metric.detailClass}`}>{metric.detail}</p>
              </button>
            ))}
          </div>
        </CardBody>
      </Card>

      <div className="grid gap-5 xl:grid-cols-[minmax(0,2fr)_minmax(330px,0.85fr)]">
        <AuditCalendarCard isFullAccess={user?.role === 'Full Access'} />

        <div className="flex flex-col gap-5">
          <Card>
            <CardBody className="p-5">
              <div className="flex items-center justify-between">
                <h2 className="section-heading flex items-center gap-2"><Megaphone className="h-4 w-4 text-[#3f8bca]" />Announcements</h2>
                <button onClick={() => setShowAllAnnouncements(true)} className="text-xs font-medium text-[#3f8bca] hover:underline">View all</button>
              </div>
              <div className="mt-3 space-y-2">
                {announcements.length === 0 && (
                  <p className="px-1 py-4 text-sm text-[#718198]">No announcements yet.</p>
                )}
                {announcements.slice(0, 3).map((announcement) => (
                  <button key={announcement.announcementId} onClick={() => setShowAllAnnouncements(true)} className="flex w-full flex-col rounded-[4px] border-l-2 border-[#2f5f96] px-3 py-2.5 text-left hover:bg-[#f8fafc] dark:hover:bg-white/5">
                    <span className="truncate text-sm font-medium text-[#26334d] dark:text-white">{announcement.title}</span>
                    <span className="mt-0.5 line-clamp-2 text-xs text-[#718198]">{announcement.message}</span>
                  </button>
                ))}
              </div>
            </CardBody>
          </Card>

          <Card>
            <CardBody className="p-5">
              <div className="flex items-center justify-between">
                <h2 className="section-heading">My Tasks</h2>
                <button onClick={() => navigate('/tasks')} className="text-xs font-medium text-[#3f8bca] hover:underline">View all</button>
              </div>
              <div className="mt-3 space-y-2">
                {myNormalTasks.length === 0 && (
                  <p className="px-1 py-4 text-sm text-[#718198]">You have no assigned tasks right now.</p>
                )}
                {myNormalTasks.slice(0, 4).map((task, index) => {
                  const Icon = taskIcons[index % taskIcons.length];
                  return (
                    <button key={task.taskId} onClick={() => navigate(`/tasks?highlight=${encodeURIComponent(task.taskId)}`)} className={`flex w-full gap-3 rounded-[4px] border-l-2 px-3 py-2.5 text-left hover:bg-[#f8fafc] dark:hover:bg-white/5 ${taskColors[index % taskColors.length]}`}>
                      <Icon className="mt-0.5 h-4 w-4 flex-shrink-0" />
                      <span className="min-w-0">
                        <span className="block truncate text-sm font-medium text-[#26334d] dark:text-white">{task.title}</span>
                        <span className="mt-1 block text-xs text-[#718198]">Due {shortDate(task.dueDate)} · {(task.taskType ?? 'task').replace('_', ' ')}</span>
                      </span>
                    </button>
                  );
                })}
              </div>
            </CardBody>
          </Card>

          <Card>
            <CardBody className="p-5">
              <div className="flex items-center justify-between">
                <h2 className="section-heading">My PCAR Findings</h2>
                <button onClick={() => navigate('/pcars')} className="text-xs font-medium text-[#3f8bca] hover:underline">View all</button>
              </div>
              <div className="mt-3 space-y-2">
                {myPcars.length === 0 && <p className="px-1 py-4 text-sm text-[#718198]">You have no assigned PCAR findings.</p>}
                {myPcars.slice(0, 4).map((pcar) => (
                  <button key={pcar.taskId} onClick={() => navigate(`/pcars?highlight=${encodeURIComponent(pcar.taskId)}`)} className="flex w-full gap-3 rounded-[4px] border-l-2 border-[#d27a08] px-3 py-2.5 text-left hover:bg-[#f8fafc] dark:hover:bg-white/5">
                    <ClipboardCheck className="mt-0.5 h-4 w-4 shrink-0 text-[#d27a08]" />
                    <span className="min-w-0"><span className="block truncate text-sm font-medium text-[#26334d] dark:text-white">{pcar.title}</span><span className="mt-1 block text-xs text-[#718198]">Due {shortDate(pcar.dueDate)} · Audit finding</span></span>
                  </button>
                ))}
              </div>
            </CardBody>
          </Card>

          {canApprove && <Card>
            <CardBody className="p-5">
              <div className="flex items-center justify-between">
                <h2 className="section-heading">Awaiting My Approval</h2>
                <button onClick={() => navigate('/approvals')} className="text-xs font-medium text-[#3f8bca] hover:underline">View all</button>
              </div>
              <div className="mt-3 space-y-2">
                {approvalLoadFailed && <p className="px-1 py-2 text-sm text-red-700 dark:text-red-300">Some approval queues could not be loaded. Open Approvals to retry.</p>}
                {!approvalLoadFailed && approvalsForMe.length === 0 && (
                  <p className="px-1 py-4 text-sm text-[#718198]">Nothing waiting on your review.</p>
                )}
                {approvalsForMe.slice(0, 4).map((approval) => (
                  <button key={`${approval.approvalId}-${approval.documentId}`} onClick={() => navigate(approvalDeepLink(approval))} className="flex w-full gap-3 rounded-[4px] border-l-2 border-[#d27a08] px-3 py-2.5 text-left hover:bg-[#f8fafc] dark:hover:bg-white/5">
                    <FileClock className="mt-0.5 h-4 w-4 flex-shrink-0 text-[#d27a08]" />
                    <span className="min-w-0">
                      <span className="block truncate text-sm font-medium text-[#26334d] dark:text-white">{approval.fileName}</span>
                      <span className="mt-1 block text-xs text-[#718198]">Submitted by {approval.ownerName}</span>
                    </span>
                  </button>
                ))}
              </div>
            </CardBody>
          </Card>}

          <Card>
            <CardBody className="p-5">
              <div className="flex items-center justify-between">
                <h2 className="section-heading">My Submitted Documents</h2>
                <button onClick={() => navigate('/documents?mine=1')} className="text-xs font-medium text-[#3f8bca] hover:underline">View all</button>
              </div>
              <div className="mt-3 space-y-2">
                {mySubmissionsInReview.length === 0 && (
                  <p className="px-1 py-4 text-sm text-[#718198]">You have no documents waiting on approval.</p>
                )}
                {mySubmissionsInReview.slice(0, 4).map((doc) => (
                  <button key={doc.documentId} onClick={() => navigate(`/documents?mine=1&preview=${doc.documentId}`)} className="flex w-full gap-3 rounded-[4px] border-l-2 border-[#6c4fd1] px-3 py-2.5 text-left hover:bg-[#f8fafc] dark:hover:bg-white/5">
                    <FileClock className="mt-0.5 h-4 w-4 flex-shrink-0 text-[#6c4fd1]" />
                    <span className="min-w-0">
                      <span className="block truncate text-sm font-medium text-[#26334d] dark:text-white">{doc.name}</span>
                      <span className="mt-1 block text-xs text-[#718198]">{reviewStageFor(doc)} · submitted {shortDate(doc.uploadedAt)}</span>
                    </span>
                  </button>
                ))}
              </div>
            </CardBody>
          </Card>
        </div>
      </div>

      {showAllAnnouncements && (
        <ModalOverlay onClose={closeAnnouncementsModal} className="fixed inset-0 z-50 flex items-center justify-center bg-black/50 p-4">
          <Card className="max-h-[80vh] w-full max-w-lg overflow-hidden">
            <div className="flex items-center justify-between border-b border-gray-200 p-5 dark:border-navy-700">
              <h2 className="section-heading flex items-center gap-2">
                <Megaphone className="h-4 w-4 text-[#3f8bca]" />
                {selectedAnnouncement ? selectedAnnouncement.title : 'All Announcements'}
              </h2>
              <button onClick={closeAnnouncementsModal} className="text-gray-500 hover:text-gray-700 dark:text-gray-400 dark:hover:text-gray-200">
                <X className="h-5 w-5" />
              </button>
            </div>

            {selectedAnnouncement ? (
              <CardBody className="max-h-[calc(80vh-72px)] space-y-4 overflow-y-auto">
                <button onClick={() => setSelectedAnnouncement(null)} className="text-xs font-medium text-[#3f8bca] hover:underline">&larr; Back to all announcements</button>
                <p className="whitespace-pre-wrap text-sm text-[#52627a] dark:text-slate-300">{selectedAnnouncement.message}</p>
                <div className="space-y-1.5 border-t border-gray-200 pt-3 text-xs text-[#718198] dark:border-navy-700">
                  <p>Posted by {selectedAnnouncement.postedByName ?? 'Unknown'}</p>
                  <p>{new Date(selectedAnnouncement.createdAt).toLocaleString('en-US', { month: 'short', day: 'numeric', year: 'numeric', hour: '2-digit', minute: '2-digit' })}</p>
                  {typeof selectedAnnouncement.recipientCount === 'number' && (
                    <p>Sent to {selectedAnnouncement.recipientCount} recipient{selectedAnnouncement.recipientCount === 1 ? '' : 's'}</p>
                  )}
                  <p>
                    Delivered via {[selectedAnnouncement.notifiedApp && 'in-app notification', selectedAnnouncement.notifiedEmail && 'email'].filter(Boolean).join(' and ') || 'no channel recorded'}
                  </p>
                </div>
              </CardBody>
            ) : (
              <CardBody className="max-h-[calc(80vh-72px)] space-y-2 overflow-y-auto">
                {announcements.length === 0 ? (
                  <p className="px-1 py-4 text-sm text-[#718198]">No announcements yet.</p>
                ) : (
                  announcements.map((announcement) => {
                    const isHighlighted = announcement.announcementId === highlightedAnnouncementId;
                    return (
                      <button
                        key={announcement.announcementId}
                        ref={isHighlighted ? highlightedAnnouncementRef : undefined}
                        onClick={() => setSelectedAnnouncement(announcement)}
                        className={`block w-full rounded-[4px] border-l-2 px-3 py-2.5 text-left transition-colors hover:bg-[#f8fafc] dark:hover:bg-white/5 ${
                          isHighlighted ? 'border-[#3f8bca] bg-[#eaf3fb] dark:bg-[#3f8bca]/15' : 'border-[#2f5f96]'
                        }`}
                      >
                        <p className="text-sm font-medium text-[#26334d] dark:text-white">{announcement.title}</p>
                        <p className="mt-0.5 line-clamp-2 whitespace-pre-wrap text-sm text-[#52627a] dark:text-slate-300">{announcement.message}</p>
                        <p className="mt-1.5 text-xs text-[#718198]">
                          {announcement.postedByName ?? 'Unknown'} · {new Date(announcement.createdAt).toLocaleString('en-US', { month: 'short', day: 'numeric', year: 'numeric', hour: '2-digit', minute: '2-digit' })}
                        </p>
                      </button>
                    );
                  })
                )}
              </CardBody>
            )}
          </Card>
        </ModalOverlay>
      )}
    </div>
  );
}
