import { reminderTargets as t, type GuideSnapshot, type LiveGuideSection } from './guideTypes';

export function remindersSections(snapshot: GuideSnapshot | null, support: string): LiveGuideSection[] {
  const state = snapshot?.page === 'reminders' ? snapshot.state : null;
  const access = !state || state.canDelete === null ? 'Loading your reminder permissions…' : state.canDelete
    ? 'You can create, send and delete reminders.'
    : `You can create and send reminders. Your role does not include Delete Reminders. To request it, contact ${support}.`;
  let now = 'Loading reminders…';
  if (state && !state.loading) {
    now = `${state.total} reminders: ${state.pending} pending, ${state.sent} sent.`;
    if (state.total === 0) now += ' There are no reminders in your list. Create one with **New Reminder**.';
    else if (state.shown === 0) now += ` No reminders match ${state.filter === 'all' ? '**All Reminders**' : `**${state.filter === 'pending' ? 'Pending' : 'Sent'}**`}${state.search.trim() ? ` and your search “${state.search.trim()}”` : ''}.`;
    else now += ` ${state.shown} shown with **${state.filter === 'all' ? 'All Reminders' : state.filter === 'pending' ? 'Pending' : 'Sent'}**${state.search.trim() ? ` and search “${state.search.trim()}”` : ''}.`;
  }
  if (state?.dialog === 'create' && state.taskListFailed) now += ' The incomplete-task list failed to load. Close this guide and select **Retry**.';
  return [
    { id: 'right-now', title: 'Right now', paragraphs: [now, access], steps: state && !state.loading && state.total === 0 ? [{ text: 'Open **New Reminder** to create one.', target: t.newButton }] : undefined, actions: state && !state.loading && state.total > 0 && state.shown === 0 ? snapshot?.actions : undefined },
    { id: 'about', title: 'About reminders', paragraphs: [
      'This page lists reminders addressed to you. Reminders you create for someone else appear in their list, not yours.',
      '**Total Reminders**, **Pending** and **Sent** count your reminders. The cards do not filter the list. Automatic Task / PCAR Reminder Policy reminders are separate.',
    ] },
    { id: 'find', title: 'Find a reminder', steps: [
      { text: 'Enter a task title in **Search reminders...**. Search matches the task title only.', target: t.search },
      { text: 'Choose **All Reminders**, **Pending** or **Sent**. Search and status work together.', target: t.status },
      { text: 'Select a reminder to open **Reminder Details**.', target: t.list, hint: 'A reminder must be visible in the list.' },
    ] },
    { id: 'create', title: 'Create a reminder', steps: [
      { text: 'Select **New Reminder**.', target: t.newButton },
      { text: 'Select an incomplete **Task**.', target: t.task, hint: 'Open Create New Reminder first.' },
      { text: 'Check **Remind** and select one active person. An individual assignee is filled in; for a group task, choose the person.', target: t.recipient, hint: 'Open Create New Reminder first.' },
      { text: 'Choose **Delivery**: APP is in-app, EMAIL is email and BOTH uses both.', target: t.delivery, hint: 'Open Create New Reminder first.' },
      { text: 'Set **Due Date**, the reminder time, in your browser’s time zone. This is not the task due date.', target: t.date, hint: 'Open Create New Reminder first.' },
      { text: 'Choose **Repeat** and select **Create**. A past time is processed immediately; a future time is scheduled.', target: t.repeat, hint: 'Open Create New Reminder first.' },
    ] },
    { id: 'details', title: 'Read reminder details', paragraphs: [
      '**Reminder Details** shows the task, its status, recipient, delivery type, **Due Date** and **Created**. **Sent At** appears for a reminder marked Sent.',
      'The repeat setting is not shown for an existing reminder. The task status and reminder status describe different things.',
    ], steps: [{ text: 'Check **Recipient**.', target: t.detailsRecipient, hint: 'Open a reminder first.' }] },
    { id: 'repeat', title: 'Set or stop repeat reminders', paragraphs: [
      '**Once** does not repeat. **Every week** adds seven days; **Every month**, **Every quarter**, **Every 6 months** and **Every year** add one, three, six or twelve calendar months.',
      'If the next month has fewer days, the date is adjusted to its last day. Later dates are calculated from that adjusted date. If dates have passed, the next future date is chosen; missed occurrences are not replayed. Repeats are calculated in UTC, so the displayed local time can shift when daylight saving changes.',
      'After each attempt a repeating reminder stays **Pending** and its **Due Date** advances. Reminders are not sent for tasks that are already completed.',
      !state || state.canDelete === null ? 'Loading your permission to delete reminders.' : state.canDelete ? 'To stop a repeating reminder, select **Delete** on the reminder. Deletion cannot be undone.' : `To stop a repeating reminder, ask a user with **Delete Reminders** to delete it. Contact ${support} for help.`,
    ] },
    { id: 'statuses', title: 'Understand statuses and delivery', paragraphs: [
      '**Pending** means the next occurrence has not been processed. **Sent** means the DMS attempted the one-time reminder; it does not confirm the person received it.',
      'The background check runs every five minutes. Delivery also depends on notification settings and, for email, the mail service. Check junk mail and ask an administrator to review the Audit Trail if needed.',
      '**Mark as sent** in the list and **Mark as Sent** in details attempt delivery now. A one-time reminder becomes **Sent**; a repeating reminder advances its next date and remains **Pending**.',
    ] },
    { id: 'actions', title: 'Send or delete a reminder', steps: [
      { text: 'For a pending reminder, select **Mark as Sent** in its details to attempt delivery now.', target: t.send, hint: 'Open a pending reminder first.' },
      ...(state?.canDelete ? [{ text: 'Select **Delete** to remove it permanently. There is no edit action; create a new reminder to change it.', target: t.delete, hint: 'Open a reminder first.' }] : []),
    ] },
    { id: 'troubleshooting', title: 'Troubleshooting', bullets: [
      'You expected reminders but the list is empty: confirm you are the recipient and clear the search and status filter. Refresh the page; if it remains empty, contact ' + support + '.',
      'A task is missing: completed tasks are excluded. Check your task access or ask its owner.',
      'The task list failed to load: select **Retry**. If it still fails, contact ' + support + '.',
      'The reminder list or the users for the form failed to load: refresh the page. If it still fails, contact ' + support + '.',
      'Creation fails: select a task, recipient and date, and check that the task is still incomplete and the recipient is active.',
      'A reminder stays Pending after its time: check whether the task is completed; otherwise allow time for the background check or use **Mark as Sent**.',
      'The recipient received nothing: check the recipient, delivery type and junk folder; ask an administrator to check notifications and the Audit Trail.',
      ...(state && state.canDelete === false ? ['Delete is missing: your role does not include **Delete Reminders**. Contact ' + support + '.'] : []),
      'A create, send or delete error appears: check the displayed reason, retry the action and contact ' + support + ' if it continues.',
    ] },
  ];
}
