import { useEffect, useMemo, useState } from 'react';
import { Card, CardBody, Button, Badge } from '../ui';
import { SkeletonTable } from '../ui/Skeleton';
import { Bell, CheckCircle2, Clock, Trash2, Plus, X, Search, CircleHelp, Pencil } from 'lucide-react';
import { apiClient, DEV_USER_ID } from '../../utils/api';
import { useToast } from '../../hooks/useToast';
import { usePageAccess } from '../../hooks/usePageAccess';
import type { Reminder, ReminderChannel, ReminderRecurrence, Task } from '../../types';
import { ModalOverlay } from '../ui/ModalOverlay';
import { usePageGuide, usePublishGuideState } from '../page-guide/PageGuideProvider';
import { reminderTargets, type GuideSnapshot } from '../page-guide/guideTypes';

const CHANNELS: ReminderChannel[] = ['APP', 'EMAIL', 'BOTH'];

export function Reminders() {
  const { showSuccess, showError } = useToast();
  const access = usePageAccess();
  const { openCurrentGuide } = usePageGuide();
  const canDeleteReminders = access?.canDeleteReminders === true;
  const canManageReminder = (reminder: Reminder) => reminder.recipientId === DEV_USER_ID || access?.canManageAllTasks === true;

  const [reminders, setReminders] = useState<Reminder[]>([]);
  const [tasks, setTasks] = useState<Task[]>([]);
  const [tasksLoading, setTasksLoading] = useState(false);
  const [tasksError, setTasksError] = useState<string | null>(null);
  const [taskLoadAttempt, setTaskLoadAttempt] = useState(0);
  const [users, setUsers] = useState<Array<{ userId: string; fullName: string }>>([]);
  const [isLoading, setIsLoading] = useState(true);
  const [showAddForm, setShowAddForm] = useState(false);
  const [viewingReminder, setViewingReminder] = useState<Reminder | null>(null);
  const [editingReminder, setEditingReminder] = useState<Reminder | null>(null);
  const [editSendTime, setEditSendTime] = useState('');
  const [searchQuery, setSearchQuery] = useState('');
  const [filterStatus, setFilterStatus] = useState<'all' | 'pending' | 'sent'>('all');
  const [isSubmitting, setIsSubmitting] = useState(false);

  const [newReminder, setNewReminder] = useState<{ taskId: string; recipientId: string; reminderType: ReminderChannel; recurrence: ReminderRecurrence; dueDate: string }>({
    taskId: '',
    recipientId: DEV_USER_ID,
    reminderType: 'APP',
    recurrence: 'once',
    dueDate: '',
  });

  useEffect(() => {
    void loadReminders();
    void loadUsers();
  }, []);

  // Refresh each time the form opens: a task may have been completed since
  // the last visit. Read every page before filtering so older open tasks are
  // not hidden behind completed tasks on earlier pages.
  useEffect(() => {
    if (!showAddForm) return;
    let cancelled = false;
    setTasksLoading(true);
    setTasksError(null);
    setTasks([]);
    setNewReminder((current) => ({ ...current, taskId: '' }));
    const load = async () => {
      try {
        const allTasks: Task[] = [];
        let totalPages = 1;
        for (let page = 1; page <= totalPages; page++) {
          const result = await apiClient.getTasks({ page, pageSize: 200 });
          if (!result.success || !Array.isArray(result.data)) throw new Error(result.error || 'Could not load tasks.');
          allTasks.push(...result.data as Task[]);
          if (page === 1) totalPages = Math.max(1, result.totalPages ?? 1);
          if (cancelled) return;
        }
        if (!cancelled) setTasks(allTasks.filter((task) => task.canManage === true && !['done', 'completed'].includes(String(task.status).trim().toLowerCase())));
      } catch {
        if (!cancelled) setTasksError('Could not load tasks. Please try again.');
      } finally {
        if (!cancelled) setTasksLoading(false);
      }
    };
    void load();
    return () => { cancelled = true; };
  }, [showAddForm, taskLoadAttempt]);

  const loadReminders = async () => {
    setIsLoading(true);
    try {
      const res = await apiClient.getReminders();
      setReminders(Array.isArray(res.data) ? res.data : []);
    } catch {
      showError('Failed to load reminders');
    } finally {
      setIsLoading(false);
    }
  };

  // Real bug: this form always silently created the reminder for the
  // logged-in user themselves (a hardcoded recipientId) with no way to pick
  // anyone else at all — so reminding a task's actual assignee was never
  // possible, and it looked like "reminders don't notify users" when really
  // no reminder had ever been aimed at another user in the first place.
  const loadUsers = async () => {
    try {
      const res = await apiClient.getUsers({ activeOnly: true });
      setUsers(Array.isArray(res.data) ? res.data : []);
    } catch {
      showError('Failed to load users for the reminder form');
    }
  };

  // Defaults the recipient to whoever the task is actually assigned to —
  // the common case — while still leaving it fully overridable below.
  const handleSelectTask = (taskId: string) => {
    const task = tasks.find((t) => t.taskId === taskId);
    setNewReminder((prev) => ({ ...prev, taskId, recipientId: task?.assignedTo || prev.recipientId }));
  };

  const handleCreateReminder = async () => {
    if (!newReminder.taskId || !newReminder.dueDate || !newReminder.recipientId) {
      showError('Task, recipient, and send time are required');
      return;
    }

    setIsSubmitting(true);
    try {
      const res = await apiClient.createReminder({
        taskId: newReminder.taskId,
        recipientId: newReminder.recipientId,
        reminderType: newReminder.reminderType,
        recurrence: newReminder.recurrence,
        dueDate: new Date(newReminder.dueDate).toISOString(),
      });
      // A due date already in the past/now sends immediately (see
      // ReminderService.CreateReminderAsync); a future due date is only
      // scheduled — say so explicitly, since "Reminder created" alone reads
      // like it was just sent, and the actual delivery can be minutes away.
      showSuccess(res.data?.isSent ? 'Reminder created and sent now' : 'Reminder scheduled — it will be sent at the due date/time');
      setShowAddForm(false);
      setNewReminder({ taskId: '', recipientId: DEV_USER_ID, reminderType: 'APP', recurrence: 'once', dueDate: '' });
      await loadReminders();
    } catch (err: any) {
      showError(err.response?.data?.error || 'Failed to create reminder');
    } finally {
      setIsSubmitting(false);
    }
  };

  const handleSendReminder = async (reminderId: string) => {
    try {
      await apiClient.sendReminder(reminderId);
      showSuccess('Reminder send attempted');
      await loadReminders();
    } catch (err: any) {
      showError(err.response?.data?.error || 'Failed to send reminder');
    }
  };

  const handleDeleteReminder = async (reminderId: string) => {
    try {
      await apiClient.deleteReminder(reminderId);
      showSuccess('Reminder deleted');
      await loadReminders();
    } catch (err: any) {
      showError(err.response?.data?.error || 'Failed to delete reminder');
    }
  };

  const openEdit = (reminder: Reminder) => {
    const date = new Date(reminder.dueDate);
    setEditSendTime(new Date(date.getTime() - date.getTimezoneOffset() * 60000).toISOString().slice(0, 16));
    setEditingReminder(reminder);
  };

  const saveSendTime = async () => {
    if (!editingReminder || !editSendTime) return;
    setIsSubmitting(true);
    try {
      await apiClient.updateReminder(editingReminder.reminderId, { dueDate: new Date(editSendTime).toISOString() });
      setEditingReminder(null);
      showSuccess('Reminder send time updated');
      await loadReminders();
    } catch (err: any) {
      showError(err.response?.data?.error || 'Failed to update reminder');
    } finally {
      setIsSubmitting(false);
    }
  };

  const reminderLabel = (reminder: Reminder) =>
    reminder.task?.title ?? `Task ${reminder.taskId?.slice(0, 8) ?? 'unknown'}`;

  const filteredReminders = reminders.filter((reminder) => {
    const query = searchQuery.trim().toLowerCase();
    const matchesSearch = query === '' || reminderLabel(reminder).toLowerCase().includes(query) || (reminder.recipient?.fullName ?? '').toLowerCase().includes(query);
    const matchesStatus =
      filterStatus === 'all' ||
      (filterStatus === 'pending' && !reminder.isSent) ||
      (filterStatus === 'sent' && reminder.isSent);
    return matchesSearch && matchesStatus;
  });

  const stats = {
    total: reminders.length,
    pending: reminders.filter(r => !r.isSent).length,
    sent: reminders.filter(r => r.isSent).length,
  };

  const guideSnapshot = useMemo<GuideSnapshot>(() => ({
    page: 'reminders',
    state: { loading: isLoading, total: stats.total, pending: stats.pending, sent: stats.sent, shown: filteredReminders.length, search: searchQuery, filter: filterStatus, canDelete: access === null ? null : canDeleteReminders, dialog: showAddForm ? 'create' : viewingReminder ? 'details' : null, taskListFailed: Boolean(tasksError) },
    actions: [
      ...(searchQuery ? [{ label: 'Clear search', run: () => setSearchQuery('') }] : []),
      ...(filterStatus !== 'all' ? [{ label: 'Show all reminders', run: () => setFilterStatus('all') }] : []),
    ],
  }), [isLoading, stats.total, stats.pending, stats.sent, filteredReminders.length, searchQuery, filterStatus, access, canDeleteReminders, showAddForm, viewingReminder, tasksError]);
  usePublishGuideState(guideSnapshot);

  const formatDate = (dateString?: string | null) => {
    const time = dateString ? new Date(dateString).getTime() : Number.NaN;
    if (Number.isNaN(time)) return 'No date';
    return new Date(time).toLocaleDateString('en-US', {
      month: 'short',
      day: 'numeric',
      year: 'numeric',
      hour: '2-digit',
      minute: '2-digit'
    });
  };

  return (
    <div className="space-y-6">
      {/* Header */}
      <div className="flex items-center justify-between">
        <h1 className="text-3xl font-serif font-bold tracking-tight text-navy-900 dark:text-white">Reminders</h1>
        <Button data-guide-target={reminderTargets.newButton} variant="primary" size="md" onClick={() => setShowAddForm(true)}>
          <Plus className="w-4 h-4 mr-2 inline" />
          New Reminder
        </Button>
      </div>

      {/* Stats */}
      <div data-guide-target={reminderTargets.summary} className="grid grid-cols-1 md:grid-cols-3 gap-4">
        <Card className="bg-white dark:bg-navy-950 border-l-4 border-l-navy-700">
          <CardBody className="flex items-center justify-between">
            <div>
              <p className="text-sm text-gray-600 dark:text-gray-400">Total Reminders</p>
              <p className="text-2xl font-bold text-navy-900 dark:text-white">{stats.total}</p>
            </div>
            <div className="bg-navy-800 p-3 rounded-lg">
              <Bell className="w-6 h-6 text-white" />
            </div>
          </CardBody>
        </Card>

        <Card className="bg-white dark:bg-navy-950 border-l-4 border-l-yellow-500">
          <CardBody className="flex items-center justify-between">
            <div>
              <p className="text-sm text-gray-600 dark:text-gray-400">Pending</p>
              <p className="text-2xl font-bold text-navy-900 dark:text-white">{stats.pending}</p>
            </div>
            <div className="bg-yellow-500 p-3 rounded-lg">
              <Clock className="w-6 h-6 text-white" />
            </div>
          </CardBody>
        </Card>

        <Card className="bg-white dark:bg-navy-950 border-l-4 border-l-green-600">
          <CardBody className="flex items-center justify-between">
            <div>
              <p className="text-sm text-gray-600 dark:text-gray-400">Sent</p>
              <p className="text-2xl font-bold text-navy-900 dark:text-white">{stats.sent}</p>
            </div>
            <div className="bg-green-600 p-3 rounded-lg">
              <CheckCircle2 className="w-6 h-6 text-white" />
            </div>
          </CardBody>
        </Card>
      </div>

      {/* Filters */}
      <div className="flex flex-col md:flex-row gap-4 items-start md:items-center">
        <div className="flex-1 relative">
          <Search className="absolute left-3 top-3 w-5 h-5 text-gray-400" />
          <input
            data-guide-target={reminderTargets.search}
            type="text"
            placeholder="Search reminders..."
            className="w-full pl-10 pr-4 py-2 border border-gray-200 dark:border-navy-700 rounded-lg bg-white dark:bg-navy-900 text-navy-900 dark:text-white focus:ring-2 focus:ring-blue-500 focus:border-transparent"
            value={searchQuery}
            onChange={(e) => setSearchQuery(e.target.value)}
          />
        </div>

        <select
          data-guide-target={reminderTargets.status}
          className="px-4 py-2 border border-gray-200 dark:border-navy-700 rounded-lg bg-white dark:bg-navy-900 text-navy-900 dark:text-white focus:ring-2 focus:ring-blue-500"
          value={filterStatus}
          onChange={(e) => setFilterStatus(e.target.value as any)}
        >
          <option value="all">All Reminders</option>
          <option value="pending">Pending</option>
          <option value="sent">Sent</option>
        </select>
      </div>

      {/* Reminders List */}
      <div data-guide-target={reminderTargets.list}>{isLoading ? (
        <SkeletonTable />
      ) : filteredReminders.length === 0 ? (
        <Card className="bg-white dark:bg-navy-950">
          <CardBody className="text-center py-12">
            <Bell className="w-12 h-12 text-gray-400 mx-auto mb-4" />
            <p className="text-gray-500 dark:text-gray-400">No reminders found</p>
          </CardBody>
        </Card>
      ) : (
        <div className="space-y-3">
          {filteredReminders.map((reminder) => (
            <Card key={reminder.reminderId} className="cursor-pointer hover:shadow-md transition-shadow" onClick={() => setViewingReminder(reminder)}>
              <CardBody>
                <div className="flex items-start justify-between gap-4">
                  <div className="flex-1 min-w-0">
                    <div className="flex items-center gap-2 mb-2 flex-wrap">
                      <p className="font-medium text-navy-900 dark:text-white truncate">
                        {reminderLabel(reminder)}
                      </p>
                      <Badge
                        status={reminder.isSent ? 'success' : 'warning'}
                        variant="outline"
                      >
                        {reminder.isSent ? 'Sent' : 'Pending'}
                      </Badge>
                      <Badge status="default" variant="outline">{reminder.reminderType}</Badge>
                    </div>
                    <p className="text-sm text-gray-600 dark:text-gray-400">
                      Scheduled to send: {formatDate(reminder.dueDate)}
                      {reminder.isSent && reminder.sentAt && ` · Sent ${formatDate(reminder.sentAt)}`}
                    </p>
                    {reminder.recipient?.fullName && <p className="text-sm text-gray-600 dark:text-gray-400">Recipient: {reminder.recipient.fullName}</p>}
                  </div>

                  <div className="flex gap-2 flex-shrink-0">
                    {!reminder.isSent && canManageReminder(reminder) && (
                      <button type="button" onClick={(e) => { e.stopPropagation(); openEdit(reminder); }} className="p-2 hover:bg-blue-100 dark:hover:bg-blue-900/30 rounded transition-colors" title="Change send time" aria-label={`Change send time for ${reminderLabel(reminder)}`}><Pencil className="w-5 h-5 text-blue-600" /></button>
                    )}
                    {!reminder.isSent && canManageReminder(reminder) && (
                      <button
                        onClick={(e) => { e.stopPropagation(); handleSendReminder(reminder.reminderId); }}
                        className="inline-flex items-center gap-1 rounded px-2 py-1 text-sm font-medium text-green-700 hover:bg-green-100 dark:text-green-400 dark:hover:bg-green-900/30"
                        title="Send now"
                        aria-label={`Send reminder for ${reminderLabel(reminder)} now`}
                      >
                        <CheckCircle2 className="w-5 h-5 text-green-600" />
                        Send now
                      </button>
                    )}
                    {canDeleteReminders && canManageReminder(reminder) && (
                      <button
                        onClick={(e) => { e.stopPropagation(); handleDeleteReminder(reminder.reminderId); }}
                        className="p-2 hover:bg-red-100 dark:hover:bg-red-900/30 rounded transition-colors"
                        title="Delete"
                        aria-label={`Delete reminder for ${reminderLabel(reminder)}`}
                      >
                        <Trash2 className="w-5 h-5 text-red-600" />
                      </button>
                    )}
                  </div>
                </div>
              </CardBody>
            </Card>
          ))}
        </div>
      )}</div>

      {/* Add Reminder Modal */}
      {showAddForm && (
        <ModalOverlay onClose={() => setShowAddForm(false)} className="fixed inset-0 bg-black/50 flex items-center justify-center p-4 z-50">
          <Card className="w-full max-w-md">
            <div className="flex items-center justify-between p-6 border-b border-gray-200 dark:border-navy-700">
              <h2 className="text-lg font-serif font-bold text-navy-900 dark:text-white">Create New Reminder</h2>
              <button type="button" aria-label="Help with creating a reminder" onClick={() => openCurrentGuide('create')} className="ml-auto mr-3 rounded p-1 text-blue-700 dark:text-blue-300"><CircleHelp className="h-5 w-5" /></button>
              <button
                onClick={() => setShowAddForm(false)}
                className="text-gray-500 hover:text-gray-700 dark:text-gray-400 dark:hover:text-gray-200"
              >
                <X className="w-6 h-6" />
              </button>
            </div>
            <CardBody className="space-y-4">
              <div>
                <label htmlFor="reminder-task" className="block text-sm font-medium text-navy-900 dark:text-white mb-2">Task *</label>
                <select
                  data-guide-target={reminderTargets.task}
                  id="reminder-task"
                  value={newReminder.taskId}
                  onChange={(e) => handleSelectTask(e.target.value)}
                  disabled={tasksLoading || Boolean(tasksError) || tasks.length === 0}
                  className="w-full px-3 py-2 border border-gray-200 dark:border-navy-700 rounded-lg bg-white dark:bg-navy-900 text-navy-900 dark:text-white focus:ring-2 focus:ring-blue-500 focus:border-transparent"
                >
                  <option value="">Select a task…</option>
                  {tasks.map((task) => (
                    <option key={task.taskId} value={task.taskId}>{task.title}</option>
                  ))}
                </select>
                {tasksLoading && <p className="mt-2 text-xs text-gray-500 dark:text-gray-400">Loading incomplete tasks…</p>}
                {tasksError && <p role="alert" className="mt-2 text-xs text-red-600">{tasksError} <button type="button" onClick={() => setTaskLoadAttempt((attempt) => attempt + 1)} className="underline">Retry</button></p>}
                {!tasksLoading && !tasksError && tasks.length === 0 && (
                  <p className="mt-2 text-xs text-gray-500 dark:text-gray-400">
                    No incomplete tasks are available.
                  </p>
                )}
              </div>

              <div>
                <label htmlFor="reminder-recipient" className="block text-sm font-medium text-navy-900 dark:text-white mb-2">Remind *</label>
                <select
                  data-guide-target={reminderTargets.recipient}
                  id="reminder-recipient"
                  value={newReminder.recipientId}
                  onChange={(e) => setNewReminder({ ...newReminder, recipientId: e.target.value })}
                  className="w-full px-3 py-2 border border-gray-200 dark:border-navy-700 rounded-lg bg-white dark:bg-navy-900 text-navy-900 dark:text-white focus:ring-2 focus:ring-blue-500 focus:border-transparent"
                >
                  <option value="">Select who this reminder is for…</option>
                  {users.map((user) => (
                    <option key={user.userId} value={user.userId}>{user.fullName}{user.userId === DEV_USER_ID ? ' (you)' : ''}</option>
                  ))}
                </select>
              </div>

              <div>
                <label htmlFor="reminder-channel" className="block text-sm font-medium text-navy-900 dark:text-white mb-2">Delivery *</label>
                <select
                  data-guide-target={reminderTargets.delivery}
                  id="reminder-channel"
                  value={newReminder.reminderType}
                  onChange={(e) => setNewReminder({ ...newReminder, reminderType: e.target.value as ReminderChannel })}
                  className="w-full px-3 py-2 border border-gray-200 dark:border-navy-700 rounded-lg bg-white dark:bg-navy-900 text-navy-900 dark:text-white focus:ring-2 focus:ring-blue-500 focus:border-transparent"
                >
                  {CHANNELS.map((channel) => (
                    <option key={channel} value={channel}>{channel}</option>
                  ))}
                </select>
              </div>

              <div>
                <label htmlFor="reminder-due" className="block text-sm font-medium text-navy-900 dark:text-white mb-2">Send reminder on *</label>
                <input
                  data-guide-target={reminderTargets.date}
                  id="reminder-due"
                  type="datetime-local"
                  value={newReminder.dueDate}
                  onChange={(e) => setNewReminder({ ...newReminder, dueDate: e.target.value })}
                  className="w-full px-3 py-2 border border-gray-200 dark:border-navy-700 rounded-lg bg-white dark:bg-navy-900 text-navy-900 dark:text-white focus:ring-2 focus:ring-blue-500 focus:border-transparent"
                />
              </div>

              <div>
                <label htmlFor="reminder-recurrence" className="block text-sm font-medium text-navy-900 dark:text-white mb-2">Repeat</label>
                <select data-guide-target={reminderTargets.repeat} id="reminder-recurrence" value={newReminder.recurrence} onChange={(e) => setNewReminder({ ...newReminder, recurrence: e.target.value as ReminderRecurrence })} className="w-full px-3 py-2 border border-gray-200 dark:border-navy-700 rounded-lg bg-white dark:bg-navy-900 text-navy-900 dark:text-white">
                  <option value="once">Once</option>
                  <option value="weekly">Every week</option>
                  <option value="monthly">Every month</option>
                  <option value="quarterly">Every quarter</option>
                  <option value="semiannual">Every 6 months</option>
                  <option value="yearly">Every year</option>
                </select>
              </div>

              <div className="flex gap-2 justify-end">
                <Button variant="secondary" onClick={() => setShowAddForm(false)} disabled={isSubmitting}>
                  Cancel
                </Button>
                <Button variant="primary" onClick={handleCreateReminder} disabled={isSubmitting || tasksLoading || Boolean(tasksError) || !newReminder.taskId}>
                  {isSubmitting ? 'Creating...' : 'Create'}
                </Button>
              </div>
            </CardBody>
          </Card>
        </ModalOverlay>
      )}
      {editingReminder && (
        <ModalOverlay onClose={() => setEditingReminder(null)} className="fixed inset-0 bg-black/50 flex items-center justify-center p-4 z-50">
          <Card className="w-full max-w-md">
            <CardBody className="space-y-4">
              <h2 className="text-lg font-semibold text-navy-900 dark:text-white">Change reminder send time</h2>
              <p className="text-sm text-gray-600 dark:text-gray-300">{reminderLabel(editingReminder)}{editingReminder.recipient?.fullName ? ` · ${editingReminder.recipient.fullName}` : ''}</p>
              <label htmlFor="edit-reminder-time" className="block text-sm font-medium">Send reminder on</label>
              <input id="edit-reminder-time" type="datetime-local" value={editSendTime} onChange={(event) => setEditSendTime(event.target.value)} className="w-full rounded-lg border border-gray-200 bg-white px-3 py-2 dark:border-navy-700 dark:bg-navy-900" />
              <div className="flex justify-end gap-2"><Button variant="secondary" onClick={() => setEditingReminder(null)} disabled={isSubmitting}>Cancel</Button><Button variant="primary" onClick={saveSendTime} disabled={isSubmitting || !editSendTime}>{isSubmitting ? 'Saving...' : 'Save'}</Button></div>
            </CardBody>
          </Card>
        </ModalOverlay>
      )}
      {/* Reminder Details Modal */}
      {viewingReminder && (
        <ModalOverlay onClose={() => setViewingReminder(null)} className="fixed inset-0 bg-black/50 flex items-center justify-center p-4 z-50">
          <Card className="w-full max-w-md">
            <div className="flex items-center justify-between p-6 border-b border-gray-200 dark:border-navy-700">
              <h2 className="flex items-center gap-2 text-lg font-serif font-bold text-navy-900 dark:text-white">
                <Bell className="w-5 h-5" /> Reminder Details
              </h2>
              <button type="button" aria-label="Help with reminder details" onClick={() => openCurrentGuide('details')} className="ml-auto mr-3 rounded p-1 text-blue-700 dark:text-blue-300"><CircleHelp className="h-5 w-5" /></button>
              <button
                onClick={() => setViewingReminder(null)}
                className="text-gray-500 hover:text-gray-700 dark:text-gray-400 dark:hover:text-gray-200"
              >
                <X className="w-6 h-6" />
              </button>
            </div>
            <CardBody className="space-y-4">
              <div className="flex flex-wrap items-center gap-2">
                <Badge status={viewingReminder.isSent ? 'success' : 'warning'} variant="outline">
                  {viewingReminder.isSent ? 'Sent' : 'Pending'}
                </Badge>
                <Badge status="default" variant="outline">{viewingReminder.reminderType}</Badge>
              </div>

              <div>
                <p className="text-xs font-semibold uppercase tracking-wide text-gray-500 dark:text-gray-400">Task</p>
                <p className="font-medium text-navy-900 dark:text-white">{reminderLabel(viewingReminder)}</p>
                {viewingReminder.task?.description && (
                  <p className="mt-1 whitespace-pre-wrap text-sm text-gray-600 dark:text-gray-300">{viewingReminder.task.description}</p>
                )}
                {viewingReminder.task?.status && (
                  <p className="mt-1 text-xs text-gray-500 dark:text-gray-400">Task status: {viewingReminder.task.status}</p>
                )}
              </div>

              {viewingReminder.recipient?.fullName && (
                <div data-guide-target={reminderTargets.detailsRecipient}>
                  <p className="text-xs font-semibold uppercase tracking-wide text-gray-500 dark:text-gray-400">Recipient</p>
                  <p className="text-sm text-navy-900 dark:text-white">{viewingReminder.recipient.fullName}{viewingReminder.recipient.email ? ` (${viewingReminder.recipient.email})` : ''}</p>
                </div>
              )}

              <div className="grid grid-cols-2 gap-4">
                <div>
                  <p className="text-xs font-semibold uppercase tracking-wide text-gray-500 dark:text-gray-400">Scheduled to send</p>
                  <p className="text-sm text-navy-900 dark:text-white">{formatDate(viewingReminder.dueDate)}</p>
                </div>
                <div>
                  <p className="text-xs font-semibold uppercase tracking-wide text-gray-500 dark:text-gray-400">Created</p>
                  <p className="text-sm text-navy-900 dark:text-white">{formatDate(viewingReminder.createdAt)}</p>
                </div>
                {viewingReminder.isSent && (
                  <div>
                    <p className="text-xs font-semibold uppercase tracking-wide text-gray-500 dark:text-gray-400">Sent At</p>
                    <p className="text-sm text-navy-900 dark:text-white">{formatDate(viewingReminder.sentAt)}</p>
                  </div>
                )}
              </div>

              <div className="flex gap-2 justify-end pt-2 border-t border-gray-200 dark:border-navy-700">
                {!viewingReminder.isSent && canManageReminder(viewingReminder) && (
                  <Button data-guide-target={reminderTargets.send} variant="secondary" onClick={() => { handleSendReminder(viewingReminder.reminderId); setViewingReminder(null); }}>
                    Send now
                  </Button>
                )}
                {canDeleteReminders && canManageReminder(viewingReminder) && (
                  <Button data-guide-target={reminderTargets.delete} variant="danger" onClick={() => { handleDeleteReminder(viewingReminder.reminderId); setViewingReminder(null); }}>
                    Delete
                  </Button>
                )}
                <Button variant="primary" onClick={() => setViewingReminder(null)}>Close</Button>
              </div>
            </CardBody>
          </Card>
        </ModalOverlay>
      )}
    </div>
  );
}
