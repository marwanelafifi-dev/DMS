# Corrections found in the code

- The Reminders list is per recipient, including for Full Access; creating for another person does not add the item to the creator's list.
- Mark as sent / Mark as Sent attempts delivery now. A one-time attempt becomes Sent even when delivery fails; repeating attempts advance their next date and remain Pending.
- Repeat is supported. Existing reminder list responses omit the repeat value. Month-end dates are clamped, then later dates are calculated from the clamped date.
- Manual reminder times use the browser's time zone, not the platform schedule time zone. The reminder due date is its send time, not its task due date.
- A task's individual assignee is selected when present; group tasks require choosing the recipient. Search matches task titles, and cards do not filter.
- Reminder email links currently use /tasks even for PCARs. Verify the notification link independently before documenting it.
- Reminder database-load failures can be returned as an empty list. A guide cannot detect this as an error until the separate fix lands.
- Full Access can monitor VP approvals; a Full Access user who is also assigned to the folder can make a decision if their other workflow permissions permit it.
- Evidence links are not universally exactly one; upload selection is required when required documents are configured, and links can be added afterwards.
- Document status uses Final Review, while the workflow stage tab uses Final Quality (Stage 3).
- Document Library searches metadata across accessible folders while search text is entered; My Submissions stays restricted to the current user's submitted documents.
- Historical PCAR Archive is a separate page guarded by PCAR and Historical PCAR Archive access; import and moving eligible open records require their own permissions.
- Download Backup is database-only and excludes stored files. Scheduled backups use the configured platform time zone; the scheduler falls back to UTC for an invalid zone.
- An open linked task blocks a document review. A linked PCAR in submitted status no longer triggers this open-task block, even before verification closes it.
- The workspace audit-plan tab shows Cycle plan, while `/audits` opens the standalone journey register; both can use the same journey-record guidance. The record form no longer exposes controlled plan/report document fields. Saving the cycle plan requires Admin Panel access; creating or updating a stage record requires Create PCAR Findings and standard access.
- Moving eligible historical PCARs creates live RCA tasks assigned to active linked owners and marks the archived records as moved. The current confirmation text calls them live PCARs; the guide describes the backend behavior.

---
# Enhance the DMS Page Guide on every page

> **How to use:** save this file in the DMS repository, for example as `docs/page-guide-enhancement.md`. Open Claude Code or Codex there and say: "Read docs/page-guide-enhancement.md and follow it." The agent explores the code and replies with a plan before it changes anything.

## Goal

The DMS has an in-app Page Guide in `web/src/components/page-guide/`, with its content in `guideRegistry.ts`. It opens as a modal titled "<Page> Guide", with the subtitle "Clear, role-aware guidance for the page you are viewing.", an **ON THIS PAGE** list of sections and a **Got it** button. Enhance it on **every page** so that it:

1. **Shows the live page state.** It uses the user's real numbers, filters, search and selection to explain what they're looking at right now.
2. **Gives role-specific answers.** It says plainly what this user can and can't do, and who to contact for access.
3. **Includes how-tos and troubleshooting.** It gives step-by-step tasks, what each status means, the rules users run into, and fixes for common problems.
4. **Offers "Show me" highlights.** A button points to the control being described.

Everything the guide says must match what the code does today. Sections 7 and 8 were written from the project's development notes (current to 12 December 2026) and a screenshot of the Reminders guide, not from the code. The code is the authority: confirm each fact, correct what has changed and remove what no longer applies. Items marked **VERIFY** weren't settled by the notes.

### What's wrong with the current guide

The Reminders guide has the sections About Reminders, Viewing and filtering reminders, Viewing reminder details, Creating a reminder, Reminder delivery, Reminder status and Reminder actions. Typical text:

- "The page can include Total Reminders, Pending, Sent, Search, Status filter, Reminder results, and New Reminder when available to the signed-in account."
- "Reminder actions may depend on assigned access."
- "If no reminders match the current view, the page may display 'No reminders found.'"

Problems:

- It lists the names of UI elements instead of explaining what they mean and how to use them.
- It hedges ("can include", "may display", "when available", "may depend on access") because it doesn't use the user's role or the page state. The new guide uses both, so it can answer directly.
- It doesn't explain statuses, the rules users run into, what happens next, or what to do when something goes wrong.
- It doesn't help users find the controls it mentions.

## 1. Ground rules for this repository

- Expect a **web-only change with no database migration**. Reading the support contact (4.3) may need a small API change. If anything needs a migration, stop and ask me first.
- Don't start Docker or the full stack locally; I deploy on Ubuntu. Verify with type-check, Vitest and the production build (section 10). Where only a browser can prove something, give me a short manual checklist instead.
- On the Windows workstation, use `npm.cmd` (PowerShell blocks `npm.ps1`). On Node 26, set `NODE_OPTIONS=--no-experimental-webstorage` in the test process's environment so the Vitest workers inherit it.
- Commit in small, logical commits. Don't push or deploy unless I ask. Leave unrelated local changes alone, such as `.claude/settings.local.json`.

## 2. Step 0: explore, then reply with a plan

Don't change any code yet. Read:

- `web/src/components/page-guide/`: the modal, `guideRegistry.ts`, how the guide opens, how it's role-aware today, and which routes have a guide.
- `web/src/App.tsx` (routes and their `RequirePageAccess` guards), `web/src/components/layout/MainLayout.tsx`, `Sidebar.tsx` and `Navbar.tsx`, `web/src/hooks/usePageAccess.ts` and `useAuth.tsx`, and the `web/src/utils/api.ts` calls for `GET /api/page-access-roles/current` and `GET /api/folders/my-permissions`.
- Each page component, and the dialogs the guide will explain.

Then reply with:

1. **Page inventory:** every route a user can reach, with its page name, guard or permission, whether it has a guide today, main features, the permissions involved, and its loading, empty and error states. Compare it with section 8 and say what's missing on either side.
2. **Current guide mechanics:** how content is stored and rendered, how role-awareness works, and what you'll keep.
3. **Contradictions:** every fact in sections 7 and 8 that the code contradicts, with the actual behavior.
4. **Plan:** how you'll build section 4 in this codebase, the files you'll add or change, and the page order after Reminders.
5. **Questions,** including the support contact (4.3) if no Support Email is set or non-admins can't read it.

Then stop and wait for my approval.

## 3. Accuracy rules

- Base every statement on the code. Write UI labels exactly as they appear on screen, in bold (**New Reminder**). Reuse the label constants and helpers the components use, such as `utils/documentStatus.ts` for document status labels, so a renamed label can't leave the guide behind.
- Don't hedge when the guide can know the answer. Replace "may", "can include", "when available to your account" and "depending on your access" with the actual answer for this user and this state. Keep "may" only for things outside the app's control, such as a mail server delaying an email.
- Don't describe features that don't exist or behavior the code doesn't implement. Features the notes list as not delivered yet, such as the ISO audit checklist screen, stay out of the guide.
- If the code doesn't settle a fact, add it to your questions instead of guessing.
- Keep changes to page components small: publishing the state snapshot, `data-guide-target` attributes, quick-fix actions and the dialog help buttons. Don't change how pages behave.

## 4. Architecture

Extend the existing Page Guide rather than replacing it. The TypeScript shapes below show the idea; adapt them to what `guideRegistry.ts` already does.

### 4.1 Guide definitions

```ts
type GuideTargetId = string; // one of the exported target constants (4.6)

type GuideContext<S> = {
  state: S;                                    // live page snapshot (4.2)
  can: (capability: string) => boolean;        // the same checks the page uses (4.3)
  roleLabel: string;                           // the user's role, as the Navbar shows it
  support: { name: string; contact?: string }; // from Platform Settings (4.3)
  actions: Record<string, () => void>;         // safe quick fixes the page registers (4.4)
};

type GuideDefinition<S> = {
  pageId: string;                                        // 'reminders'
  route: string;                                         // '/reminders'
  title: string;                                         // 'Reminders Guide'
  purpose: string;                                       // one sentence: what the page is for
  rightNow: (ctx: GuideContext<S>) => GuideBlock[];      // live summary (4.4)
  sections: GuideSection<S>[];
  openTo?: (ctx: GuideContext<S>) => string | undefined; // section to open on (4.5)
  related?: string[];                                    // pageIds of related guides
};

type GuideSection<S> = {
  id: string;
  title: string;                                // task-first: "Find a reminder"
  requires?: string;                            // capability needed for this section
  whenNoAccess?: 'explain' | 'hide';            // 4.3
  blocks: (ctx: GuideContext<S>) => GuideBlock[];
};

type GuideBlock =
  | { type: 'text'; text: string }
  | { type: 'steps'; steps: { text: string; target?: GuideTargetId; hint?: string }[] }
  | { type: 'table'; columns: string[]; rows: string[][] }
  | { type: 'tip'; text: string }
  | { type: 'noAccess'; text: string }
  | { type: 'faq'; items: { q: string; a: string; target?: GuideTargetId }[] }
  | { type: 'quickFixes'; items: { label: string; action: string }[] }
  | { type: 'showMe'; target: GuideTargetId; label: string; hint?: string };
```

- Keep the content in `web/src/components/page-guide/` (one file per page if the registry gets large) and load it only when the guide opens.
- Render bold UI labels with a small safe formatter. Never inject raw HTML.

### 4.2 Live page state

- Add a small provider in `MainLayout`, which is the single shared parent route, and a hook that pages call to publish a read-only snapshot, for example `usePublishGuideState('reminders', snapshot)`.
- Build each snapshot from state the page already holds. The guide never fetches page data itself.
- Include only what the user can already see: counts, the active filter, sort and search, how many results are shown, loading, empty and error flags, which dialog is open and for which item, the validation errors of an open form, and the effective permissions the page has already loaded.
- If the state changes while the guide is open, for example after a refresh, the guide updates.
- Never log, store or send the snapshot.

Example for Reminders:

```ts
type RemindersGuideState = {
  status: 'loading' | 'ready' | 'error';
  counts: { total: number; pending: number; sent: number }; // the summary cards
  filter: 'all' | 'pending' | 'sent';
  search: string;
  shownCount: number;
  openDialog?:
    | { kind: 'details'; reminderStatus: string; taskStatus: string }
    | { kind: 'create'; errors: string[]; taskListFailed: boolean };
};
```

### 4.3 Role-specific answers

- Use the sources the page already uses: `usePageAccess()` flags (from `GET /api/page-access-roles/current`) for page capabilities, and the effective folder and file permissions the page has loaded (`GET /api/folders/my-permissions`, with `documentId` for a file) for content actions. Never request the full role matrix; that endpoint is for Full Access only.
- Replace the static subtitle with the user's access, for example "Guidance for your access: Manager", using the role name the Navbar shows.
- For each action the guide covers:
  - **The user can do it:** explain it with steps.
  - **The user can't, and it's an everyday action** (`whenNoAccess: 'explain'`, the default): one plain sentence that gives the reason when it's known, such as "Your role doesn't include deleting reminders" or "Your access to this folder doesn't include uploading", followed by "To request it, contact {support}."
  - **Admin-only or sensitive features** (`whenNoAccess: 'hide'`): leave the section out.
- **Support contact:** use the **Support Email** from Admin Panel → Platform Settings → General. Read it the way other pages read platform settings. If only administrators can read those settings, add just the support email to the existing public branding response (`/api/branding/...`) rather than opening up the whole settings object. If no Support Email is set, write "your DMS administrator".
- The guide only informs. Server-side permission checks stay as they are.

### 4.4 "Right now" summary

The first section of every guide, built from the snapshot. It answers "what am I looking at?":

- **Loading:** for example "Loading reminders…".
- **Error:** what failed, what to try ("Refresh the page") and who to contact if it keeps happening.
- **Loaded:** the totals, the active filter and search, and how many results are shown.
- **Empty**, two different cases:
  - nothing exists yet: say so, and how items get created (with **Show me** if this user can create them);
  - search or filters hide everything: say which ones, and offer quick fixes.
- **What you can do here:** one line for this user's access.

On a page with no meaningful state, show only the access line.

**Quick fixes** are buttons such as **Clear search** or **Show all reminders** that call actions the page registers. Allow only reversible changes to what's on screen: search, filters, sort and paging. The guide never creates, changes, sends or deletes data. After a quick fix, close the guide so the user sees the updated page.

### 4.5 Opening on the right section

- `openTo(ctx)` chooses the first section to show: when an item dialog is open, the section about that item; when a form is open, that task's how-to; when a document preview is open (the `preview` URL parameter), the Document Preview sections (8.3); on an error or an empty filtered list, troubleshooting; otherwise **Right now**.
- Keep the existing way to open the guide, and add:
  - a small **?** button in the header of each major dialog, such as **Create New Reminder**, **Reminder Details** and the Document Workflow review dialog, that opens the guide at the matching section. The guide opens above the dialog and returns focus to it when it closes;
  - the keyboard shortcut **?**. Listen for the `?` key value rather than a key code so it works on every keyboard layout, ignore it while the user is typing in a field, and check it doesn't clash with the existing shortcuts (4.8).
- Keep the left list in sync with scrolling, so the current section stays highlighted, and leave out sections this user can't see.

### 4.6 "Show me" highlights

1. **Targets.** Add a stable `data-guide-target` attribute to each control the guide points to, such as `reminders.search`, `reminders.statusFilter`, `reminders.newButton`, `reminders.summary` and `reminders.list`. Export the IDs as constants that both the component and the guide import, so a typo fails the type-check.
2. **When to offer it.** Show **Show me** next to a step, answer or section only when its target is rendered, visible and usable for this user. Treat a target behind an open dialog or the document preview as unavailable. If it's unavailable for a known reason, show the hint instead, for example "Open a reminder first to see this field."
3. **What it does.**
   - Steps the guide aside, keeping its section and scroll position, and releases its focus trap.
   - Scrolls the target into the middle of the screen.
   - Dims the rest of the page, draws an outline ring around the target, and shows a short callout beside it with the control's name, one sentence about it, and **Back to guide** and **Done** buttons.
   - Moves focus to the callout and announces it to screen readers, for example "Highlighted: New Reminder button".
4. **How it ends.**
   - **Back to guide** or **Esc** reopens the guide where it was, with focus on the **Show me** button that was used.
   - **Done**, or a click on the dimmed area, closes both.
   - A click on the highlighted control ends the highlight and lets the click go through, so users can try it straight away.
5. **Robustness.** Reposition on scroll and resize. The callout never covers the target and flips sides near the edge of the screen. Remove the highlight on route change. Support dark mode, the collapsed and expanded sidebar, and small screens, where the callout becomes a bottom sheet.
6. **Dependencies.** Build it in-house; it's a small component. Don't add a tour library. Use the Radix and Lucide components the app already has.

### 4.7 Layout

Keep the current look: title, subtitle, **ON THIS PAGE** and **Got it**. Example of the new layout:

```
┌─────────────────────────────────────────────────────────────────────────┐
│ Reminders Guide                                                       x │
│ Guidance for your access: Manager                                       │
├──────────────────────┬──────────────────────────────────────────────────┤
│ ON THIS PAGE         │ ┌ Right now ───────────────────────────────────┐ │
│ ▸ Right now          │ │ 12 reminders: 4 pending, 8 sent.             │ │
│   About reminders    │ │ No Pending reminders match "contract".       │ │
│   Find a reminder    │ │ [Clear search]  [Show all reminders]         │ │
│   Create a reminder  │ │ You can create reminders and send them now.  │ │
│   Reminder details   │ └──────────────────────────────────────────────┘ │
│   Statuses           │                                                  │
│   Delivery           │ Create a reminder                      [Show me] │
│   Actions            │ 1. Select New Reminder.                          │
│   Troubleshooting    │ 2. …                                             │
├──────────────────────┴──────────────────────────────────────────────────┤
│ Still stuck? Ask the AI Assistant or contact {support}         [Got it] │
└─────────────────────────────────────────────────────────────────────────┘
```

- Section order: Right now, About, how-tos, reference (details, statuses, delivery, actions), Troubleshooting and FAQ, Related guides.
- Footer: "Still stuck? Ask the AI Assistant or contact {support}" and **Got it**. The AI Assistant is the floating button at the bottom right of every page.
- On narrow screens, the left list becomes a dropdown at the top.

### 4.8 Notes on this codebase

These come from past sessions in the development notes:

- `globals.css` has bare `h1`, `h2` and `h3` color rules that beat Tailwind color classes. They made headings unreadable in colored headers before (modal titles, and later the AI Assistant header, which needed an inline style). Set heading colors explicitly in the guide and the callout.
- Dark mode uses the `.dark` class. Give every new surface dark-mode styles that match the existing navy palette.
- Animations are plain CSS keyframes in `globals.css` with a `prefers-reduced-motion` guard, following `page-fade-in`. Don't add an animation library.
- Layers: the document preview overlay is `z-[70]`, the AI Assistant `z-[75]`, and dialogs start at `z-[80]`. The guide must open above whatever is open, and the highlight must sit above the target's container.
- The sidebar publishes its width as `--dms-sidebar-width`; the document preview renders through a portal on `document.body`.
- Reuse `utils/folderPath.ts` for folder paths and `utils/documentStatus.ts` for status labels and colors.
- Existing shortcuts: Backspace goes to the parent folder in the Document Library; `+`, `-`, `0` and Ctrl/Cmd + scroll zoom the preview; the arrow keys, Enter and Esc drive search suggestions.

## 5. Writing standards

- Open each guide with one sentence on what the page is for.
- Give sections task-first titles, such as "Find a reminder", "Create a reminder" and "Change or cancel a reminder", rather than "Viewing and filtering reminders".
- Write in the second person and the present tense, in short sentences and plain English. Use no internal names such as enum values, API routes or database fields.
- Write UI labels exactly as on screen, in bold.
- Use the app's own names: **Document Workflow** (not C-Doc), **Tasks (Internal Use)**, **PCAR (Auditor Findings)**, **Full Access**, and the document statuses **Draft**, **QA Review**, **Manager Review**, **Correction Needed**, **Final Review**, **VP Approval** and **Released** (VERIFY the exact VP label).
- Number the steps: one action per step, at most seven, ending with what happens next.
- Status tables have the columns Status | What it means | What happens next | What you can do.
- Troubleshooting tables have the columns Problem | Why it happens | How to fix it.
- Say which time zone applies when it matters. Schedules use the platform time zone set in Admin Panel → Platform Settings → General (Africa/Cairo by default).
- Keep each section to about 120 words, so a whole guide reads in about three minutes.
- Use one term per concept across all guides. Keep a short glossary in the guide folder and follow it.

## 6. What every page's guide covers

Include what applies to the page:

1. **Right now** (4.4).
2. **About:** what the page is for, who uses it, what each summary card counts, and whether selecting a card filters the list.
3. **Finding things:** search (which fields it matches), filters, sorting and paging, and how they combine.
4. **Reading an item:** what each column and detail field means.
5. **Tasks:** one how-to per action the page offers, with required fields and validation rules (from the form code), what happens after saving (notifications, emails, status changes, audit entries) and whether it can be undone. Role variants per 4.3.
6. **Statuses and rules:** every status the code defines, what moves an item from one to the next (a person, an approval, a scheduled job), and what the user can do in each.
7. **Troubleshooting and FAQ:** every empty state, error message and validation message on the page, missing buttons (access), and the questions users are most likely to ask.
8. **Related guides:** links to the guides of pages that work together.

## 7. Reminders guide: reference content

Build this page first; it's the model for the others. Fill each `{placeholder}` from the live state or the code, resolve each **VERIFY**, and drop what doesn't apply.

### Facts from the development notes (confirm in the code)

- Route `/reminders`, guarded by the Reminders page permission.
- Summary cards **Total Reminders**, **Pending** and **Sent**; a **Search reminders…** box; a status filter with **All Reminders**, **Pending** and **Sent**. Each item shows the task title, status, delivery type and due date. Selecting a reminder opens **Reminder Details**: the task's title, description and status; the recipient's name and email; the due, created and sent dates; and the **Send now** and **Delete** actions.
- **Create New Reminder** loads all of the user's accessible tasks each time it opens and lists only tasks that aren't done or completed; open, in-progress and submitted tasks can be chosen. If a page of tasks fails to load, it shows an error with retry instead of a partial list. The API also refuses a reminder for a task completed after the dialog opened.
- **Remind** starts as the selected task's assignee and can be changed to any active user.
- Delivery types: in-app (`APP`), email (`EMAIL`) or both (`BOTH`); each channel is used once.
- If the chosen date and time has already passed, the reminder is sent at once ("Reminder created and sent now"). Otherwise it's scheduled ("Reminder scheduled — it will be sent at the due date/time").
- A background check sends due reminders every 5 minutes. **Send now** sends a pending reminder at once. Each reminder occurrence is sent at most once: nothing is resent automatically, even after an email failure.
- In-app reminders appear under the notifications bell and open the task. Reminder emails are branded "DMS - Si-Ware Systems" and have a **View Task** button. Both channels need the global **Email and In-App Notifications** switch on, and email also needs a working email configuration (Admin Panel → Notifications).
- The DMS records when the mail server accepts an email; it can't confirm delivery to the inbox. When no channel delivers, the Audit Trail records the reminder as not delivered.
- Reminders are never sent for a completed task: creation, **Send now** and the 5-minute check all refuse, and a final check runs just before sending. Releasing a document doesn't complete its task.
- Deleting a reminder needs the **Delete Reminders** role permission (Full Access by default).
- Automatic Task and PCAR reminders come from the **Task / PCAR Reminder Policy** (`/reminders/policy`, 8.8). They're separate from the reminders created on this page.
- **VERIFY:** which reminders the list shows for each role (the API uses a per-user query); whether **New Reminder** and **Send now** need a permission; the exact labels for delivery types and actions; whether any status other than Pending and Sent exists; whether **Due Date** is the reminder's send time (as the code suggests) rather than the task's due date; whether a reminder can be edited.

### Right now

- Loading: "Loading reminders…"
- Error: "Reminders didn't load. Refresh the page. If it keeps happening, contact {support}."
- Loaded: "{total} reminders: {pending} pending, {sent} sent." Then one of:
  - "You're viewing all reminders."
  - "You're viewing {Pending|Sent} reminders{ that match "{search}"}: {shownCount} shown."
  - Nothing matches: name what hides the results, for example "No Pending reminders match "contract"." Offer **Clear search** and **Show all reminders**.
  - No reminders at all: "There are no reminders yet." If the user can create one: "Create one with **New Reminder**." with **Show me**.
- Access line, built from the actual capabilities, for example: "You can create reminders and send them now. Deleting reminders isn't part of your role."

### About reminders

- "A reminder sends one person a notice about one open task, in the app, by email or both, at the date and time you choose." (VERIFY that a reminder has exactly one recipient.)
- Which reminders appear here, for this user's role (VERIFY).
- The cards: **Total Reminders** counts all of them, **Pending** those not sent yet, **Sent** those already sent. Say whether selecting a card filters the list (VERIFY).
- "Tasks and PCARs also get automatic reminders, set by the Task / PCAR Reminder Policy. Those don't appear here." (VERIFY that they don't.) For users who can manage the policy, link to it.

### Find a reminder

1. Type in **Search reminders…**. It matches {fields} (VERIFY). Show me: `reminders.search`.
2. Choose **All Reminders**, **Pending** or **Sent**. Show me: `reminders.statusFilter`.
3. Search and filter work together.
4. Select a reminder to open **Reminder Details**.

### Reminder details

| Field | What it means |
|---|---|
| Reminder status | Whether the DMS has sent the reminder. See Statuses. |
| Delivery type | In-app, email or both. |
| Task title and description | The task the reminder is about. |
| Task status | The task's own progress, separate from the reminder. A reminder can be **Sent** while its task is still open. |
| Recipient | The person who receives it, with their email address. |
| Due Date | When the reminder is sent, not the task's due date (VERIFY). |
| Created date | When the reminder was created. |
| Sent date | When the DMS sent it, shown once it has been sent (VERIFY). |

### Create a reminder

If the user can create reminders:

1. Select **New Reminder**. Show me: `reminders.newButton`.
2. Choose the task. Only tasks that aren't done or completed are listed.
3. Check **Remind**. It starts as the task's assignee; choose another active user if needed.
4. Choose how to deliver it: in-app, email or both.
5. Set the date and time. A time that has already passed sends the reminder straight away.
6. Select **{Create}** (VERIFY the label). The confirmation says whether it was sent now or scheduled.

If the user can't (VERIFY whether creating is restricted): "Your role doesn't include creating reminders. To request it, contact {support}."

### Delivery

- In-app: a notice under the bell; selecting it opens the task.
- Email: from "DMS - Si-Ware Systems", with a **View Task** button. If it doesn't arrive, check the junk or spam folder first.
- Timing: due reminders are checked every 5 minutes, so one can arrive up to about 5 minutes after its time. VERIFY whether the date and time field uses the browser's local time or the platform time zone, and say which.
- When notifications are switched off for the whole DMS, nothing is delivered. Show this line only to users who can open Admin Panel → Notifications, and say where to check.

### Statuses

| Status | What it means | What happens next | What you can do |
|---|---|---|---|
| **Pending** | Scheduled, not sent yet. | Sent at its time by the 5-minute check, or straight away with **Send now**. Never sent if its task is completed first. | **Send now**; **Delete** (needs Delete Reminders). |
| **Sent** | The DMS has sent it (VERIFY whether this also covers attempts where a channel failed). | Nothing more; it's never resent automatically. | Create a new reminder to send it again; **Delete** (needs Delete Reminders). |

Add a row for any other status the code defines.

### Actions

- **Send now:** sends a pending reminder at once (VERIFY who may use it).
- **Delete:** removes the reminder; needs **Delete Reminders**. Say whether it can be undone (VERIFY).
- Changing a reminder: if there's no edit action, say "To change a reminder, delete it and create a new one." (VERIFY.)

### Troubleshooting and FAQ

| Problem | Why it happens | How to fix it |
|---|---|---|
| "No reminders found" | The search or status filter hides everything, or there are no reminders yet. | **Clear search**, then **Show all reminders**. |
| A task is missing from **Create New Reminder** | It's done or completed, or you don't have access to it. | Completed tasks can't get reminders. Ask the task's owner about access. |
| The task list shows an error | A page of tasks failed to load. | Select retry. If it keeps failing, contact {support}. |
| **New Reminder** is missing | Your role doesn't include creating reminders (VERIFY). | Contact {support}. |
| **Delete** is missing | Your role doesn't include **Delete Reminders**. | Contact {support}. |
| A reminder is still **Pending** after its time | The check runs every 5 minutes, or its task was completed (then it's never sent). | Wait 5 minutes, or select **Send now**. |
| The recipient got nothing | Wrong recipient or delivery type, the email went to junk, or notifications are off for the DMS. | Check **Recipient** and **Delivery type** in **Reminder Details**, then the junk folder. Administrators can check Admin Panel → Notifications and the Audit Trail. |
| It says **Sent** but the email never arrived | The DMS confirms only that the mail server accepted it. | Check junk or spam, then ask an administrator to check the Audit Trail. |
| The task status and reminder status don't match | They track different things. | See **Reminder details** above. |
| The cards and the list show different numbers | The cards count all your reminders; the list shows only those that match your search and filter. | Clear the search and choose **All Reminders**. |

FAQ (answer from the code):

- Does finishing a task stop its pending reminders? (Yes: they're never sent.)
- Can I remind a group, or several people at once? (VERIFY.)
- How are these reminders different from the automatic Task and PCAR reminders?
- Can I change a reminder after creating it? (VERIFY.)

### Show me targets

`reminders.summary`, `reminders.search`, `reminders.statusFilter`, `reminders.list` and `reminders.newButton`; inside dialogs, `reminders.create.task`, `reminders.create.recipient`, `reminders.create.delivery`, `reminders.create.dateTime`, `reminders.details.recipient`, `reminders.details.sendNow` and `reminders.details.delete`.

## 8. Page briefs (from the development notes; confirm each in the code)

Each brief lists what that page's guide must cover beyond section 6. For routes marked VERIFY, use the route list in `App.tsx`.

### 8.1 Dashboard (`/`)

- **Right now:** the user's own numbers on each card: **My Open Tasks**, **My Overdue Tasks**, **Awaiting My Approval** (only for roles with Approve), **My Submitted Documents** (including how many need correction) and **My Checked-Out Docs**; any count that couldn't load; the current stage of the ISO Surveillance Journey; whether the user's Google Calendar is connected.
- **Explain:** each card and row opens the exact item: the highlighted task, the approval's review dialog, the document preview, or the library's **My Submissions** view. Tasks assigned to the user's groups count as theirs. VP Approval items the user can only monitor don't count as awaiting their approval. Announcements: the list, **View all** and the detail view.
- **How-tos:** open the next item that needs action; read announcements; connect Google Calendar, use **Sync Now** and read the month view.
- **Role answers:** roles without Approve have no **Awaiting My Approval** card or panel. Say so if the user looks for approvals.
- **Troubleshooting:** a count shows as unavailable (refresh, then contact {support}); Google Calendar must be connected with the user's own Si-Ware Google account; meetings with "ISO" in the title get automatic reminders when first detected, 1 day before and 10 minutes before (VERIFY).
- **Show me:** each card, the ISO journey, the calendar card and the announcements panel.

### 8.2 Document Library (`/documents`)

- **Right now:** the current folder path; how many files and subfolders it holds; whether search is on (search covers every folder the user can access and shows each result's path); active status and tag filters; the **My Submissions** view; how many items are selected; what this user can do in this folder, from its effective permissions; whether this is an **Evidences** folder.
- **Explain access:** what a user sees and can do comes from folder grants, the folder's Owner, Manager and VP assignments, Allow and Deny overrides for users and groups (Deny wins), and role-wide options such as **Read Only to All Folders**, **Read and Write to All folders** and **Full Access to All Folders**. Use this to answer "why can't I see this folder?" and "why is this button disabled?".
- **How-tos:**
  - **Upload:** Description, Category, Department and Version are required; tags are optional; several files can be chosen at once with Ctrl/Cmd-click or Shift-click. **Save as Draft** keeps the file in the library; **Submit** starts the Document Workflow.
  - **Submit for approval:** needs the Submit for Approval permission on the file, and the folder must have an active Owner and at least one Manager. A document can be in only one active workflow at a time.
  - **Download** vs **Download for Editing:** the second checks the file out and locks it. Only the person holding the lock can upload a new version until it's released or force-unlocked. (VERIFY the lock timeout; the notes say 60 minutes, with automatic unlock.)
  - **Upload New Version:** **Save as Draft** or **Submit for Approval**; the file name can be changed; only the file's current owner or Full Access can change its owner.
  - **Version History:** review, download and revert (the new version is labelled "Restored from …"); deleting an old version needs **Delete Old Document Versions** and typing `DELETE`.
  - **Move, copy, rename and delete:** deleting needs typing `DELETE`; deleted items go to the Recycle Bin, which Full Access users can restore from.
  - **Shortcuts and links:** **Create shortcut**, **Get protected link**, **Share by email**, **Copy link** (folder) and **Copy file link**. Shortcuts and protected links each need their own role permission. A link or email never grants access: the recipient must sign in and already have access.
  - **Folder Permissions**, **File Permissions** and **Edit Folder** (Owner, Manager(s) and VP(s)); only Full Access can transfer folder ownership.
  - **Bulk Actions:** needs **Manage Bulk Actions**, and each file's own permissions still apply.
  - **Evidence:** in an **Evidences** folder, uploads take the active audit cycle, each file must be assigned to exactly one required process document, and files get Evidence IDs such as `SWS-E001-27-9001`. The **Supports process** column groups evidence by process, and the **Evidence links** dialog shows each link.
  - **Related Tasks** and **Related PCARs**.
- **Statuses:** Draft, QA Review, Manager Review, Correction Needed, Final Review, VP Approval and Released: what each means and who acts next. Uploading a new version of a Released document returns it to Draft. Releasing a document doesn't complete its tasks.
- **Keyboard:** Backspace goes to the parent folder.
- **Troubleshooting:** a folder or file isn't visible (no grant, or a Deny); **Upload** is disabled (no upload permission in this folder); submission is refused because the folder has no active Owner or Manager; the document already has an active workflow; the file is locked by someone else; a document is missing from search (it's in the Recycle Bin, or you have no Read access); an upload timed out (check Version History before retrying, to avoid a duplicate version); "This file is empty".
- **Show me:** **Upload**, the folder tree, the breadcrumb and Back button, **Copy link**, search, the status and tag filters, the column options, **Bulk Actions**, a row's menu and a folder's menu.

### 8.3 Document Preview (inside the Document Library)

Treat the open preview as its own set of sections.

- **Right now:** the document's status and stage, version, Doc ID, lock state (checked out by you, or by whom), any open linked task that blocks its workflow, and which actions this user has for this file. The preview hides or disables actions the user is denied.
- **How-tos:** **Edit Document** (unsaved edits are kept while you move around in the same browser tab), **Upload Updated File**, **Version History**, **Related Tasks**, **Metadata History** (legacy KnowledgeTree data; needs its own permission), **Re-index OCR** (needs **Re-index Document OCR**), **Copy file link**, **Print** (including custom page ranges), **Download**, and selecting a **Path** segment to jump to that folder.
- **Keyboard:** `+`, `-` and `0`, or Ctrl/Cmd + scroll, zoom the document; search finds text inside the document.
- **Troubleshooting:** a disabled action (its tooltip says why); "You do not have access to this file"; the preview is unavailable (download the original, or re-index if allowed).

### 8.4 Document Workflow (`/approvals`)

- **Right now:** which stage tabs this role sees (**QA Review**, **Manager Review**, **Final Release**, **VP Approval**), how many items each holds, the current tab, items blocked by an open linked task, VP items the user can only monitor, and whether the user can approve or reject.
- **Explain the stages:**
  - **QA Review:** the Doc ID found in the file is filled in automatically. QA keeps it, corrects it, or uses **Generate from System** (format `SWS-YYMM####`; needs **Resolve Document ID**), then accepts the document to Manager Review or requests a correction, which creates a correction task.
  - **Manager Review:** only the folder's Owner and designated Managers whose role includes Manager Review and Approve or Reject can act. They approve, reject with a correction task, or use **Reject — Fix It Myself** to upload the corrected file.
  - **Final Release:** release the document, route it to VP Approval, or reject it with a correction task.
  - **VP Approval:** the folder's assigned VPs approve and release, or request a correction. Full Access users can monitor this queue but can't decide; the review dialog says why.
  - A correction returns the document to the stage that asked for it, and the correction task closes automatically when that stage accepts the fix. The submitter's note appears in the review. People at each stage are notified in the app and by email, but only if they can access the document.
- **Troubleshooting:** **Review** is disabled because an open task is linked (the row names the task and its assignee); Accept stays disabled until the Doc ID is resolved; you can see an item but not decide (monitoring only, or you aren't the folder's Owner, Manager or VP); a document is missing from your queue (no access to its folder, or a Deny).
- **Show me:** the stage tabs, a row's **Review** button, the Doc ID panel and the decision buttons.

### 8.5 Tasks (Internal Use) (`/tasks`)

- **Right now:** counts by status, active filters (including audit stage: Preparation, Internal Audit, External Audit), the selected task, and what this user can do: create, manage all, reassign their own or all tasks, delete open tasks.
- **Explain:**
  - Each task has a Task No. such as `TASK-000001`.
  - **General Task** and **Review** can be completed without an attachment; **Correction**, **RCA**, **Audit Action** and **Other** need at least one. A completion comment is optional.
  - A task can link several files, folders, both, or neither. An unlinked task can name a direct manager, who is included in the 1-day, due-date and overdue reminders.
  - A group-assigned task is one shared task that any member can act on.
  - Automatic reminders follow the Task / PCAR Reminder Policy, and the create form previews who will be reminded at each stage.
  - Attachments can be viewed and downloaded but not deleted. Only open tasks can be deleted.
  - Opening a linked document needs real access to its folder.
- **Troubleshooting:** **Complete** is refused (this task type needs an attachment); a linked document won't open (no access); you can't reassign (your permission, or the new assignee lacks access to the linked files and folders); a task isn't visible (most roles see only their own assignments and tasks linked to folders they own or manage).
- **Show me:** **New Task**, the filters, **Complete**, attachments and reassign.

### 8.6 PCAR (Auditor Findings) (`/pcars`)

- **Right now:** counts by status, active filters (finding number or text, severity, clause or standard, owner, priority, status), the selected PCAR, and whether this user can create or verify PCARs.
- **Explain:**
  - The PCAR No., such as `PCAR-000001`, is the audit reference to use in searches and discussions.
  - A PCAR must link at least one released file, one folder, or both. PCARs are kept separate by standard and audit cycle.
  - The assignee must attach evidence before submitting for verification. Submitting sets the status to submitted; it doesn't close the finding. (VERIFY the button label and any other required fields.)
  - A verifier records **Effective**, which closes the PCAR, or **Ineffective**, which returns it and requires notes. Verifiers are notified when a PCAR is submitted, and the assignee or group when it's decided.
  - Automatic reminders follow the Task / PCAR Reminder Policy.
- **Troubleshooting:** submitting is blocked (no evidence attached); you can't verify (your role lacks the PCAR verification permission); a document can't be linked (only released documents can).
- **Show me:** **New PCAR**, the filters, evidence upload, the submit button and the verification controls.

### 8.7 Historical PCAR Archive (route: VERIFY)

- Imported legacy PCARs are read-only. Without **View All Historical PCARs**, users see only the records linked to them.
- Only records whose legacy status starts with "Open" can be promoted to the live register. Promotion creates one live RCA task for the linked user and never duplicates it. It needs **Import Historical PCARs** plus **Manage All Tasks / PCARs**.

### 8.8 Task / PCAR Reminder Policy (`/reminders/policy`)

- **Right now:** whether automatic reminders are on, which stages are enabled, and how many days before the due date the early stages run.
- **Explain:** the stages (on creation; two stages before the due date, 3 and 1 days by default; on the due date; when overdue); the recipients each stage can include (the assignee or group members, linked-folder owners, the direct manager for unlinked tasks, and individually chosen Quality and Full Access users); every change is recorded in the Audit Trail; only roles with the reminder-policy permission can edit it; these automatic reminders are separate from the Reminders page.

### 8.9 OCR Document Search (`/search`) and the top search bar

- **Right now:** the search text, and how many file-content matches and metadata matches were found.
- **Explain:** search covers the text inside files (OCR and extracted text) and their metadata (file name, Doc ID, owner, department, tags, description and status). Results show the Doc ID and full folder path; selecting a file name opens it. Only active documents the user can read appear, never Recycle Bin items. The suggestion list works with ↑, ↓, Enter and Esc.
- **Troubleshooting:** a document isn't found (it isn't indexed yet, since indexing runs automatically after upload; use **Re-index OCR** in the preview if allowed; it's in the Recycle Bin; or you have no Read access).

### 8.10 Send Announcement (route: VERIFY)

- A free-text announcement to all users or chosen people, by email, in the app or both. Sending needs the Send Announcements permission; everyone can read announcements on the Dashboard. Email delivery needs notifications on and email configured.

### 8.11 ISO workspaces (routes: VERIFY)

- **Right now:** the selected standard and cycle, which departments the user can see, and the number of open gaps.
- **Access:** **ISO 9001 Workspace** and **ISO 27001 Workspace** are separate page permissions, and ISO 9001 is further split into **Readiness Dashboard** and **Audit Plan & Register**.
- **Readiness:** coverage, evidence gaps, evidence, tasks, PCAR blockers and responsible contacts. Users see the departments of the DMS Groups they belong to (a Group named like a department folder under Corporate / QMS / Procedures); **View All ISO Department Readiness** shows every department.
- **Evidence:** collected by folder path from **Evidences** folders: for ISO 9001 under Corporate / QMS / Procedures, excluding OLD DMS and the IT ISO 27001 tree; for ISO 27001 only under IT / ISO 27001 / Evidences. Each evidence file links to exactly one required document. Cycles and responsible people are set in Admin Panel → Audit Programme.
- **Audit register:** cycle, standard, audit details, team and participants, and the audit plan and report. Changing an audit's stage to Planned, In Progress, Completed or Cancelled notifies the team and participants. Screens export to Excel, and each audit has an Audit Pack PDF.
- Leave out anything the notes list as not delivered: the checklist screen, the finding-to-PCAR action, stored PDF snapshots and the setup wizard.

### 8.12 Admin Panel pages

Each guide is shown only to users who can open that page.

- **Users:** the totals; search and the Access, Auth Type and Status filters cover all users, not just the current page; **Import CSV** (columns User Name, Email, Access); local accounts become Google-only at their first Google sign-in, except the System Admin account; reset password; manage groups; you can't deactivate or delete your own account; a permanent delete may need **Transfer & Delete** first, and some history can still block it (VERIFY which).
- **Roles:** page-access roles and their capabilities; only Full Access can view or change them; roles can be renamed; built-in roles can't be deleted.
- **Groups:** members and sub-groups (circular nesting is refused); **Automatically include all users** also gives everyone whatever is shared with that group; **Import CSV**.
- **Settings (Platform Settings):** General (including the time zone that schedules use, and the Support Email the guide shows), Login Page, Header and Security. Session timeout and strong passwords are enforced; multiple sessions and password expiry are saved but not enforced, so say so.
- **Notifications:** the sending method (Gmail App Password or Google Workspace SMTP Relay), the test email, and the **Email and In-App Notifications** switch. Turning it off needs typing `Off` and stops all new notifications, reminders included.
- **Company Data:** the Department, Category and Tags lists used by the upload and edit forms; import and export.
- **Audit Trail:** the permanent record; the action filter searches all records, not just the current page; CSV export; notification records (sent, not sent with a reason, reminder not delivered).
- **Database:** Backup & Restore (database data only; files aren't included); Synology Recovery Backup and its schedule (a full archive including files; uses the platform time zone; separate numbers of Synology and Ubuntu copies to keep; **Run Backup Now** is queued and its status updates on screen); Clear Data (typing `DELETE`, or `DELETE ALL` for everything; users and roles are never cleared; Tasks, PCARs and the Historical PCAR Archive are cleared separately); System Controls (Maintenance Mode lets only Full Access sign in; the Scheduled Maintenance Notice appears 72 hours before the start; Force sign-out of all users); Recycle Bin (restoring brings back a whole deletion batch; permanent delete needs typing `DELETE`; referenced items are protected; Linked evidence view); Document Metadata Export (CSV); OCR index status and re-indexing.
- **API Keys:** the AI providers (a primary and an optional fallback; saved keys are never shown again) and the AI Assistant Prompts (each can be reset to its default).
- **Audit Programme:** creating a cycle (standard and Evidence ID year), choosing its process folders, and mapping responsible people (only active owners, managers or members with permission on those folders or their department folder can be chosen). Planned and active cycles can be edited; past cycles are read-only.

### 8.13 Parts shared by every page

Cover these once and link to them from every guide:

- The notifications bell: the unread count, **Mark all read**, and selecting a notice to open its item.
- The **AI Assistant** at the bottom right: it answers only from what the user can access, lists its sources, and stays on the same document until the user names another one or asks to change the source.
- The access-denied page: what it means and who to contact.
- The scheduled-maintenance banner.
- Dark mode and the collapsible sidebar.

## 9. Accessibility, performance and security

**Accessibility (WCAG 2.2 AA)**

- Keep proper dialog behavior: labelled by its title, focus kept inside while open, **Esc** closes it, and focus returns to what opened it.
- Mark the left list as `nav` with `aria-label="On this page"`, and the current section with `aria-current="true"`.
- The highlight ring has at least 3:1 contrast with its surroundings (1.4.11). The callout never covers the target. Everything works by keyboard. Nothing pulses or scrolls smoothly when the user prefers reduced motion. Highlights are announced through a polite live region (4.1.3).
- It works at 200% zoom, in dark mode and on small screens.

**Performance:** load guide content and the highlight component only when the guide opens. Pages carry only the snapshot and the `data-guide-target` attributes.

**Security and privacy (ISO 27001):**

- The guide reads only state the page already has: no new endpoints for page data and no extra data. The only possible API change is exposing the support email (4.3).
- What the guide shows follows the page's own permission checks; server-side checks don't change.
- Don't log, store or send guide state. If usage analytics exist, record only event names (guide opened, section viewed, Show me used), never content or search text.

## 10. Tests and acceptance criteria

Before you report, run `npm.cmd run type-check --prefix web`, `npm.cmd run test --prefix web -- --silent` and `npm.cmd run build --prefix web`, plus `dotnet test api.Tests/DMS.Api.Tests.csproj --no-restore` if you changed the API.

**Unit tests (Vitest)**

- Each guide's content with state and permission fixtures: loading, error, empty (none yet, and filtered), each status, and each role that changes the wording.
- `openTo` picks the right section in each case.
- Coverage: every route in `App.tsx` has a guide, or an explicit opt-out with a comment.
- Targets: every target ID used in guide content is rendered by a component, and each `data-guide-target` value is unique.
- Banned phrases: fail if guide text contains hedges such as "may be available", "can include", "when available to", "depending on your access" or "if available to your account".
- Show me: the target is highlighted, focus moves to the callout, and **Esc** returns to the guide at the same section with focus on the **Show me** button.

**Manual checklist for me, after I deploy:** the Reminders guide as two roles (with and without Delete Reminders); a search that matches nothing, then **Clear search**; **Show me** on **New Reminder**; the guide in dark mode and on a phone.

**Acceptance criteria**

1. Every page in the inventory has a guide that follows sections 5 and 6.
2. The Reminders guide matches section 7, with every VERIFY resolved or removed.
3. Every UI label in the guides matches the screen.
4. Each role gets direct, correct answers, and no hedging phrases remain.
5. Every **Show me** works, or is hidden or explained when its target isn't available.
6. The guide fetches no page data and logs nothing about page state.

## 11. Order of work and final report

1. Step 0 plan (section 2). Wait for my approval.
2. The shared parts: definitions, live state, role answers, Right now, opening logic, Show me and layout.
3. The Reminders guide (section 7). Then stop so I can review it before you do the other pages.
4. Dashboard, Document Library with Document Preview, Document Workflow, Tasks, PCAR and Search, then the remaining pages.
5. Tests (section 10) and the docs (section 12).

When you finish, reply with: the pages covered; every fact in this file you corrected; open questions; every change to page components beyond those listed in section 3; and which containers I need to rebuild on Ubuntu (`web` alone for a web-only change).

## 12. Keep the guide current

- Add `docs/page-guide.md` for developers: how to add a guide for a new page, add targets and write role variants, the writing standards (section 5), and how the tests enforce coverage.
- If the repo has a pull request template, add a checkbox: "Updated the Page Guide for any UI or behavior change."
- Add an entry for this work to the development notes in `CLAUDE.md`, in the style of the existing entries.

## Optional extras (propose them in the plan; build only if I approve)

- **All guides:** a link in the guide footer to a list of guides for the pages this user can open, with search across them.
- **What's new:** a line at the top of a guide for features added in the last 30 days.
- **Walk me through:** chain a how-to's **Show me** steps into a short tour.
- **AI Assistant help:** let the AI Assistant answer "how do I…" questions from the guide content, limited to guides for pages the user can open.
- **Was this helpful?** per section, if the app already has somewhere to store feedback.
