# Data loads that can look empty

Read-only code review for the Reminders guide checkpoint. These are not fixes. A toast can briefly report a failure even where the list subsequently looks empty. This list records observed paths, not proof that all other failures are distinguishable.

| Page or shared screen | Failed load that can resemble empty data |
| --- | --- |
| Reminders | The API turns a reminder database exception into a successful empty list. A client request failure shows a toast and the list stays empty on first load. The recipient picker also starts empty if users fail to load. |
| Dashboard | The ISO Surveillance Journey clears its cycle, events and audit records on a load failure without an error. |
| Document Library and document preview | Evidence cycle and requirement loads clear their lists on error; a requirements failure can therefore look like no required evidence documents. Users, category/tag/department options, shortcuts, and preview evidence cycles can also appear empty after a failed load. The document-related Tasks API returns an empty list when its underlying query fails. |
| Tasks and PCAR | User/group assignment lists can remain empty after a failed load. Audit cycles, audit records, focused attachments and linked items are cleared on failure. |
| Document Workflow | User and group data used by the page can remain empty when those supporting loads fail. The main approval queues have separate error states. |
| Historical PCAR Archive | An initial archive load failure produces a toast while the records list remains empty. |
| Search | Failed content or metadata search clears results and shows a toast; after the toast disappears the result area can look empty. |
| Send Announcement | An initial list failure shows a toast but leaves the initially empty announcements list. Recipient loading can fail silently. |
| Task / PCAR Reminder Policy | A failed combined policy/users load produces a toast; selectable users remain empty on an initial failure. |
| Audit Register | A failed initial combined load produces a toast while audit, cycle, user and document lists remain empty. |
| Audit Programme / ISO workspace audit plan | Cycle or stage load errors use a toast; failed stage data is cleared. Loading the selectable users can fail silently. The administrative cycle manager also leaves its initial cycle list empty after a load error. |
| Admin Groups | Member and subgroup load failures show a toast then clear their lists. |
| Admin Company Data | An initial department, category or tag load failure shows a toast while the relevant list remains empty. |
| Admin Notifications | An initial combined configuration/user load failure shows a toast while the user list remains empty. |
| Admin Settings | The active document locks list is cleared if its request fails. |
| Shared notifications bell | A failed notification load clears the notification list. |
| Shared tag selector | A failed suggestions load clears its options. |

Dashboard and other pages also contain fallback arrays with separate error indicators; an empty internal array alone does not establish that their visible error is hidden. Further dialog-specific review is required before treating this as an exhaustive application-wide inventory.
