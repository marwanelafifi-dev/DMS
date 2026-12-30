# Change Requests and live deployment

## Using the register

Open **Change Requests** in the sidebar. **Draft change request** assigns a sequential number such as CR-0001. Select a Company Data department, one active owner and a title. The signed-in author remains the requester when a department head submits the draft.

Every department can use DMS. Selecting IT (or Information Technology), or checking **Product or design change** in any department, displays the following notice and requires an external reference before saving.

> IT infrastructure changes are recorded in SolarWinds Service Desk and product or design changes in Arena PLM. Raise a DMS change request only when the change also affects other departments, the QMS, the organization or the objectives.

Software Development and MOEMS Design can log ordinary process, organizational and resource changes without selecting the product/design box. The external reference is text. The DMS does not create records in either external system.

Choose one of the eight categories and one of the eight sources specified in the CR form. Optional links identify a controlled document, audit or management review record, and P-CARs. When **QMS change needed** is Yes in an open P-CAR response, an authorized responder can select or create a linked CR, or retain a document/change reference entered as text. Creating from the P-CAR copies its title, selects the P-CAR source and links the finding. A selected CR number supplies the response reference. Save or submit the rest of the P-CAR response normally.

### Plan and decisions

| Stage | Responsible person and action |
|---|---|
| Draft | The requester, owner or authorized owning-department head completes the plan. Record the purpose and expected benefit, description, impacts on processes, departments, documents, systems, customers and suppliers, consequences and risks, Risk and Opportunity Register reference, QMS integrity updates, resources and information, responsibilities and authorities, communication and training, and implementation plan. Set the implementation target, effectiveness criteria and review date, and propose Minor or Major. Use an explicit answer for unaffected areas. |
| Submitted | A mapped owning-department head submits to Quality. Quality can return the plan to the requester with notes or confirm its classification and request approval. The register shows the pending decision separately from the submitted status. |
| Returned | The requester or authorized editor revises the plan. The owning-department head resubmits it. Earlier reviews and revisions remain in history. |
| Minor decision | An independent head of the owning department approves or rejects with a reason. If the requester is the only head, Full Access must map another eligible head. |
| Major decision | Quality selects an independent head for each affected department. If there are no other affected departments, select a head of the owning department. After every selected department review, Top Management approves or rejects with a reason. The requester cannot provide an approval or affected-head endorsement. |
| Approved | The owner attaches implementation evidence and chooses **Mark implemented**. Saving an edited approved plan creates a revision. A minor revision returns to its department head. A major revision returns to Quality, affected-head reviews and Top Management. Previous evidence remains associated with its revision. |
| Implemented | On or after the review date the owner records actual results against the approved criteria. Status remains implemented and the pending decision becomes Quality confirmation. |
| Closed or further action | Quality records its confirmation and closes an effective change. For further action, Quality links a newly created follow-up CR or a P-CAR and records the decision. |
| Cancelled or rejected | Cancellation from an active status and rejection require reasons. Records and evidence remain available to authorized viewers. Full Access can permanently delete a never-submitted draft with an audited reason. A CR serving as a recorded follow-up must remain available. |

The register has status, department, category, source, classification, owner and overdue filters. The six cards are Draft, Submitted, Approved, Implemented, Overdue and Closed. **Export Excel** and **Export PDF** use the current filters across all matching pages. **My open CRs** on the Dashboard selects active requests the user requested or owns.

### Permissions and scope

| Capability | Default |
|---|---|
| Draft | Existing DMS roles with application access, except the dedicated Top Management role. |
| Raise and approve minor | Eligible roles receive the action flags. Actual authority requires a **Company Data → Change Request department heads** mapping for that department. Mapped heads see CRs owned by or affecting their departments. |
| Major approval | **Top Management**. If newly created by the migration, its only enabled permission is **CanApproveMajorChanges**. Major CRs are visible across departments. Full Access assigns people to this role. |
| Quality review, classification and closure | **Quality**. Quality and Full Access see all CRs and can cancel. Full Access administers roles and head mappings. An administrator needs the appropriate business authority to make an approval decision. |
| Other users | Access to their own requested or owned CRs and decisions assigned to them. Register, detail, evidence downloads and exports apply the same record scope. |

**Task / PCAR Reminder Policy** now includes a **Change Request reminder policy** form. Implementation and effectiveness have independent enable switches, lead times and on-date switches. Defaults are 3 days before, 1 day before and on the date. The hourly scan uses the DMS business timezone. Overdue reminders go to the owner and Quality, repeating every 7 days by default, configurable from 1 to 365. Recording the owner evaluation stops the effectiveness reminders and notifies Quality. Workflow events produce in-app notices and queue email for delivery through the configured DMS mail service. The mail worker runs every minute.

## Manual live deployment

These commands are for the operator on the live Compose host. Use the existing project directory and the same Compose project/options used by the running deployment. They assume the database is at migration 150 or later. Determine which scripts have already been applied from the deployment record. Run each outstanding migration once, in the order below. Reapplying role-seeding scripts can overwrite customized grants.

1. **Identify the release and build it.** From the DMS repository on the host, verify that the working tree and project are the expected ones. Fast-forward to the approved release and compare the displayed commit with the handoff. Build first so that a build failure does not interrupt the running services.

   ```sh
   git status --short --branch
   git switch main
   git pull --ff-only origin main
   git rev-parse HEAD
   docker compose ps
   docker compose build api web
   ```

2. **Stop the application writers and apply SQL.** Keep PostgreSQL, object storage and their volumes running. The ordered list covers the P-CAR changes as well as the CR changes. Remove already-applied filenames from the loop. `ON_ERROR_STOP` and the shell error check stop execution at the first failed migration.

   ```sh
   docker compose stop web api
   for migration in \
     infra/db/init/151_pcar_workflow_controls.sql \
     infra/db/init/152_pcar_overdue_recurrence.sql \
     infra/db/init/153_pcar_document_version_links.sql \
     infra/db/init/154_change_request_register.sql \
     infra/db/init/155_change_request_reviews_and_evidence.sql \
     infra/db/init/156_change_request_permissions_and_reminders.sql
   do
     docker compose exec -T postgres sh -c \
       'exec psql -X -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB"' \
       < "$migration" || exit 1
   done
   ```

3. **Start the updated API and UI.** Confirm both containers are running, open the DMS in the browser and sign in.

   ```sh
   docker compose up -d --no-deps --no-build api web
   docker compose ps api web postgres
   ```

4. **Run the read-only legacy report.** Give the output to Quality. It lists legacy submitted findings missing evidence or submitter history and legacy `in_progress` findings. Review individually.

   ```sh
   docker compose exec -T postgres sh -c \
     'exec psql -X -v ON_ERROR_STOP=1 -P pager=off -U "$POSTGRES_USER" -d "$POSTGRES_DB"' \
     < scripts/report-legacy-pcars.sql
   ```

5. **Set real responsibility assignments.** In Company Data, map the heads of the owning and affected departments. In Roles and Users, check the Quality permissions and assign actual major approvers to Top Management. Verify the two reminder schedules and the existing mail configuration in the DMS interface.

6. **Smoke-test one P-CAR and one change request together.** Use identifiable, authorized records and intended recipients.
   - Raise a customer-complaint P-CAR with a department and owner. Open the response, choose **QMS change needed → Yes → Create linked CR**, and save a Customer Support process-change draft. Confirm both record links and the CR number in the response.
   - Finish the P-CAR response, attach evidence and submit. Confirm an independent verifier receives the submission email and can open the correct finding. Check the evidence lock and have the verifier record the appropriate decision.
   - Complete the linked CR plan as Minor. Set realistic target and review dates. Have its mapped head submit, Quality route, and an independent department head approve with a reason. Confirm the Quality and approver notices in the bell and mailbox. Open the CR from an email link.
   - Have the owner attach implementation evidence and mark implemented. On the review date, have the owner record the results and Quality confirm the outcome. Verify the History, register status, Dashboard tile and filtered Excel/PDF exports. A real effectiveness decision must be based on the recorded results.

## Test-copy validation

`scripts/test-change-validation.mjs` exercises both workflow paths through the local API. `scripts/test-change-browser.mjs` checks the built register, detail and form in headless Chromium. `scripts/ChangeDeliveryValidation` runs the deadline scan and captures generated mail as local message files on the disposable test database. It exercises recipient selection, duplicate suppression, weekly repeat and owner-evaluation cutoff. Captured mail establishes message generation and routing. The live smoke test above checks the actual SMTP service and mailbox delivery.


## Changed files

### P-CAR release (38 files)

```text
api.Tests/PcarComplianceRulesTests.cs
api/Controllers/ApprovalsController.cs
api/Controllers/AuditRecordsController.cs
api/Controllers/DocumentsController.cs
api/Controllers/PageAccessRolesController.cs
api/Controllers/TasksController.cs
api/Models/DmsDocumentVersion.cs
api/Models/DmsPageAccessRole.cs
api/Models/DmsTask.cs
api/Services/NotificationService.cs
api/Services/PcarComplianceRules.cs
api/Services/PcarRegisterExport.cs
api/Services/TaskEscalationService.cs
api/Services/TaskNotificationPolicyService.cs
api/Services/TaskService.cs
docs/pcar-workflow.md
infra/db/init/151_pcar_workflow_controls.sql
infra/db/init/152_pcar_overdue_recurrence.sql
infra/db/init/153_pcar_document_version_links.sql
scripts/report-legacy-pcars.sql
scripts/test-pcar-validation.mjs
web/src/components/custom/ApprovalDetailView.tsx
web/src/components/custom/NotificationConfig.tsx
web/src/components/custom/RolePermissions.tsx
web/src/components/custom/TaskAttachmentsModal.tsx
web/src/components/custom/UploadNewVersionModal.tsx
web/src/components/pages/Approvals.tsx
web/src/components/pages/Dashboard.tsx
web/src/components/pages/DepartmentReadinessPanel.tsx
web/src/components/pages/IsoReadiness.tsx
web/src/components/pages/TaskReminderPolicy.tsx
web/src/components/pages/Tasks.test.tsx
web/src/components/pages/Tasks.tsx
web/src/hooks/usePageAccess.ts
web/src/types/index.ts
web/src/utils/api.ts
web/src/utils/isoDepartmentReadiness.test.ts
web/src/utils/isoDepartmentReadiness.ts
```

### Change Request release (45 files)

```text
api.Tests/ChangeWorkflowTests.cs
api/Controllers/ChangeRequestsController.cs
api/Controllers/DropdownListsController.cs
api/Controllers/NotificationsController.cs
api/Controllers/PageAccessRolesController.cs
api/Data/DmsContext.cs
api/Models/DmsChangeRequest.cs
api/Models/DmsNotification.cs
api/Models/DmsPageAccessRole.cs
api/Services/AuditService.cs
api/Services/BackgroundJobService.cs
api/Services/ChangeNotices.cs
api/Services/ChangeRequestService.cs
api/Services/ChangeWorkflow.cs
api/Services/EmailService.cs
api/Services/PcarRegisterExport.cs
docs/change-requests.md
infra/db/init/154_change_request_register.sql
infra/db/init/155_change_request_reviews_and_evidence.sql
infra/db/init/156_change_request_permissions_and_reminders.sql
scripts/ChangeDeliveryValidation/ChangeDeliveryValidation.csproj
scripts/ChangeDeliveryValidation/Program.cs
scripts/test-change-browser.mjs
scripts/test-change-validation.mjs
scripts/test-pcar-validation.mjs
scripts/validation-dms.mjs
web/src/App.tsx
web/src/components/changes/ChangeConnections.tsx
web/src/components/changes/ChangeDetail.tsx
web/src/components/changes/ChangePlanForm.tsx
web/src/components/changes/ChangeRequests.test.tsx
web/src/components/changes/changeModel.ts
web/src/components/changes/changes.css
web/src/components/custom/CompanyData.tsx
web/src/components/custom/NotificationsBell.tsx
web/src/components/custom/RolePermissions.tsx
web/src/components/layout/Sidebar.tsx
web/src/components/page-guide/guideRegistry.ts
web/src/components/page-guide/guideRoutes.ts
web/src/components/pages/ChangeRequests.tsx
web/src/components/pages/Dashboard.tsx
web/src/components/pages/TaskReminderPolicy.tsx
web/src/components/pages/Tasks.tsx
web/src/hooks/usePageAccess.ts
web/src/utils/api.ts
```
