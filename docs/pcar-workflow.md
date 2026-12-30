# Live P-CAR workflow

This procedure describes the updated DMS implementation validated on the test copy. Production rollout and production legacy findings are pending.

## Statuses

| Stored status | Register filter | Meaning on the finding |
|---|---|---|
| `open` | Open | “Not yet submitted” on a new finding. “Sent back for revision” after an ineffective verification. |
| `submitted` | Submitted for approval | Submitted and awaiting independent verification. |
| `completed` | Completed | “Approved and closed.” The web client maps the database value to `done` for display. |
| `cancelled` | Cancelled | The finding shows its cancellation reason. |
| `in_progress` | In Progress | Legacy state for individual review by Quality. The new workflow has no transition into this state. |

The register also recognizes older closed records stored as `done`. The status cell displays the client status, while the filter and finding detail use the labels above. See [status filters](../web/src/components/pages/Tasks.tsx#L1703), [detail labels](../web/src/components/pages/Tasks.tsx#L1576), [register cell](../web/src/components/pages/Tasks.tsx#L1863), and [client mapping](../web/src/utils/api.ts#L1175).

## Steps and transitions

| Step and screen action | From → To | Who can act and what they do |
|---|---|---|
| 1. In **PCAR / Auditor Findings**, choose **Raise PCAR** | New → open | A user with `CanCreatePcars` identifies the finding, source, owner and due date. Audit and management review need a source record and a released file or folder. For another source with no link, select the responsible Department. [Raise form](../web/src/components/pages/Tasks.tsx#L1009) · [API](../api/Controllers/TasksController.cs#L692) |
| 2. Open the finding, document the response and add evidence | open → open | The assigned user, assigned group member, applicable folder or department owner or manager, or a user with `CanManageAllTasks` prepares the response. A legacy approval-linked open finding also offers **Save Documentation** for the original documentation fields. [Task authority](../api/Services/TaskService.cs#L151) · [Finding detail](../web/src/components/pages/Tasks.tsx#L1494) |
| 3. Choose **Submit evidence for verification** | open → submitted | The authorized responder supplies all submission fields below and attaches at least one evidence item. The system records who submitted and when, and locks evidence uploads and deletions. [Submission](../api/Services/TaskService.cs#L625) · [Attachment controls](../api/Controllers/TasksController.cs#L1262) |
| 4a. In **Quality / Auditor Verification**, choose **Return with notes** | submitted → open | An independent user with `CanVerifyPcars` selects **Ineffective** and records revision notes. The assignee can revise the response and evidence and repeat step 3. [Verification](../api/Controllers/TasksController.cs#L797) · [Buttons](../web/src/components/pages/Tasks.tsx#L1653) |
| 4b. Choose **Approve and close** | submitted → completed | An independent verifier selects **Effective**. The API rechecks evidence, records the reviewer and closure time, and keeps evidence locked. Review notes are optional for approval. [Verification](../api/Controllers/TasksController.cs#L797) |
| Cancel in the register | open, submitted or legacy in_progress → cancelled | A user with `CanCancelPcars` enters a reason. The record, evidence and history are retained. [Cancellation](../api/Controllers/TasksController.cs#L975) |
| **Delete permanently** in the register | open → removed | Full Access only. Requires a reason and a finding that has never been submitted. A returned finding is ineligible even though it is open. The audit entry and database deletion commit together. [Deletion](../api/Controllers/TasksController.cs#L996) |

Independent verification excludes the current individual assignee, every member of the current assigned group and the recorded evidence submitter. A missing submitter or missing evidence prevents verification. Separate analysis approval, reopening a completed or cancelled P-CAR, a separate CAR/PAR selector, and source-specific verification paths were **not found**. All sources use the same response and verification actions. [Verification conditions](../api/Controllers/TasksController.cs#L797) · [Source values](../api/Services/PcarComplianceRules.cs#L15)

```mermaid
flowchart LR
    New([New]) -->|Raise · permitted creator| Open[open]
    Open -->|Submit evidence · authorized responder| Submitted[submitted]
    Submitted -->|Return with notes · independent verifier| Open
    Submitted -->|Approve effective response · independent verifier| Completed[completed]
    Open -->|Cancel with reason · cancellation permission| Cancelled[cancelled]
    Submitted -->|Cancel with reason · cancellation permission| Cancelled
    Legacy[in_progress · legacy] -->|Cancel with reason · cancellation permission| Cancelled
    Open -->|Delete with reason if never submitted · Full Access| Removed([Removed])
```

## Fields

| Stage | Form field or recorded value | Requirement |
|---|---|---|
| Raise | Title, Finding Severity, Due Date, assignee | Required in the form. Select Observation, Minor NCR or Major NCR. Assign exactly one user or group. |
| Raise | Source, Source reference | Source is required. Reference is optional. Choices are audit, management review, customer complaint, supplier / outsourced production, nonconforming output, KPI, risk and other. |
| Raise | Audit record, linked files or folders, Department | For audit and management review, select the source record and link at least one released file or folder. Other sources can omit both. Department is required whenever there is no file or folder link. |
| Raise | Description, tags, priority, clause / standard reference, auditor notes, ISO standard and cycle | Supporting information. The selected audit record supplies its standard, cycle, audit date and reference. Other sources can be associated with an ISO standard and cycle. |
| Respond | Root Cause Analysis, Immediate correction and consequences, Corrective / preventive action | All required. Root cause must contain at least 20 characters after trimming. The action retains the existing database column. |
| Respond | Similar nonconformities elsewhere | Yes or No required. If Yes, enter where. |
| Respond | Risk and Opportunity Register update | Updated or Not needed required. If Updated, enter a register reference. |
| Respond | QMS change needed | Yes or No required. If Yes, enter the linked document or change-request reference. |
| Respond | Target closure date, evidence | Date and at least one attachment required at submission. Target closure date updates the finding’s due date. Separate response and implementation due dates were **not found**. |
| Verify | Corrective-action effectiveness, Review notes, closure date | Effectiveness is required. Notes are required on return. The system records the verifier and timestamps, including the closure date on approval. |

See the [raise form](../web/src/components/pages/Tasks.tsx#L2083), [submission form](../web/src/components/pages/Tasks.tsx#L1547), [response validation](../api/Services/PcarComplianceRules.cs#L7), [submission persistence](../api/Services/TaskService.cs#L625), and [verification](../api/Controllers/TasksController.cs#L797).

## Register, assignment and document approval

- **Register.** The Submitted card counts findings awaiting verification. Filter by status, source, priority, finding severity, clause, owner or search text. **Export Excel** and **Export PDF** apply the current filters and access scope across pages. Both include PCAR No., title, severity, source, audit record, clause, owner, raised date, due date, status, submitted date, verifier, effectiveness result, closed date and overdue. The **Historical PCAR Archive** has its own register and permissions. [Register](../web/src/components/pages/Tasks.tsx#L1235) · [Filters](../api/Services/TaskService.cs#L396) · [Export](../api/Controllers/TasksController.cs#L1054) · [Archive](../api/Controllers/HistoricalPcarsController.cs#L12)
- **Due-date changes and reassignment.** An authorized user can edit the due date or change the person or group using the register. These actions preserve the current status. Assignment checks use the explicit department for an unlinked finding. A former assignee, including a former group member who loses assignment, receives an in-app reassignment notice when notifications are enabled. New assignees follow the configured assignment policy. [Register editing](../web/src/components/pages/Tasks.tsx#L1173) · [Update authority and notifications](../api/Controllers/TasksController.cs#L858)
- **Department and related items.** Department supplies scope for unlinked findings in access checks, reminders and readiness. Related PCARs on a document or folder lists findings actually linked to that item. The Dashboard excludes cancelled findings from active and overdue counts. [Scope](../api/Services/TaskService.cs#L151) · [Related queries](../api/Services/TaskService.cs#L833) · [Dashboard](../web/src/components/pages/Dashboard.tsx#L202) · [Department readiness](../web/src/utils/isoDepartmentReadiness.ts#L159)
- **Document approval.** Upload the revised linked file from the open finding. In Approvals, Quality can see the blocking PCAR number and choose **Accept linked PCAR revision** for that exact pending revision at QA review or final release. Quality still takes the normal stage decision. Accepting the revision leaves the finding open for effectiveness verification. [Version link](../api/Controllers/DocumentsController.cs#L1280) · [Quality acceptance](../api/Controllers/ApprovalsController.cs#L145) · [Approval screen](../web/src/components/custom/ApprovalDetailView.tsx#L343)
- **Audit trail.** The system records the actor, timestamp and changed fields with old and new values for ordinary edits, assignments, due dates, response submission, verification and cancellation. Permanent deletion retains its reason in the audit trail. Generic task APIs reject changes to or from the P-CAR type and generic P-CAR status edits. [Field differences](../api/Services/TaskService.cs#L27) · [Actor and timestamp](../api/Services/AuditService.cs#L94) · [Workflow guards](../api/Services/TaskService.cs#L497)

## Permissions and notifications

| Permission or action | Built-in defaults |
|---|---|
| Raise and independently verify P-CARs | Auditor, Quality and Full Access |
| Cancel P-CARs | Quality and Full Access, controlled by the separate configurable `CanCancelPcars` flag |
| Permanently delete eligible P-CARs | Full Access only |
| Administer Task/PCAR reminder policy | Quality and Full Access |
| Accept a linked revision | Quality with approval permission, access to that stage and access to the document |

See [role defaults](../infra/db/init/113_audit_task_role_defaults.sql#L7), [cancel permission](../infra/db/init/151_pcar_workflow_controls.sql#L16), and [revision acceptance](../api/Controllers/ApprovalsController.cs#L145).

| Default timing | P-CAR recipients |
|---|---|
| Creation | Assignee or assigned group members |
| 3 days before due | Assignee or assigned group members |
| 1 day before due | Assignee or group members and applicable folder owners, including the explicit department owner |
| Due date, then overdue | Same recipients plus the active Quality and Full Access users individually selected in policy |
| Still overdue | Repeat the overdue stage every 7 days by default. The policy permits 1–365 days. Completed and cancelled findings leave the schedule. |

The job scans hourly using the configured business timezone for the due date. Overdue is a date condition and does not change the finding’s status. Notification delivery follows the enabled stages, global settings and mail configuration. Evidence submission emails eligible independent verifiers, including Auditor-role verifiers. Verification return and closure notify the assignee or group. A dedicated cancellation email was **not found**. [Schedule and recipients](../api/Services/TaskNotificationPolicyService.cs#L34) · [Timing and claims](../api/Services/TaskEscalationService.cs#L10) · [Hourly job](../api/Services/BackgroundJobService.cs#L61) · [Verifier and assignee notices](../api/Services/NotificationService.cs#L247)
