namespace DMS.Api.Models;

// A user's global role (dms_users.role) is purely about which pages/features
// of the app they can see — Dashboard, Document Library, Approvals (C-Doc
// Workflow), PCAR/Corrective Action, Admin Panel, Reminders. It has nothing
// to do with file/folder actions (upload/delete/rename/download/...), which
// are governed entirely by per-folder grants (DmsFolderPermission) and File/
// Folder Permission overrides (DmsAccessOverride). BypassFolderPermissions is
// the one exception: a "super admin" style flag letting a role's holders see
// every folder's contents even without an explicit per-folder grant.
public class DmsPageAccessRole
{
    public string Role { get; set; } = string.Empty;
    public bool CanViewDashboard { get; set; }
    public bool CanViewDocumentLibrary { get; set; }
    public bool CanViewReminders { get; set; }
    public bool CanViewApprovals { get; set; }
    public bool CanViewPcar { get; set; }
    // ISO workspaces are independent operational areas. Keeping them separate
    // from Dashboard/PCAR access lets an administrator grant a Quality role
    // the ISO 9001 or ISO 27001 journey without exposing unrelated registers.
    public bool CanViewIso9001Workspace { get; set; }
    // Readiness can be shared broadly with process owners. Audit planning and
    // journey records are a narrower Quality capability.
    public bool CanViewIso9001AuditPlan { get; set; }
    public bool CanViewIso27001Workspace { get; set; }
    // Lets Quality/Auditor-style roles oversee every department in ISO
    // readiness. Without it, readiness is limited to Procedure department
    // folders whose names match one of the user's DMS Groups.
    public bool CanViewAllIsoReadiness { get; set; }
    // Internal operational tasks are intentionally separate from auditor PCAR
    // findings, so roles can be granted either register independently.
    public bool CanViewTasks { get; set; }
    // View-only access to the complete Tasks and PCAR registers. This is kept
    // independent from CanManageAllTasks so Quality and Auditor can oversee
    // all work without gaining edit, delete, completion, or reassignment
    // authority over other people's tasks.
    public bool CanViewAllTasks { get; set; }
    public bool CanViewAdminPanel { get; set; }
    public bool BypassFolderPermissions { get; set; }
    // Weaker, tiered versions of BypassFolderPermissions — automatic
    // visibility (and, for the write variant, upload/edit rights) on every
    // folder with no per-folder grant needed, but capped well short of Admin
    // (no delete, no permission management). A per-folder grant or an
    // explicit Deny override still takes precedence, same as
    // BypassFolderPermissions. Mutually exclusive in practice (the stronger
    // one wins if both are somehow set) — see BaseController.GetEffectiveRoleAsync.
    public bool CanReadAllFolders { get; set; }
    public bool CanReadWriteAllFolders { get; set; }
    // Blanket, role-wide flags — every user assigned this role can Edit
    // document metadata / manage File and Folder Permissions everywhere,
    // without needing a per-folder Access Override grant.
    public bool CanEditFiles { get; set; }
    public bool CanManageFolderPermissions { get; set; }
    public bool CanManageFilePermissions { get; set; }
    // Blanket ability to edit, complete, or delete ANY task/PCAR — without it,
    // a user can still open and work on tasks assigned to them, but the
    // management action icons (edit/complete/delete) on the register table
    // stay hidden and the API rejects the underlying requests.
    public bool CanManageAllTasks { get; set; }
    // Destructive removal is intentionally narrower than task management:
    // only specifically authorized Quality / Full Access roles receive it.
    public bool CanDeleteTasks { get; set; }
    // Governs only the automatic Task/PCAR reminder schedule. It deliberately
    // does not grant broader Admin Panel or email-delivery administration.
    public bool CanManageTaskReminderPolicy { get; set; }
    // Historical PCAR archive permissions are deliberately separate from live
    // task administration. Viewing all archive records and importing them are
    // sensitive compliance capabilities, opt-in per role.
    public bool CanViewHistoricalPcars { get; set; }
    public bool CanViewAllHistoricalPcars { get; set; }
    public bool CanImportHistoricalPcars { get; set; }
    // Library shortcuts are aliases, while protected links may be copied or
    // sent through DMS email. Both are explicit global capabilities so they
    // can be granted independently of ordinary folder write/read access.
    public bool CanCreateShortcuts { get; set; }
    public bool CanShareDocumentLinks { get; set; }
    // Independent from CanManageAllTasks — lets a role see the "New PCAR"
    // button and assign a task to anyone, without also granting the ability
    // to edit/complete/delete tasks that already belong to other people.
    public bool CanCreateTasks { get; set; }
    // Separate from normal task creation: permits raising an auditor PCAR
    // against a released file (the released-file rule is still enforced).
    public bool CanCreatePcars { get; set; }
    // Independent compliance decision: a role may raise a finding without
    // being able to verify/close it.
    public bool CanVerifyPcars { get; set; }
    public bool CanCreateChangeRequests { get; set; }
    public bool CanRaiseChangeRequests { get; set; }
    public bool CanReviewChangeRequests { get; set; }
    public bool CanApproveMinorChanges { get; set; }
    public bool CanApproveMajorChanges { get; set; }
    public bool CanCloseChangeRequests { get; set; }
    public bool CanViewAllChangeRequests { get; set; }
    public bool CanCancelChangeRequests { get; set; }
    public bool CanCancelPcars { get; set; }
    // Independent from CanManageAllTasks — lets a role change an existing
    // task's Assignee (user or group) on ANY task, own or not, without also
    // granting edit/complete/delete over tasks that already belong to other
    // people.
    public bool CanReassignTasks { get; set; }
    // Narrower sibling of CanReassignTasks — lets a role reassign only tasks
    // it already owns (is the assignee or manager of) to someone else, with
    // no visibility or action on other people's tasks at all.
    public bool CanReassignMyTasks { get; set; }
    // Scopes CanViewApprovals down to specific C-Doc Workflow stage tabs —
    // e.g. Manager only needs Stage 2, Quality only needs Stage 1 and Stage 3.
    // Enforced both in the frontend tab list and in ApprovalsController's
    // queue/action endpoints, not just as a UI-only filter.
    public bool CanViewQaStage { get; set; }
    public bool CanViewManagerStage { get; set; }
    public bool CanViewFinalReleaseStage { get; set; }
    // A separate executive control point. Quality may route a completed final
    // review here when an auditor-required VP sign-off is needed.
    public bool CanViewVpApprovalStage { get; set; }
    // Whether this role can actually approve/reject a batch in whichever stage
    // it's viewing — decoupled from per-folder role grants entirely. Folder/File
    // Permission overrides and per-folder grants govern file/folder management
    // actions only (upload/rename/copy/cut/delete/...), never approve/reject.
    public bool CanApprove { get; set; }
    public bool CanReject { get; set; }
    // Independent of CanApprove/CanViewQaStage — lets a role manually enter or
    // system-generate a document's Original Document ID at QA Triage, without
    // also needing the broader QA Accept/Reject action rights.
    public bool CanResolveDocumentId { get; set; }
    // Whether this role can post to the Send Announcement page — independent
    // of any per-folder grant, same as the other blanket role-wide flags above.
    public bool CanSendAnnouncements { get; set; }
    // Real gap found live: deleting a reminder had no permission check at
    // all — anyone who could see the Reminders page could delete anyone
    // else's reminder. Without this flag, a role can still create/view
    // reminders and mark its own as sent, just not delete any.
    public bool CanDeleteReminders { get; set; }
    // Permanently removes a non-current document version from the usable
    // version history. This is deliberately a global, separately assignable
    // administrative capability rather than a folder/file action override.
    public bool CanDeleteDocumentVersions { get; set; }
    // Opens and authorizes the multi-document Approve/Reject/Download/Delete
    // operations. Each operation still keeps its own document-level checks.
    public bool CanManageBulkActions { get; set; }
    // Allows rebuilding OCR/in-file search for documents the user can read.
    public bool CanReindexDocuments { get; set; }
    // Set once at creation (true only for the 5 original seeded roles) and
    // carried over verbatim by a rename — the stable identity that delete
    // protection checks, instead of matching against the current role name.
    public bool IsBuiltIn { get; set; }
    public DateTime UpdatedAt { get; set; }
}
