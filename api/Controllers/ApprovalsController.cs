using DMS.Api.Data;
using DMS.Api.Models;
using DMS.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;

namespace DMS.Api.Controllers;

[ApiController]
[Route("api/approvals")]
public class ApprovalsController(DmsContext context, AuditService auditService, AccessOverrideService accessOverrideService, MinioService minioService, NotificationService notificationService, TaskService taskService, ILogger<ApprovalsController> logger) : BaseController
{
    // Notification delivery is supplementary and happens after the decision
    // and its audit entry have committed. Do not report a committed decision
    // as failed merely because notification delivery is unavailable.
    private async Task NotifyAfterCommitAsync(Func<Task> send)
    {
        try { await send(); }
        catch (Exception ex) { logger.LogWarning(ex, "A workflow decision committed but a notification failed"); }
    }
    // A role's CanViewApprovals only says whether the C-Doc Workflow page exists for
    // them at all — stage-specific flags scope
    // it down to individual stage tabs (e.g. Manager only ever needed Stage 2), and
    // CanApprove/CanReject say whether this role can actually act, not just view.
    // Deliberately independent of per-folder role grants (DmsFolderPermission) and
    // File/Folder Permission overrides — those govern file/folder MANAGEMENT actions
    // only (upload/rename/copy/cut/delete/...), never approve/reject on a document. No
    // page-access role at all (or a role not found) falls back to "no access".
    private async Task<bool> CurrentUserHasStageAccessAsync(Guid userId, Func<DmsPageAccessRole, bool> selector)
    {
        var pageAccessRole = await GetPageAccessRoleAsync(context, userId);
        return pageAccessRole != null && selector(pageAccessRole);
    }

    // CanApprove/CanReject/CanViewXStage are independent of folder permissions
    // by design (see the class-level comment above) — but a Deny-Read
    // override on the document's specific folder should still be able to
    // pull it back out of a reviewer's reach, per explicit follow-up request.
    private async Task<ActionResult<object>?> RequireFolderReadAccessAsync(Guid userId, Guid documentId, bool requireDocumentRead)
    {
        var folderId = await context.Documents.Where(d => d.DocumentId == documentId).Select(d => (Guid?)d.FolderId).FirstOrDefaultAsync();
        if (folderId.HasValue && !await HasFolderReadAccessAsync(context, accessOverrideService, userId, folderId.Value))
            return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "You do not have access to this document's folder" });
        if (requireDocumentRead && (!folderId.HasValue || !await accessOverrideService.HasDocumentReadAccessAsync(userId, documentId, folderId.Value)))
            return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "You do not have access to this document" });
        return null;
    }

    private async Task<bool> IsFolderOwnerOrManagerAsync(Guid userId, Guid documentId)
    {
        var folderId = await context.Documents.Where(d => d.DocumentId == documentId).Select(d => (Guid?)d.FolderId).FirstOrDefaultAsync();
        if (!folderId.HasValue) return false;
        return await context.Folders.AnyAsync(f => f.FolderId == folderId && f.OwnerId == userId)
            || await context.FolderManagers.AnyAsync(m => m.FolderId == folderId && m.UserId == userId);
    }

    private Task<bool> IsAssignedFolderVpAsync(Guid userId, Guid documentId) =>
        context.Documents.AnyAsync(d => d.DocumentId == documentId && context.FolderVps.Any(v => v.FolderId == d.FolderId && v.UserId == userId));

    private async Task NotifyObsoleteDecisionAsync(DmsApprovalDocument workflow, Guid userId, string title, string? body)
    {
        var recipientIds = await context.ApprovalDocuments.AsNoTracking()
            .Where(item => item.ApprovalDocumentId == workflow.ApprovalDocumentId)
            .Select(item => new { Requester = item.Approval!.CreatedBy, Owner = item.Document!.OwnerId })
            .SingleAsync();
        await notificationService.NotifyAsync(recipientIds.Requester, userId, title, body, workflow.DocumentId, workflowNotification: true);
        if (recipientIds.Owner != recipientIds.Requester)
            await notificationService.NotifyAsync(recipientIds.Owner, userId, title, body, workflow.DocumentId, workflowNotification: true);
    }

    private async Task<bool> HasEligibleFolderVpAsync(Guid documentId)
    {
        var folderId = await context.Documents.Where(d => d.DocumentId == documentId).Select(d => (Guid?)d.FolderId).FirstOrDefaultAsync();
        if (!folderId.HasValue) return false;
        var reviewerIds = await context.FolderVps.Where(v => v.FolderId == folderId.Value)
            .Join(context.Users.Where(u => u.IsActive && u.Role != null), v => v.UserId, u => u.UserId, (_, u) => u)
            .Join(context.PageAccessRoles.Where(r => r.CanViewApprovals && r.CanViewVpApprovalStage && r.CanApprove), u => u.Role, r => r.Role, (u, _) => u.UserId)
            .ToListAsync();
        foreach (var reviewerId in reviewerIds)
            if (await accessOverrideService.HasFolderReadAccessAsync(reviewerId, folderId.Value)
                && await accessOverrideService.HasDocumentReadAccessAsync(reviewerId, documentId, folderId.Value)) return true;
        return false;
    }

    private async Task<string?> GetFolderApprovalRoutingErrorAsync(Guid folderId)
    {
        var hasActiveOwner = await context.Folders
            .Where(f => f.FolderId == folderId)
            .Join(context.Users.Where(u => u.IsActive), f => f.OwnerId, u => u.UserId, (_, _) => true)
            .AnyAsync();
        if (!hasActiveOwner) return "The folder has no active owner. Assign an active owner before submitting for approval.";

        var hasActiveManager = await context.FolderManagers
            .Where(m => m.FolderId == folderId)
            .Join(context.Users.Where(u => u.IsActive), m => m.UserId, u => u.UserId, (_, _) => true)
            .AnyAsync();
        return hasActiveManager ? null : "The folder has no active manager. Assign at least one manager in Edit Folder before submitting for approval.";
    }

    private static bool StageAllowsAccessCheck(string currentStage, bool canViewQa, bool canViewManager, bool canViewFinal, bool canViewVp) => currentStage switch
    {
        "qa_review" => canViewQa,
        "manager_review" => canViewManager,
        "final_release" => canViewFinal,
        "vp_approval" => canViewVp,
        _ => true, // released/rejected — already out of the stage-gated part of the workflow
    };

    // A document can have an open task tied to it two ways: a real correction
    // task from a QA/Manager rejection (ApprovalId set, drives the approval-
    // document's own Status), or a self-filed PCAR that just references the
    // document for context (ApprovalId null) — either kind blocks the
    // document from advancing while it's genuinely still open, and both are
    // surfaced to reviewers the same way (see BuildStageQueueAsync's
    // linkedTask field and the per-action guard below). Only "open" blocks —
    // once the assignee submits it (self-filed PCAR "submitted", awaiting its
    // own QA decision) the assignee's own part is done, so it stops holding
    // up this document; a real correction task never passes through
    // "submitted" at all (ResubmitForReview moves it straight to
    // "completed"), so this doesn't change that path.
    private async Task<object?> GetOpenLinkedTaskAsync(Guid documentId, Guid versionId)
    {
        var task = await context.Tasks
            .Where(t => t.Status == "open" && (t.DocumentId == documentId || (t.TaskType == "pcar" && context.TaskDocumentLinks.Any(link => link.TaskId == t.TaskId && link.DocumentId == documentId)))
                && !context.DocumentVersions.Any(v => v.VersionId == versionId && v.PcarId == t.TaskId && v.PcarAcceptedAt.HasValue))
            .Include(t => t.AssignedTo)
            .Include(t => t.AssignedToGroup)
            .OrderByDescending(t => t.CreatedAt)
            .FirstOrDefaultAsync();
        if (task == null) return null;

        return new
        {
            task.TaskId,
            task.TaskNumber,
            task.FindingNumber,
            hasLinkedRevision = await context.DocumentVersions.AnyAsync(v => v.PcarId == task.TaskId && v.VersionId == versionId),
            task.Title,
            task.Status,
            assigneeName = task.AssignedTo?.FullName ?? task.AssignedToGroup?.Name,
        };
    }

    [HttpPost("{approvalId}/documents/{documentId}/pcars/{taskId}/versions/{versionId}/accept")]
    public async Task<ActionResult<object>> AcceptPcarRevision(Guid approvalId, Guid documentId, Guid taskId, Guid versionId)
    {
        var actor = GetCurrentUserId();
        var role = await GetPageAccessRoleAsync(context, actor);
        if (role?.Role != "Quality" || !role.CanApprove) return StatusCode(403, new { success = false, error = "Quality approval permission required" });
        await using var tx = await context.Database.BeginTransactionAsync();
        await taskService.LockTaskAsync(taskId);
        var review = await context.ApprovalDocuments.FirstOrDefaultAsync(a => a.ApprovalId == approvalId && a.DocumentId == documentId
            && a.VersionId == versionId && a.Status == "pending" && !a.IsObsoleteRequest);
        if (review == null || !(review.CurrentStage == "qa_review" && role.CanViewQaStage || review.CurrentStage == "final_release" && role.CanViewFinalReleaseStage))
            return Conflict(new { error = "This revision is not pending a Quality decision" });
        var folderCheck = await RequireFolderReadAccessAsync(actor, documentId, false);
        if (folderCheck != null) return folderCheck;
        var version = await context.DocumentVersions.FirstOrDefaultAsync(v => v.PcarId == taskId && v.VersionId == versionId && v.DocumentId == documentId
            && context.Tasks.Any(t => t.TaskId == taskId && t.Status == "open" && t.TaskType == "pcar")
            && context.Documents.Any(d => d.DocumentId == documentId && d.CurrentVersionId == versionId));
        if (version == null || version.PcarAcceptedAt.HasValue) return Conflict(new { error = "The linked PCAR revision has changed" });
        version.PcarAcceptedById = actor;
        version.PcarAcceptedAt = DateTime.UtcNow;
        auditService.StageEntry(actor, "PCAR_REVISION_ACCEPTED", new { TaskId = taskId, VersionId = versionId, ApprovalId = approvalId, DocumentId = documentId });
        await context.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok(new { success = true });
    }

    // A correction task assigned to a Group has no single inbox — every member
    // is notified individually instead of just the (nonexistent) single assignee.
    private async Task NotifyTaskAssigneeAsync(DmsTask task, Guid actorUserId, string title)
    {
        var assigneeIds = new HashSet<Guid>();
        if (task.AssignedToId.HasValue)
            assigneeIds.Add(task.AssignedToId.Value);
        else if (task.AssignedToGroupId.HasValue)
            assigneeIds.UnionWith(await taskService.GetGroupMemberIdsAsync(task.AssignedToGroupId.Value));

        foreach (var recipientId in assigneeIds)
            await notificationService.NotifyAsync(recipientId, actorUserId, title, task.Title, taskId: task.TaskId);

        if (!task.DocumentId.HasValue) return;
        var ownerId = await context.Documents.AsNoTracking()
            .Where(d => d.DocumentId == task.DocumentId.Value)
            .Select(d => (Guid?)d.OwnerId)
            .FirstOrDefaultAsync();
        if (ownerId.HasValue && !assigneeIds.Contains(ownerId.Value))
            await notificationService.NotifyAsync(
                ownerId.Value,
                actorUserId,
                "A correction task was assigned for your document",
                task.Title,
                documentId: task.DocumentId,
                taskId: task.TaskId);
    }

    // A correction task represents "please fix this specific rejection" — it's
    // fully resolved the moment the stage that rejected it accepts the fix and
    // moves the approval forward, not only once the document eventually
    // reaches Final Release (that auto-complete, still below, is a fallback
    // safety net for anything left stranded, not the primary trigger). Real
    // bug found live: a correction task stayed "open" in the PCAR register
    // for as long as the document sat in Manager Review/Final Release,
    // even though the assignee's actual corrective work (the upload QA just
    // accepted) was already done and accepted.
    private async Task CompleteOpenTasksForApprovalAsync(Guid approvalId, Guid documentId, Guid userId)
    {
        var openTasks = await context.Tasks
            .Where(t => t.TaskType != "pcar" && t.ApprovalId == approvalId && t.DocumentId == documentId && t.Status != "completed")
            .ToListAsync();
        foreach (var openTask in openTasks)
        {
            openTask.Status = "completed";
            openTask.CompletedById = userId;
            openTask.CompletedAt = DateTime.UtcNow;
            openTask.UpdatedAt = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// Submit documents for approval (C-Doc Stage 1). One dms_approvals row still
    /// groups everything uploaded together for submitter/creation-time context, but
    /// each document gets its own dms_approval_documents row with independent
    /// stage/status tracking from here on — see 058_approval_document_stage_tracking.sql.
    /// </summary>
    [HttpPost("submit-batch")]
    public Task<ActionResult<object>> SubmitForApprovalAsync([FromBody] SubmitApprovalRequest request) =>
        SubmitWorkflowAsync(request, isObsoleteRequest: false);

    [HttpPost("documents/{documentId:guid}/obsolete-request")]
    public Task<ActionResult<object>> RequestObsolescenceAsync(Guid documentId, [FromBody] ObsoleteRequest request) =>
        SubmitWorkflowAsync(new SubmitApprovalRequest([documentId], request.Reason?.Trim()), isObsoleteRequest: true,
            expectedVersionId: request.VersionId);

    private async Task<ActionResult<object>> SubmitWorkflowAsync(SubmitApprovalRequest request, bool isObsoleteRequest,
        Guid? expectedVersionId = null)
    {
        try
        {
            var userId = GetCurrentUserId();

            if (request.DocumentIds is not { Count: > 0 })
                return BadRequest(new { success = false, error = "Select at least one document for approval." });
            if (isObsoleteRequest && string.IsNullOrWhiteSpace(request.ApprovalNotes))
                return BadRequest(new { success = false, error = "Enter a reason for the obsolete request." });
            if (isObsoleteRequest && (!expectedVersionId.HasValue || expectedVersionId == Guid.Empty))
                return BadRequest(new { success = false, error = "A current version is required for an obsolete request." });

            // Validate every requested document exists. Ownership is not a
            // submission gate: Submit for Approval is an explicit effective
            // file/folder permission and may intentionally be granted to a
            // user who is not the document owner.
            var documents = await context.Documents
                .Where(d => request.DocumentIds.Contains(d.DocumentId))
                .ToListAsync();

            if (documents.Count != request.DocumentIds.Count)
                return BadRequest(new { success = false, error = "Some documents not found" });
            if (!isObsoleteRequest && documents.Any(d => DirectDocumentRelease.Applies(d.Category, d.DocumentOrigin)))
                return Conflict(new { success = false, error = "Evidence, Template, and External documents are released directly and do not enter the release approval workflow." });

            // One document can have only one live approval route. Without this
            // guard, submitting the same document again created a second
            // DmsApprovalDocument; both rows advanced independently and the
            // Manager/QA queues displayed the same file twice. Migration 090
            // adds the matching database invariant for concurrent requests.
            var requestedDocumentIds = documents.Select(document => document.DocumentId).ToList();
            var documentAlreadyInReview = await context.ApprovalDocuments
                .Where(ad => requestedDocumentIds.Contains(ad.DocumentId)
                    && (ad.Status == "pending" || ad.Status == "correction_requested"))
                .Select(ad => ad.Document!.Title)
                .FirstOrDefaultAsync();
            if (documentAlreadyInReview != null)
                return Conflict(new
                {
                    success = false,
                    error = $"{documentAlreadyInReview} is already under approval. Complete or reject its current workflow before submitting it again."
                });

            // Previously unchecked beyond ownership — any authenticated user,
            // including Reader, could submit a document into the approval
            // workflow. Now requires SubmitForApproval on the effective role
            // for every document (folder-level role, narrowed/widened by any
            // applicable File/Folder Permission override).
            foreach (var document in documents)
            {
                if (isObsoleteRequest && !await accessOverrideService.HasDocumentReadAccessAsync(userId, document.DocumentId, document.FolderId))
                    return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "You do not have permission to read this document" });
                var routingError = await GetFolderApprovalRoutingErrorAsync(document.FolderId);
                if (routingError != null)
                    return BadRequest(new { success = false, error = $"{document.Title}: {routingError}" });

                var effectiveRole = await GetEffectiveRoleAsync(context, userId, document.FolderId);
                var roleAllows = await HasRolePermissionAsync(context, effectiveRole, rp => rp.SubmitForApproval);
                if (!await accessOverrideService.ResolveAsync(userId, document.DocumentId, document.FolderId, AccessOverrideActions.SubmitForApproval, roleAllows))
                    return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have Submit for Approval permission" });
            }

            if (isObsoleteRequest && documents.Any(d => d.Status != "released" || d.CurrentVersionId != expectedVersionId))
                return Conflict(new { success = false, error = "The current released version has changed. Refresh the document before submitting an obsolete request." });
            if (!isObsoleteRequest && documents.Any(d => d.Status == "obsolete"))
                return Conflict(new { success = false, error = "Upload a new version before submitting an obsolete document for release." });

            // The workflow must review the current version, not merely the
            // most recently created historical version.
            var currentVersionIds = documents.Where(d => d.CurrentVersionId.HasValue).Select(d => d.CurrentVersionId!.Value).ToList();
            var versions = await context.DocumentVersions
                .Where(v => currentVersionIds.Contains(v.VersionId))
                .ToListAsync();
            if (versions.Count != documents.Count || documents.Any(d => !d.CurrentVersionId.HasValue || versions.All(v => v.DocumentId != d.DocumentId || v.VersionId != d.CurrentVersionId)))
                return BadRequest(new { success = false, error = "Every document must have a current file version before submission." });
            if (versions.Any(v => v.IsCheckedOut))
                return Conflict(new { success = false, error = "Check in each file before submitting it for approval." });

            // Create approval batch
            var approval = new DmsApproval
            {
                ApprovalId = Guid.NewGuid(),
                CreatedBy = userId,
                CreatedAt = DateTime.UtcNow,
                CurrentStage = "qa_review",
                Status = "pending",
            };

            foreach (var version in versions)
            {
                approval.Documents.Add(new DmsApprovalDocument
                {
                    ApprovalDocumentId = Guid.NewGuid(),
                    DocumentId = version.DocumentId,
                    VersionId = version.VersionId,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow,
                    CurrentStage = "qa_review",
                    Status = "pending",
                    SubmissionNote = request.ApprovalNotes,
                    IsObsoleteRequest = isObsoleteRequest,
                });

                if (isObsoleteRequest) continue;
                // Keep the document/version status in sync with the batch's QA-review
                // stage — this endpoint previously left both untouched, so the Document
                // Library kept showing "Draft" even though the batch was already visible
                // and pending in the C-Doc Workflow queue.
                version.Status = "pending_approval";
                version.SubmittedById = userId;
                version.SubmittedAt = DateTime.UtcNow;
                version.UpdatedAt = DateTime.UtcNow;
            }

            foreach (var document in documents)
            {
                if (!isObsoleteRequest) document.Status = "pending_approval";
                document.UpdatedAt = DateTime.UtcNow;
            }

            context.Approvals.Add(approval);
            auditService.StageEntry(userId, isObsoleteRequest ? "DOCUMENT_OBSOLETE_REQUESTED" : "DOCUMENT_SUBMITTED_FOR_APPROVAL", new
            {
                approvalId = approval.ApprovalId,
                documentCount = documents.Count,
                documentId = isObsoleteRequest ? (Guid?)documents[0].DocumentId : null,
                versionId = expectedVersionId,
                reason = isObsoleteRequest ? request.ApprovalNotes : null,
            });
            try
            {
                await context.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict(new { success = false, error = "The document changed before submission. Refresh the page and try again." });
            }
            catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505", ConstraintName: "ux_dms_approval_documents_one_active_per_document" })
            {
                // The partial unique index from migration 090 is the final
                // defense when two submissions pass the friendly pre-check
                // concurrently.
                return Conflict(new { success = false, error = "One or more selected documents are already under approval. Refresh the page and try again." });
            }

            // Real gap found live: submitting a brand-new document never told
            // QA anything landed in their queue at all — every later stage
            // transition (QA accept, Manager approve, Manager self-correct)
            // already notifies the next stage's reviewers, but the very first
            // stage had no equivalent "something is waiting for you" ping.
            foreach (var document in documents)
                await NotifyAfterCommitAsync(() => notificationService.NotifyStageReviewersAsync(userId, document.DocumentId,
                    isObsoleteRequest ? "An obsolete request is waiting for QA Review" : "A document is waiting for QA Review",
                    document.Title, r => r.CanViewQaStage));

            return Ok(new
            {
                success = true,
                data = new
                {
                    approval.ApprovalId,
                    approval.CreatedBy,
                    approval.CreatedAt,
                    approval.CurrentStage,
                    approval.Status,
                    documentIds = approval.Documents.Select(ad => ad.DocumentId),
                },
            });
        }
        catch (Exception ex)
        {
            return BadRequest(new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// Get full detail for a single document's place in the C-Doc Workflow (used
    /// by the review modal) — independent of any other document submitted in the
    /// same batch.
    /// </summary>
    [HttpGet("{approvalId}/documents/{documentId}")]
    public async Task<ActionResult<object>> GetApprovalDocumentAsync(Guid approvalId, Guid documentId)
    {
        try
        {
            var approvalDocument = await context.ApprovalDocuments
                .Include(ad => ad.Approval).ThenInclude(a => a!.CreatedByUser)
                .Include(ad => ad.Document).ThenInclude(d => d!.Owner)
                .Include(ad => ad.Version)
                .FirstOrDefaultAsync(ad => ad.ApprovalId == approvalId && ad.DocumentId == documentId);

            if (approvalDocument == null)
                return NotFound(new { success = false, error = "Approval document not found" });

            var userId = GetCurrentUserId();
            var access = await GetPageAccessRoleAsync(context, userId);
            if (!StageAllowsAccessCheck(approvalDocument.CurrentStage, access?.CanViewQaStage == true, access?.CanViewManagerStage == true, access?.CanViewFinalReleaseStage == true, access?.CanViewVpApprovalStage == true))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have access to this document's current stage" });

            if (approvalDocument.CurrentStage == "manager_review" && !await IsFolderOwnerOrManagerAsync(userId, documentId))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Only this folder's owner or assigned managers can review this document" });

            var isAssignedVp = approvalDocument.CurrentStage == "vp_approval" && await IsAssignedFolderVpAsync(userId, documentId);
            if (approvalDocument.CurrentStage == "vp_approval" && !VpApprovalVisibilityRules.CanViewDetail(isAssignedVp, access?.BypassFolderPermissions == true))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Only this folder's assigned VP reviewers can review this document" });

            if (approvalDocument.Document != null && !await HasFolderReadAccessAsync(context, accessOverrideService, userId, approvalDocument.Document.FolderId))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "You do not have access to this document's folder" });
            if (approvalDocument.IsObsoleteRequest && (approvalDocument.Document == null
                || !await accessOverrideService.HasDocumentReadAccessAsync(userId, documentId, approvalDocument.Document.FolderId)))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "You do not have access to this document" });

            var linkedTask = await GetOpenLinkedTaskAsync(documentId, approvalDocument.VersionId);

            return Ok(new
            {
                success = true,
                data = new
                {
                    approvalDocument.ApprovalId,
                    approvalDocument.DocumentId,
                    approvalDocument.VersionId,
                    CreatedBy = approvalDocument.Approval?.CreatedBy,
                    createdByUserName = approvalDocument.Approval?.CreatedByUser?.FullName,
                    // Reflects when this document last entered its current stage/
                    // status (see BuildStageQueueAsync) — not the batch's one-time
                    // original creation timestamp.
                    CreatedAt = approvalDocument.UpdatedAt,
                    approvalDocument.CurrentStage,
                    // Named ApprovalStatus (not Status) — Document?.Status below is the
                    // document's own generic lifecycle status and needs its own JSON key;
                    // both named "status" once camelCased collided and crashed serialization.
                    ApprovalStatus = approvalDocument.Status,
                    approvalDocument.QaNotes,
                    approvalDocument.ManagerNotes,
                    approvalDocument.ReleaseNotes,
                    approvalDocument.VpNotes,
                    canMakeVpDecision = isAssignedVp,
                    // What the submitter themselves typed into "Approval Notes
                    // (Optional)" at submit time — real bug found live: this was
                    // always sent by the frontend but SubmitApprovalRequest had no
                    // field to receive it, so it was silently dropped on every
                    // submission ever made and never reached QA/Manager/Release.
                    approvalDocument.SubmissionNote,
                    approvalDocument.IsObsoleteRequest,
                    fileName = approvalDocument.Version?.FileName ?? approvalDocument.Document?.Title ?? "Untitled document",
                    // Real gap found live: whatever the uploader typed into the
                    // document's own Description (the one place they can leave
                    // context/notes about what changed) was never returned here
                    // at all — a reviewer had no way to see it without leaving
                    // this screen to open the Document Library separately.
                    description = approvalDocument.Document?.Description,
                    ownerName = approvalDocument.Document?.Owner?.FullName ?? "Unknown owner",
                    department = approvalDocument.Document?.Department,
                    category = approvalDocument.Document?.Category,
                    originalDocumentId = approvalDocument.Document?.OriginalDocumentId,
                    status = approvalDocument.Document?.Status,
                    versionNumber = approvalDocument.Version?.VersionNumber,
                    fileSizeBytes = approvalDocument.Version?.FileSizeBytes,
                    sha256Hash = approvalDocument.Version?.Sha256Hash,
                    canAcceptPcarRevision = access?.Role == "Quality" && access.CanApprove && !approvalDocument.IsObsoleteRequest && (approvalDocument.CurrentStage == "qa_review" || approvalDocument.CurrentStage == "final_release"),
                    linkedTask,
                    blocked = linkedTask != null,
                },
            });
        }
        catch (Exception ex)
        {
            return BadRequest(new { success = false, error = ex.Message });
        }
    }

    [HttpPost("{approvalId}/documents/{documentId}/reject-obsolete-request")]
    public async Task<ActionResult<object>> RejectObsoleteRequestAsync(Guid approvalId, Guid documentId, [FromBody] ObsoleteRejectionRequest request)
    {
        var workflow = await context.ApprovalDocuments.FirstOrDefaultAsync(ad =>
            ad.ApprovalId == approvalId && ad.DocumentId == documentId && ad.IsObsoleteRequest);
        if (workflow == null)
            return NotFound(new { success = false, error = "Obsolete request not found" });

        var userId = GetCurrentUserId();
        var folderCheck = await RequireFolderReadAccessAsync(userId, documentId, requireDocumentRead: true);
        if (folderCheck != null) return folderCheck;

        var role = await GetPageAccessRoleAsync(context, userId);
        var canReject = role?.CanReject == true && (workflow.CurrentStage switch
        {
            "qa_review" => role.CanViewQaStage,
            "manager_review" => role.CanViewManagerStage && await IsFolderOwnerOrManagerAsync(userId, documentId),
            "final_release" => role.CanViewFinalReleaseStage,
            "vp_approval" => role.CanViewVpApprovalStage && await IsAssignedFolderVpAsync(userId, documentId),
            _ => false
        });
        if (!canReject)
            return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "You do not have permission to reject this obsolete request at its current stage" });
        if (workflow.Status != "pending")
            return Conflict(new { success = false, error = "This obsolete request is no longer awaiting a decision." });
        if (string.IsNullOrWhiteSpace(request.Reason))
            return BadRequest(new { success = false, error = "Enter a reason for rejection." });

        var stage = workflow.CurrentStage;
        var reason = request.Reason.Trim();
        workflow.CurrentStage = "rejected";
        workflow.Status = "rejected";
        workflow.UpdatedAt = DateTime.UtcNow;
        try
        {
            await auditService.LogAsync(userId, "DOCUMENT_OBSOLETE_REQUEST_REJECTED", new { approvalId, documentId, workflow.VersionId, stage, reason });
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new { success = false, error = "The obsolete request changed. Refresh the workflow before deciding." });
        }
        await NotifyAfterCommitAsync(() => NotifyObsoleteDecisionAsync(workflow, userId, "Obsolete request rejected", reason));
        return Ok(new { success = true });
    }

    // Per explicit request: a reviewer with an explicit folder-level Deny
    // shouldn't see (or be able to act on) documents from that folder in the
    // approval queue, even though CanApprove/CanViewXStage are otherwise
    // decoupled from folder permissions by design — Deny is the one signal
    // that should still be able to carve a document back out of the queue.
    private async Task<object> BuildStageQueueAsync(string stage, int page, int pageSize, Guid userId)
    {
        var accessibleFolderIds = await GetAccessibleFolderIdsAsync(context, userId, accessOverrideService);

        // Previously only "pending" rows showed at all — a document sitting at
        // "correction_requested" (an open task assigned back to the submitter)
        // silently vanished from the reviewer's queue with no trace, which read
        // as "nothing to review" rather than "blocked, waiting on someone else".
        // Included here as a read-only, annotated row instead (see linkedTask
        // below) so the reviewer can see what it's waiting on.
        IQueryable<DmsApprovalDocument> query = context.ApprovalDocuments
            .Where(ad => ad.CurrentStage == stage && (ad.Status == "pending" || ad.Status == "correction_requested"))
            // Defensive consistency guard for rows created before the library
            // bulk-action synchronization fix: a document already released or
            // rejected can never still be actionable in a review queue.
            .Where(ad => ad.IsObsoleteRequest
                ? ad.Document!.Status == "released" && ad.VersionId == ad.Document.CurrentVersionId
                : ad.Document!.Status != "released" && ad.Document.Status != "rejected" && ad.Document.Status != "obsolete")
            .Where(ad => accessibleFolderIds == null || accessibleFolderIds.Contains(ad.Document!.FolderId))
            .Include(ad => ad.Approval).ThenInclude(a => a!.CreatedByUser)
            .Include(ad => ad.Document).ThenInclude(d => d!.Owner)
            .Include(ad => ad.Version);

        if (stage == "manager_review")
            query = query.Where(ad => context.Folders.Any(f => f.FolderId == ad.Document!.FolderId && f.OwnerId == userId)
                || context.FolderManagers.Any(m => m.FolderId == ad.Document!.FolderId && m.UserId == userId));
        var canMonitorAllVp = stage == "vp_approval" && (await GetPageAccessRoleAsync(context, userId))?.BypassFolderPermissions == true;
        if (stage == "vp_approval")
            query = VpApprovalVisibilityRules.ApplyQueueScope(query, context.FolderVps.AsNoTracking(), userId, canMonitorAllVp);

        if (accessibleFolderIds != null)
        {
            var obsoleteRequests = await query.Where(ad => ad.IsObsoleteRequest)
                .Select(ad => new { ad.DocumentId, ad.Document!.FolderId }).ToListAsync();
            var hiddenDocumentIds = new List<Guid>();
            foreach (var request in obsoleteRequests)
                if (!await accessOverrideService.HasDocumentReadAccessAsync(userId, request.DocumentId, request.FolderId))
                    hiddenDocumentIds.Add(request.DocumentId);
            if (hiddenDocumentIds.Count > 0)
                query = query.Where(ad => !ad.IsObsoleteRequest || !hiddenDocumentIds.Contains(ad.DocumentId));
        }

        query = query.OrderByDescending(ad => ad.UpdatedAt);

        var totalCount = await query.CountAsync();

        var items = await query
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        var assignedVpFolderIds = stage == "vp_approval"
            ? (await context.FolderVps.AsNoTracking().Where(v => v.UserId == userId).Select(v => v.FolderId).ToListAsync()).ToHashSet()
            : new HashSet<Guid>();

        var data = new List<object>();
        foreach (var ad in items)
        {
            // Any open task tied to this document — a real correction task
            // (ApprovalId set) or an unrelated self-filed PCAR that just
            // references it — blocks the reviewer's action (see the
            // qa-accept/manager-approve/manager-self-correct/qa-final-release
            // guards) and is surfaced here so the row explains why.
            var linkedTask = await GetOpenLinkedTaskAsync(ad.DocumentId, ad.VersionId);
            data.Add(new
            {
                ApprovalId = ad.ApprovalId,
                CreatedBy = ad.Approval?.CreatedBy,
                createdByUserName = ad.Approval?.CreatedByUser?.FullName,
                // "Submitted" in the queue reflects when this document last entered its
                // current stage/status (UpdatedAt) — not the batch's one-time original
                // creation timestamp, which never advances on a resubmitted correction.
                CreatedAt = ad.UpdatedAt,
                Status = ad.Status,
                QaNotes = ad.QaNotes,
                ManagerNotes = ad.ManagerNotes,
                documentCount = 1,
                documents = new[] { ToQueueDocument(ad) },
                linkedTask,
                blocked = linkedTask != null,
                canMakeVpDecision = stage == "vp_approval" && ad.Document != null && assignedVpFolderIds.Contains(ad.Document.FolderId),
            });
        }

        return new
        {
            success = true,
            data,
            count = items.Count,
            totalCount,
            totalPages = (int)Math.Ceiling((double)totalCount / pageSize),
            page,
            pageSize,
        };
    }

    /// <summary>
    /// Get QA Review Queue (Stage 1) - documents waiting for QA approval
    /// </summary>
    [HttpGet("qa-review-queue")]
    public async Task<ActionResult<object>> GetQaReviewQueueAsync([FromQuery] int page = 1, [FromQuery] int pageSize = 10)
    {
        try
        {
            var userId = GetCurrentUserId();
            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanViewQaStage))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have access to the QA Review stage" });

            return Ok(await BuildStageQueueAsync("qa_review", page, pageSize, userId));
        }
        catch (Exception ex)
        {
            return BadRequest(new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// Get Manager Review Queue (Stage 2) - documents waiting for manager approval
    /// </summary>
    [HttpGet("manager-review-queue")]
    public async Task<ActionResult<object>> GetManagerReviewQueueAsync([FromQuery] int page = 1, [FromQuery] int pageSize = 10)
    {
        try
        {
            var userId = GetCurrentUserId();
            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanViewManagerStage))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have access to the Manager Review stage" });

            return Ok(await BuildStageQueueAsync("manager_review", page, pageSize, userId));
        }
        catch (Exception ex)
        {
            return BadRequest(new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// Get Final Release Queue (Stage 3) - documents waiting for final QA release
    /// </summary>
    [HttpGet("final-release-queue")]
    public async Task<ActionResult<object>> GetFinalReleaseQueueAsync([FromQuery] int page = 1, [FromQuery] int pageSize = 10)
    {
        try
        {
            var userId = GetCurrentUserId();
            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanViewFinalReleaseStage))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have access to the Final Release stage" });

            return Ok(await BuildStageQueueAsync("final_release", page, pageSize, userId));
        }
        catch (Exception ex)
        {
            return BadRequest(new { success = false, error = ex.Message });
        }
    }

    /// <summary>Get VP Approval Queue (Stage 4).</summary>
    [HttpGet("vp-approval-queue")]
    public async Task<ActionResult<object>> GetVpApprovalQueueAsync([FromQuery] int page = 1, [FromQuery] int pageSize = 10)
    {
        try
        {
            var userId = GetCurrentUserId();
            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanViewVpApprovalStage))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have access to the VP Approval stage" });

            return Ok(await BuildStageQueueAsync("vp_approval", page, pageSize, userId));
        }
        catch (Exception ex)
        {
            return BadRequest(new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// QA Accept - Move this one document to Manager Review Stage
    /// </summary>
    [HttpPost("{approvalId}/documents/{documentId}/qa-accept")]
    public async Task<ActionResult<object>> QaAcceptAsync(Guid approvalId, Guid documentId, [FromBody] QaActionRequest request)
    {
        try
        {
            var userId = GetCurrentUserId();
            var approvalDocument = await context.ApprovalDocuments.FirstOrDefaultAsync(ad => ad.ApprovalId == approvalId && ad.DocumentId == documentId);

            if (approvalDocument == null)
                return NotFound(new { success = false, error = "Approval document not found" });

            var folderCheck = await RequireFolderReadAccessAsync(userId, documentId, approvalDocument.IsObsoleteRequest);
            if (folderCheck != null) return folderCheck;

            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanApprove))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have Approve permission" });

            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanViewQaStage))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have access to the QA Review stage" });

            if (approvalDocument.CurrentStage != "qa_review" || approvalDocument.Status != "pending")
                return Conflict(new { success = false, error = "This document is no longer awaiting a QA decision." });

            var qaAcceptBlockingTask = await GetOpenLinkedTaskAsync(documentId, approvalDocument.VersionId);
            if (qaAcceptBlockingTask != null)
                return BadRequest(new { success = false, error = "This document has an open task that must be completed first", blockingTask = qaAcceptBlockingTask });

            approvalDocument.CurrentStage = "manager_review";
            approvalDocument.Status = "pending";
            approvalDocument.UpdatedAt = DateTime.UtcNow;
            approvalDocument.QaNotes = request.Notes;

            await CompleteOpenTasksForApprovalAsync(approvalId, documentId, userId);
            var acceptedDocTitle = await context.Documents.Where(d => d.DocumentId == documentId).Select(d => d.Title).FirstOrDefaultAsync();

            await auditService.LogAsync(userId, "QA_ACCEPTED", new
            {
                approvalId,
                documentId,
                notes = request.Notes,
            });

            if (approvalDocument.IsObsoleteRequest)
                await NotifyAfterCommitAsync(() => NotifyObsoleteDecisionAsync(approvalDocument, userId, "QA accepted the obsolete request", "Now moving to Manager Review."));
            else
            {
                await NotifyAfterCommitAsync(() => notificationService.NotifyDocumentOwnerAsync(documentId, userId, "Your document was accepted by QA", "Now moving to Manager Review.", workflowNotification: true));
                await NotifyAfterCommitAsync(() => notificationService.NotifyDocumentSubmitterAsync(documentId, userId, "Your document was accepted by QA", "Now moving to Manager Review."));
            }

            await NotifyAfterCommitAsync(() => notificationService.NotifyStageReviewersAsync(userId, documentId, "A document is waiting for Manager Review", acceptedDocTitle, r => r.CanViewManagerStage, folderManagersOnly: true));

            return Ok(new
            {
                success = true,
                data = new
                {
                    approvalDocument.ApprovalId,
                    approvalDocument.DocumentId,
                    approvalDocument.CurrentStage,
                    approvalDocument.Status,
                    approvalDocument.QaNotes,
                },
            });
        }
        catch (Exception ex)
        {
            return BadRequest(new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// QA Request Correction - Creates task and keeps this one document in QA review
    /// </summary>
    [HttpPost("{approvalId}/documents/{documentId}/qa-request-correction")]
    public async Task<ActionResult<object>> QaRequestCorrectionAsync(Guid approvalId, Guid documentId, [FromBody] QaCorrectionRequest request)
    {
        try
        {
            var userId = GetCurrentUserId();
            var approvalDocument = await context.ApprovalDocuments.FirstOrDefaultAsync(ad => ad.ApprovalId == approvalId && ad.DocumentId == documentId);

            if (approvalDocument == null)
                return NotFound(new { success = false, error = "Approval document not found" });

            var folderCheck = await RequireFolderReadAccessAsync(userId, documentId, approvalDocument.IsObsoleteRequest);
            if (folderCheck != null) return folderCheck;
            if (approvalDocument.IsObsoleteRequest)
                return Conflict(new { success = false, error = "Use Reject Obsolete Request to decline this request." });

            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanReject))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have Reject permission" });

            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanViewQaStage))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have access to the QA Review stage" });

            if (approvalDocument.CurrentStage != "qa_review" || approvalDocument.Status != "pending")
                return Conflict(new { success = false, error = "This document is no longer awaiting a QA decision." });

            if (request.AssignToUserId.HasValue == request.AssignToGroupId.HasValue)
                return BadRequest(new { success = false, error = "Exactly one of assignToUserId or assignToGroupId is required" });

            approvalDocument.QaNotes = request.Notes;
            approvalDocument.Status = "correction_requested";
            approvalDocument.UpdatedAt = DateTime.UtcNow;

            if (request.TaskType?.Trim().Equals("pcar", StringComparison.OrdinalIgnoreCase) == true) return BadRequest(new { error = "Use Raise PCAR" });
            var task = new DmsTask
            {
                TaskId = Guid.NewGuid(),
                DocumentId = documentId,
                ApprovalId = approvalId,
                Title = request.TaskTitle,
                Description = request.TaskDescription,
                // Real bug found live: the "Notes" field on this form (separate from
                // Task description) only ever got saved onto the approval_documents
                // row — the assignee opening their PCAR/Tasks page had no way to see
                // it at all, since Tasks.tsx reads task fields, not approval-document
                // fields. Reuses the same QaReviewNotes column the PCAR review queue
                // already displays as a "why this needs fixing" banner.
                QaReviewNotes = request.Notes,
                TaskType = request.TaskType ?? "correction",
                AssignedToId = request.AssignToUserId,
                AssignedToGroupId = request.AssignToGroupId,
                ManagerId = userId,
                Status = "open",
                RiskSeverity = request.Priority ?? "high",
                DueDate = request.DueDate,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };

            context.Tasks.Add(task);
            await auditService.LogAsync(userId, "QA_CORRECTION_REQUESTED", new
            {
                approvalId,
                documentId,
                taskId = task.TaskId,
                notes = request.Notes,
            });

            await NotifyAfterCommitAsync(() => NotifyTaskAssigneeAsync(task, userId, "New correction task assigned to you"));

            await NotifyAfterCommitAsync(() => notificationService.NotifyDocumentOwnerAsync(documentId, userId, "QA requested a correction on your document", request.Notes, workflowNotification: true));
            await NotifyAfterCommitAsync(() => notificationService.NotifyDocumentSubmitterAsync(documentId, userId, "QA requested a correction on your document", request.Notes));

            return Ok(new
            {
                success = true,
                data = new
                {
                    approvalDocument.ApprovalId,
                    approvalDocument.DocumentId,
                    approvalDocument.CurrentStage,
                    approvalDocument.Status,
                    approvalDocument.QaNotes,
                    taskId = task.TaskId,
                    taskTitle = task.Title,
                    assignedToId = task.AssignedToId,
                    dueDate = task.DueDate,
                },
            });
        }
        catch (Exception ex)
        {
            return BadRequest(new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// Manager Approve - Move this one document to Final Release
    /// </summary>
    [HttpPost("{approvalId}/documents/{documentId}/manager-approve")]
    public async Task<ActionResult<object>> ManagerApproveAsync(Guid approvalId, Guid documentId, [FromBody] ManagerActionRequest request)
    {
        try
        {
            var userId = GetCurrentUserId();
            var approvalDocument = await context.ApprovalDocuments.FirstOrDefaultAsync(ad => ad.ApprovalId == approvalId && ad.DocumentId == documentId);

            if (approvalDocument == null)
                return NotFound(new { success = false, error = "Approval document not found" });

            var folderCheck = await RequireFolderReadAccessAsync(userId, documentId, approvalDocument.IsObsoleteRequest);
            if (folderCheck != null) return folderCheck;

            if (!await IsFolderOwnerOrManagerAsync(userId, documentId))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Only this folder's owner or assigned managers can approve this document" });

            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanApprove))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have Approve permission" });

            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanViewManagerStage))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have access to the Manager Review stage" });

            if (approvalDocument.CurrentStage != "manager_review" || approvalDocument.Status != "pending")
                return Conflict(new { success = false, error = "This document is no longer awaiting a manager decision." });

            var managerApproveBlockingTask = await GetOpenLinkedTaskAsync(documentId, approvalDocument.VersionId);
            if (managerApproveBlockingTask != null)
                return BadRequest(new { success = false, error = "This document has an open task that must be completed first", blockingTask = managerApproveBlockingTask });

            approvalDocument.CurrentStage = "final_release";
            approvalDocument.Status = "pending";
            approvalDocument.UpdatedAt = DateTime.UtcNow;
            approvalDocument.ManagerNotes = request.Notes;

            await CompleteOpenTasksForApprovalAsync(approvalId, documentId, userId);
            var managerApprovedDocTitle = await context.Documents.Where(d => d.DocumentId == documentId).Select(d => d.Title).FirstOrDefaultAsync();

            await auditService.LogAsync(userId, "MANAGER_APPROVED", new
            {
                approvalId,
                documentId,
                notes = request.Notes,
            });

            if (approvalDocument.IsObsoleteRequest)
                await NotifyAfterCommitAsync(() => NotifyObsoleteDecisionAsync(approvalDocument, userId, "The Manager approved the obsolete request", "Now moving to Final Quality."));
            else
            {
                await NotifyAfterCommitAsync(() => notificationService.NotifyDocumentOwnerAsync(documentId, userId, "Your document was approved by the Manager", "Now moving to Final Release.", workflowNotification: true));
                await NotifyAfterCommitAsync(() => notificationService.NotifyDocumentSubmitterAsync(documentId, userId, "Your document was approved by the Manager", "Now moving to Final Release."));
            }

            await NotifyAfterCommitAsync(() => notificationService.NotifyStageReviewersAsync(userId, documentId, "A document is waiting for Final Release", managerApprovedDocTitle, r => r.CanViewFinalReleaseStage));

            return Ok(new
            {
                success = true,
                data = new
                {
                    approvalDocument.ApprovalId,
                    approvalDocument.DocumentId,
                    approvalDocument.CurrentStage,
                    approvalDocument.Status,
                    approvalDocument.ManagerNotes,
                },
            });
        }
        catch (Exception ex)
        {
            return BadRequest(new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// Manager Reject with Correction Task - only this one document
    /// </summary>
    [HttpPost("{approvalId}/documents/{documentId}/manager-reject")]
    public async Task<ActionResult<object>> ManagerRejectAsync(Guid approvalId, Guid documentId, [FromBody] ManagerRejectRequest request)
    {
        try
        {
            var userId = GetCurrentUserId();
            var approvalDocument = await context.ApprovalDocuments.FirstOrDefaultAsync(ad => ad.ApprovalId == approvalId && ad.DocumentId == documentId);

            if (approvalDocument == null)
                return NotFound(new { success = false, error = "Approval document not found" });

            var folderCheck = await RequireFolderReadAccessAsync(userId, documentId, approvalDocument.IsObsoleteRequest);
            if (folderCheck != null) return folderCheck;
            if (approvalDocument.IsObsoleteRequest)
                return Conflict(new { success = false, error = "Use Reject Obsolete Request to decline this request." });

            if (!await IsFolderOwnerOrManagerAsync(userId, documentId))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Only this folder's owner or assigned managers can reject this document" });

            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanReject))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have Reject permission" });

            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanViewManagerStage))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have access to the Manager Review stage" });

            if (approvalDocument.CurrentStage != "manager_review" || approvalDocument.Status != "pending")
                return Conflict(new { success = false, error = "This document is no longer awaiting a manager decision." });

            if (request.AssignToUserId.HasValue == request.AssignToGroupId.HasValue)
                return BadRequest(new { success = false, error = "Exactly one of assignToUserId or assignToGroupId is required" });

            approvalDocument.Status = "correction_requested";
            approvalDocument.UpdatedAt = DateTime.UtcNow;
            approvalDocument.ManagerNotes = request.RejectionReason;

            if (request.TaskType?.Trim().Equals("pcar", StringComparison.OrdinalIgnoreCase) == true) return BadRequest(new { error = "Use Raise PCAR" });
            var task = new DmsTask
            {
                TaskId = Guid.NewGuid(),
                DocumentId = documentId,
                ApprovalId = approvalId,
                Title = request.TaskTitle,
                Description = request.TaskDescription,
                // Same fix as QaRequestCorrectionAsync — carry the rejection
                // reason onto the task itself so the assignee actually sees it.
                QaReviewNotes = request.RejectionReason,
                TaskType = request.TaskType ?? "correction",
                AssignedToId = request.AssignToUserId,
                AssignedToGroupId = request.AssignToGroupId,
                ManagerId = userId,
                Status = "open",
                RiskSeverity = request.Priority ?? "high",
                DueDate = request.DueDate,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };

            context.Tasks.Add(task);
            await auditService.LogAsync(userId, "MANAGER_REJECTED", new
            {
                approvalId,
                documentId,
                taskId = task.TaskId,
                reason = request.RejectionReason,
            });

            await NotifyAfterCommitAsync(() => NotifyTaskAssigneeAsync(task, userId, "New correction task assigned to you"));

            await NotifyAfterCommitAsync(() => notificationService.NotifyDocumentOwnerAsync(documentId, userId, "Your document was rejected by the Manager", request.RejectionReason, workflowNotification: true));
            await NotifyAfterCommitAsync(() => notificationService.NotifyDocumentSubmitterAsync(documentId, userId, "Your document was rejected by the Manager", request.RejectionReason));

            return Ok(new
            {
                success = true,
                data = new
                {
                    approvalDocument.ApprovalId,
                    approvalDocument.DocumentId,
                    approvalDocument.CurrentStage,
                    approvalDocument.Status,
                    approvalDocument.ManagerNotes,
                    taskId = task.TaskId,
                    taskTitle = task.Title,
                    assignedToId = task.AssignedToId,
                    dueDate = task.DueDate,
                },
            });
        }
        catch (Exception ex)
        {
            return BadRequest(new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// Manager Self-Correction (PRD Option 2) - the manager uploads the fixed
    /// file directly instead of routing a correction task back to the team
    /// member. Bumps this one document's minor version and sends it straight
    /// to Final Release, bypassing Stage 2's normal manager-approve step.
    /// Other documents from the same upload batch are entirely unaffected.
    /// </summary>
    [HttpPost("{approvalId}/documents/{documentId}/manager-self-correct")]
    public async Task<ActionResult<object>> ManagerSelfCorrectAsync(Guid approvalId, Guid documentId, IFormFile file, [FromForm] string rejectionReason)
    {
        try
        {
            if (file == null || file.Length == 0)
                return BadRequest(new { success = false, error = "File is required" });

            var userId = GetCurrentUserId();
            var approvalDocument = await context.ApprovalDocuments.FirstOrDefaultAsync(ad => ad.ApprovalId == approvalId && ad.DocumentId == documentId);

            if (approvalDocument == null)
                return NotFound(new { success = false, error = "Approval document not found" });

            var folderCheck = await RequireFolderReadAccessAsync(userId, documentId, approvalDocument.IsObsoleteRequest);
            if (folderCheck != null) return folderCheck;
            if (approvalDocument.IsObsoleteRequest)
                return Conflict(new { success = false, error = "Use Reject Obsolete Request to decline this request." });

            if (!await IsFolderOwnerOrManagerAsync(userId, documentId))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Only this folder's owner or assigned managers can correct this document" });

            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanReject))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have Reject permission" });

            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanViewManagerStage))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have access to the Manager Review stage" });

            if (approvalDocument.CurrentStage != "manager_review" || approvalDocument.Status != "pending")
                return Conflict(new { success = false, error = "This document is no longer awaiting a manager decision." });

            var selfCorrectBlockingTask = await GetOpenLinkedTaskAsync(documentId, approvalDocument.VersionId);
            if (selfCorrectBlockingTask != null)
                return BadRequest(new { success = false, error = "This document has an open task that must be completed first", blockingTask = selfCorrectBlockingTask });

            var document = await context.Documents.FirstOrDefaultAsync(d => d.DocumentId == documentId);
            if (document == null)
                return NotFound(new { success = false, error = "Document not found" });

            var currentVersion = await context.DocumentVersions.FindAsync(approvalDocument.VersionId);

            string sha256Hash;
            using (var sha256 = SHA256.Create())
            {
                var hash = await sha256.ComputeHashAsync(file.OpenReadStream());
                sha256Hash = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
            }
            file.OpenReadStream().Seek(0, SeekOrigin.Begin);

            var majorVersion = currentVersion?.MajorVersion ?? 1;
            var minorVersion = (currentVersion?.MinorVersion ?? 0) + 1;

            var newVersion = new DmsDocumentVersion
            {
                VersionId = Guid.NewGuid(),
                DocumentId = document.DocumentId,
                VersionNumber = $"{majorVersion}.{minorVersion}",
                MajorVersion = majorVersion,
                MinorVersion = minorVersion,
                FileName = file.FileName,
                FileSizeBytes = file.Length,
                MimeType = file.ContentType,
                Sha256Hash = sha256Hash,
                Status = "draft",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };

            var objectKey = $"documents/{document.DocumentId}/{newVersion.VersionId}/{file.FileName}";
            await minioService.UploadAsync(objectKey, file.OpenReadStream(), file.ContentType ?? "application/octet-stream");
            newVersion.S3ObjectKey = objectKey;

            context.DocumentVersions.Add(newVersion);
            document.CurrentVersionId = newVersion.VersionId;
            document.UpdatedAt = DateTime.UtcNow;
            approvalDocument.VersionId = newVersion.VersionId;

            approvalDocument.CurrentStage = "final_release";
            approvalDocument.Status = "pending";
            approvalDocument.UpdatedAt = DateTime.UtcNow;
            approvalDocument.ManagerNotes = rejectionReason;

            await CompleteOpenTasksForApprovalAsync(approvalId, document.DocumentId, userId);

            await auditService.LogAsync(userId, "MANAGER_SELF_CORRECTED", new
            {
                approvalId,
                documentId = document.DocumentId,
                newVersionId = newVersion.VersionId,
                versionNumber = newVersion.VersionNumber,
                reason = rejectionReason,
            });

            await NotifyAfterCommitAsync(() => notificationService.NotifyDocumentOwnerAsync(document.DocumentId, userId, "The Manager corrected your document directly", "Now moving to Final Release.", workflowNotification: true));
            await NotifyAfterCommitAsync(() => notificationService.NotifyDocumentSubmitterAsync(document.DocumentId, userId, "The Manager corrected your document directly", "Now moving to Final Release."));
            await NotifyAfterCommitAsync(() => notificationService.NotifyStageReviewersAsync(userId, document.DocumentId, "A document is waiting for Final Release", document.Title, r => r.CanViewFinalReleaseStage));

            return Ok(new
            {
                success = true,
                data = new
                {
                    approvalDocument.ApprovalId,
                    approvalDocument.DocumentId,
                    approvalDocument.CurrentStage,
                    approvalDocument.Status,
                    newVersion.VersionId,
                    newVersion.VersionNumber,
                },
            });
        }
        catch (Exception ex)
        {
            return BadRequest(new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// QA Final Release - Generate tracking code and release this one document
    /// </summary>
    [HttpPost("{approvalId}/documents/{documentId}/qa-final-release")]
    public async Task<ActionResult<object>> QaFinalReleaseAsync(Guid approvalId, Guid documentId, [FromBody] FinalReleaseRequest request)
    {
        try
        {
            var userId = GetCurrentUserId();
            var approvalDocument = await context.ApprovalDocuments.FirstOrDefaultAsync(ad => ad.ApprovalId == approvalId && ad.DocumentId == documentId);

            if (approvalDocument == null)
                return NotFound(new { success = false, error = "Approval document not found" });

            var folderCheck = await RequireFolderReadAccessAsync(userId, documentId, approvalDocument.IsObsoleteRequest);
            if (folderCheck != null) return folderCheck;

            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanApprove))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have Approve permission" });

            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanViewFinalReleaseStage))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have access to the Final Release stage" });

            if (approvalDocument.CurrentStage != "final_release" || approvalDocument.Status != "pending")
                return Conflict(new { success = false, error = "This document is no longer awaiting a final-quality decision." });

            var releaseBlockingTask = await GetOpenLinkedTaskAsync(documentId, approvalDocument.VersionId);
            if (releaseBlockingTask != null)
                return BadRequest(new { success = false, error = "This document has an open task that must be completed first", blockingTask = releaseBlockingTask });

            var document = await context.Documents.FirstOrDefaultAsync(d => d.DocumentId == documentId);
            if (document == null)
                return NotFound(new { success = false, error = "Document not found" });

            var releasedVersion = await context.DocumentVersions.FirstOrDefaultAsync(v => v.VersionId == approvalDocument.VersionId && v.DocumentId == documentId);
            var releaseError = ApprovalReleaseRules.Apply(approvalDocument, document, releasedVersion, userId, request.ReleaseNotes, DateTime.UtcNow);
            if (releaseError != null) return Conflict(new { success = false, error = releaseError });
            approvalDocument.ReleaseNotes = request.ReleaseNotes;

            // Safety net: QaAcceptAsync/ManagerApproveAsync/ManagerSelfCorrectAsync
            // already complete a correction task the moment its own rejecting
            // stage accepts the fix — this just catches anything that somehow
            // slipped through still open/in_progress by the time the document
            // is actually released, so nothing stays stranded regardless of
            // what the PCAR page's own status controls did or didn't set along
            // the way.
            await CompleteOpenTasksForApprovalAsync(approvalId, documentId, userId);

            await auditService.LogAsync(userId, approvalDocument.IsObsoleteRequest ? "QA_FINAL_MARKED_OBSOLETE" : "QA_FINAL_RELEASE", new
            {
                approvalId,
                documentId,
                versionId = releasedVersion!.VersionId,
                notes = request.ReleaseNotes,
                sha256Hash = releasedVersion.Sha256Hash,
            });

            if (approvalDocument.IsObsoleteRequest)
                await NotifyAfterCommitAsync(() => NotifyObsoleteDecisionAsync(approvalDocument, userId, "Document marked obsolete", request.ReleaseNotes));
            else
            {
                await NotifyAfterCommitAsync(() => notificationService.NotifyDocumentOwnerAsync(documentId, userId, "Your document was released", workflowNotification: true));
                await NotifyAfterCommitAsync(() => notificationService.NotifyDocumentSubmitterAsync(documentId, userId, "Your document was released"));
            }

            return Ok(new
            {
                success = true,
                data = new
                {
                    approvalDocument.ApprovalId,
                    approvalDocument.DocumentId,
                    approvalDocument.CurrentStage,
                    approvalDocument.Status,
                    approvalDocument.ReleaseNotes,
                },
            });
        }
        catch (Exception ex)
        {
            return BadRequest(new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// Final Quality may release immediately or route the individual document
    /// to the auditor-required VP control point. Routing does not release the
    /// document or alter its version.
    /// </summary>
    [HttpPost("{approvalId}/documents/{documentId}/route-to-vp")]
    public async Task<ActionResult<object>> RouteToVpApprovalAsync(Guid approvalId, Guid documentId, [FromBody] FinalReleaseRequest request)
    {
        try
        {
            var userId = GetCurrentUserId();
            var approvalDocument = await context.ApprovalDocuments.FirstOrDefaultAsync(ad => ad.ApprovalId == approvalId && ad.DocumentId == documentId);
            if (approvalDocument == null) return NotFound(new { success = false, error = "Approval document not found" });

            var folderCheck = await RequireFolderReadAccessAsync(userId, documentId, approvalDocument.IsObsoleteRequest);
            if (folderCheck != null) return folderCheck;
            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanApprove))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have Approve permission" });
            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanViewFinalReleaseStage))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have access to the Final Release stage" });
            if (approvalDocument.CurrentStage != "final_release" || approvalDocument.Status != "pending")
                return Conflict(new { success = false, error = "This document is no longer awaiting a final-quality decision." });

            if (!await HasEligibleFolderVpAsync(documentId))
                return BadRequest(new { success = false, error = "Assign an active VP reviewer with VP Approval, Approve and Document Workflow permissions in Edit Folder. Check folder and file read restrictions if routing is still blocked." });

            var blockingTask = await GetOpenLinkedTaskAsync(documentId, approvalDocument.VersionId);
            if (blockingTask != null) return BadRequest(new { success = false, error = "This document has an open task that must be completed first", blockingTask });

            approvalDocument.CurrentStage = "vp_approval";
            approvalDocument.Status = "pending";
            approvalDocument.UpdatedAt = DateTime.UtcNow;
            approvalDocument.ReleaseNotes = request.ReleaseNotes;
            var title = await context.Documents.Where(d => d.DocumentId == documentId).Select(d => d.Title).FirstOrDefaultAsync();
            await auditService.LogAsync(userId, "QA_ROUTED_TO_VP_APPROVAL", new { approvalId, documentId, notes = request.ReleaseNotes });
            if (approvalDocument.IsObsoleteRequest)
                await NotifyAfterCommitAsync(() => NotifyObsoleteDecisionAsync(approvalDocument, userId, "The obsolete request requires VP approval", request.ReleaseNotes));
            else
            {
                await NotifyAfterCommitAsync(() => notificationService.NotifyDocumentOwnerAsync(documentId, userId, "Your document requires VP approval", "Quality completed its final review and routed it to VP Approval.", workflowNotification: true));
                await NotifyAfterCommitAsync(() => notificationService.NotifyDocumentSubmitterAsync(documentId, userId, "Your document requires VP approval", "Quality completed its final review and routed it to VP Approval."));
            }
            await NotifyAfterCommitAsync(() => notificationService.NotifyStageReviewersAsync(userId, documentId, "A document is waiting for VP Approval", title, r => r.CanViewVpApprovalStage, folderVpsOnly: true));

            return Ok(new { success = true, data = new { approvalDocument.ApprovalId, approvalDocument.DocumentId, approvalDocument.CurrentStage, approvalDocument.Status, approvalDocument.ReleaseNotes } });
        }
        catch (Exception ex) { return BadRequest(new { success = false, error = ex.Message }); }
    }

    /// <summary>VP approval is the final release decision for routed documents.</summary>
    [HttpPost("{approvalId}/documents/{documentId}/vp-approve-release")]
    public async Task<ActionResult<object>> VpApproveReleaseAsync(Guid approvalId, Guid documentId, [FromBody] FinalReleaseRequest request)
    {
        try
        {
            var userId = GetCurrentUserId();
            var approvalDocument = await context.ApprovalDocuments.FirstOrDefaultAsync(ad => ad.ApprovalId == approvalId && ad.DocumentId == documentId);
            if (approvalDocument == null) return NotFound(new { success = false, error = "Approval document not found" });

            var folderCheck = await RequireFolderReadAccessAsync(userId, documentId, approvalDocument.IsObsoleteRequest);
            if (folderCheck != null) return folderCheck;
            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanApprove))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have Approve permission" });
            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanViewVpApprovalStage))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have access to the VP Approval stage" });
            if (!await IsAssignedFolderVpAsync(userId, documentId))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Only this folder's assigned VP reviewers can approve this document" });
            if (approvalDocument.CurrentStage != "vp_approval" || approvalDocument.Status != "pending")
                return Conflict(new { success = false, error = "This document is no longer awaiting a VP decision." });

            var blockingTask = await GetOpenLinkedTaskAsync(documentId, approvalDocument.VersionId);
            if (blockingTask != null) return BadRequest(new { success = false, error = "This document has an open task that must be completed first", blockingTask });
            var document = await context.Documents.FirstOrDefaultAsync(d => d.DocumentId == documentId);
            if (document == null) return NotFound(new { success = false, error = "Document not found" });

            var releasedVersion = await context.DocumentVersions.FirstOrDefaultAsync(v => v.VersionId == approvalDocument.VersionId && v.DocumentId == documentId);
            var releaseError = ApprovalReleaseRules.Apply(approvalDocument, document, releasedVersion, userId, request.ReleaseNotes, DateTime.UtcNow);
            if (releaseError != null) return Conflict(new { success = false, error = releaseError });
            approvalDocument.VpNotes = request.ReleaseNotes;
            await CompleteOpenTasksForApprovalAsync(approvalId, documentId, userId);
            await auditService.LogAsync(userId, approvalDocument.IsObsoleteRequest ? "VP_APPROVED_AND_MARKED_OBSOLETE" : "VP_APPROVED_AND_RELEASED",
                new { approvalId, documentId, versionId = releasedVersion!.VersionId, notes = request.ReleaseNotes, sha256Hash = releasedVersion.Sha256Hash });
            if (approvalDocument.IsObsoleteRequest)
                await NotifyAfterCommitAsync(() => NotifyObsoleteDecisionAsync(approvalDocument, userId, "Document marked obsolete after VP approval", request.ReleaseNotes));
            else
            {
                await NotifyAfterCommitAsync(() => notificationService.NotifyDocumentOwnerAsync(documentId, userId, "Your document was released after VP approval", workflowNotification: true));
                await NotifyAfterCommitAsync(() => notificationService.NotifyDocumentSubmitterAsync(documentId, userId, "Your document was released after VP approval"));
            }
            return Ok(new { success = true, data = new { approvalDocument.ApprovalId, approvalDocument.DocumentId, approvalDocument.CurrentStage, approvalDocument.Status, approvalDocument.VpNotes } });
        }
        catch (Exception ex) { return BadRequest(new { success = false, error = ex.Message }); }
    }

    /// <summary>
    /// QA Final Reject - Creates a correction task and keeps this one document in
    /// Final Release stage. Symmetric with QA Request Correction (Stage 1) and
    /// Manager Reject (Stage 2) — resubmitting the correction later leaves
    /// CurrentStage untouched, so it comes back to Final Release, not some other
    /// stage.
    /// </summary>
    [HttpPost("{approvalId}/documents/{documentId}/qa-final-reject")]
    public async Task<ActionResult<object>> QaFinalRejectAsync(Guid approvalId, Guid documentId, [FromBody] FinalReleaseRejectRequest request)
    {
        try
        {
            var userId = GetCurrentUserId();
            var approvalDocument = await context.ApprovalDocuments.FirstOrDefaultAsync(ad => ad.ApprovalId == approvalId && ad.DocumentId == documentId);

            if (approvalDocument == null)
                return NotFound(new { success = false, error = "Approval document not found" });

            var folderCheck = await RequireFolderReadAccessAsync(userId, documentId, approvalDocument.IsObsoleteRequest);
            if (folderCheck != null) return folderCheck;
            if (approvalDocument.IsObsoleteRequest)
                return Conflict(new { success = false, error = "Use Reject Obsolete Request to decline this request." });

            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanReject))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have Reject permission" });

            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanViewFinalReleaseStage))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have access to the Final Release stage" });

            if (approvalDocument.CurrentStage != "final_release" || approvalDocument.Status != "pending")
                return Conflict(new { success = false, error = "This document is no longer awaiting a final-release decision." });

            if (request.AssignToUserId.HasValue == request.AssignToGroupId.HasValue)
                return BadRequest(new { success = false, error = "Exactly one of assignToUserId or assignToGroupId is required" });

            approvalDocument.Status = "correction_requested";
            approvalDocument.UpdatedAt = DateTime.UtcNow;
            approvalDocument.ReleaseNotes = request.RejectionReason;

            if (request.TaskType?.Trim().Equals("pcar", StringComparison.OrdinalIgnoreCase) == true) return BadRequest(new { error = "Use Raise PCAR" });
            var task = new DmsTask
            {
                TaskId = Guid.NewGuid(),
                DocumentId = documentId,
                ApprovalId = approvalId,
                Title = request.TaskTitle,
                Description = request.TaskDescription,
                // Same fix as QaRequestCorrectionAsync — carry the rejection
                // reason onto the task itself so the assignee actually sees it.
                QaReviewNotes = request.RejectionReason,
                TaskType = request.TaskType ?? "correction",
                AssignedToId = request.AssignToUserId,
                AssignedToGroupId = request.AssignToGroupId,
                ManagerId = userId,
                Status = "open",
                RiskSeverity = request.Priority ?? "high",
                DueDate = request.DueDate,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };

            context.Tasks.Add(task);
            await auditService.LogAsync(userId, "QA_FINAL_REJECTED", new
            {
                approvalId,
                documentId,
                taskId = task.TaskId,
                reason = request.RejectionReason,
            });

            await NotifyAfterCommitAsync(() => NotifyTaskAssigneeAsync(task, userId, "New correction task assigned to you"));

            await NotifyAfterCommitAsync(() => notificationService.NotifyDocumentOwnerAsync(documentId, userId, "Your document was rejected at Final Release", request.RejectionReason, workflowNotification: true));
            await NotifyAfterCommitAsync(() => notificationService.NotifyDocumentSubmitterAsync(documentId, userId, "Your document was rejected at Final Release", request.RejectionReason));

            return Ok(new
            {
                success = true,
                data = new
                {
                    approvalDocument.ApprovalId,
                    approvalDocument.DocumentId,
                    approvalDocument.CurrentStage,
                    approvalDocument.Status,
                    approvalDocument.ReleaseNotes,
                    taskId = task.TaskId,
                    taskTitle = task.Title,
                    assignedToId = task.AssignedToId,
                    dueDate = task.DueDate,
                },
            });
        }
        catch (Exception ex)
        {
            return BadRequest(new { success = false, error = ex.Message });
        }
    }

    /// <summary>VP rejection creates a correction task and preserves VP Approval as the return stage.</summary>
    [HttpPost("{approvalId}/documents/{documentId}/vp-reject")]
    public async Task<ActionResult<object>> VpRejectAsync(Guid approvalId, Guid documentId, [FromBody] FinalReleaseRejectRequest request)
    {
        try
        {
            var userId = GetCurrentUserId();
            var approvalDocument = await context.ApprovalDocuments.FirstOrDefaultAsync(ad => ad.ApprovalId == approvalId && ad.DocumentId == documentId);
            if (approvalDocument == null) return NotFound(new { success = false, error = "Approval document not found" });

            var folderCheck = await RequireFolderReadAccessAsync(userId, documentId, approvalDocument.IsObsoleteRequest);
            if (folderCheck != null) return folderCheck;
            if (approvalDocument.IsObsoleteRequest)
                return Conflict(new { success = false, error = "Use Reject Obsolete Request to decline this request." });
            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanReject))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have Reject permission" });
            if (!await CurrentUserHasStageAccessAsync(userId, r => r.CanViewVpApprovalStage))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have access to the VP Approval stage" });
            if (!await IsAssignedFolderVpAsync(userId, documentId))
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Only this folder's assigned VP reviewers can reject this document" });
            if (approvalDocument.CurrentStage != "vp_approval" || approvalDocument.Status != "pending")
                return Conflict(new { success = false, error = "This document is no longer awaiting a VP decision." });
            if (request.AssignToUserId.HasValue == request.AssignToGroupId.HasValue)
                return BadRequest(new { success = false, error = "Exactly one of assignToUserId or assignToGroupId is required" });

            approvalDocument.Status = "correction_requested";
            approvalDocument.UpdatedAt = DateTime.UtcNow;
            approvalDocument.VpNotes = request.RejectionReason;
            if (request.TaskType?.Trim().Equals("pcar", StringComparison.OrdinalIgnoreCase) == true) return BadRequest(new { error = "Use Raise PCAR" });
            var task = new DmsTask
            {
                TaskId = Guid.NewGuid(), DocumentId = documentId, ApprovalId = approvalId,
                Title = request.TaskTitle, Description = request.TaskDescription, QaReviewNotes = request.RejectionReason,
                TaskType = request.TaskType ?? "correction", AssignedToId = request.AssignToUserId, AssignedToGroupId = request.AssignToGroupId,
                ManagerId = userId, Status = "open", RiskSeverity = request.Priority ?? "high", DueDate = request.DueDate,
                CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
            };
            context.Tasks.Add(task);
            await auditService.LogAsync(userId, "VP_APPROVAL_REJECTED", new { approvalId, documentId, taskId = task.TaskId, reason = request.RejectionReason });
            await NotifyAfterCommitAsync(() => NotifyTaskAssigneeAsync(task, userId, "New VP correction task assigned to you"));
            await NotifyAfterCommitAsync(() => notificationService.NotifyDocumentOwnerAsync(documentId, userId, "VP requested a correction on your document", request.RejectionReason, workflowNotification: true));
            await NotifyAfterCommitAsync(() => notificationService.NotifyDocumentSubmitterAsync(documentId, userId, "VP requested a correction on your document", request.RejectionReason));
            return Ok(new { success = true, data = new { approvalDocument.ApprovalId, approvalDocument.DocumentId, approvalDocument.CurrentStage, approvalDocument.Status, approvalDocument.VpNotes, taskId = task.TaskId, taskTitle = task.Title, assignedToId = task.AssignedToId, dueDate = task.DueDate } });
        }
        catch (Exception ex) { return BadRequest(new { success = false, error = ex.Message }); }
    }

    private static object ToQueueDocument(DmsApprovalDocument approvalDocument)
    {
        var document = approvalDocument.Document;
        var version = approvalDocument.Version;

        return new
        {
            approvalDocument.DocumentId,
            approvalDocument.VersionId,
            fileName = version?.FileName ?? document?.Title ?? "Untitled document",
            // Same real gap as the single-document detail endpoint — a
            // reviewer glancing at the queue list couldn't see the
            // uploader's own note/context at all without opening Review.
            description = document?.Description,
            submissionNote = approvalDocument.SubmissionNote,
            approvalDocument.IsObsoleteRequest,
            ownerName = document?.Owner?.FullName ?? "Unknown owner",
            department = document?.Department ?? "Not assigned",
            status = document?.Status ?? "pending",
            originalDocumentId = document?.OriginalDocumentId,
            hasDocId = !string.IsNullOrWhiteSpace(document?.OriginalDocumentId),
        };
    }
}

// Request DTOs
public record SubmitApprovalRequest(List<Guid> DocumentIds, string? ApprovalNotes = null);
public record ObsoleteRequest(Guid VersionId, string? Reason);
public record ObsoleteRejectionRequest(string? Reason);
public record QaActionRequest(string? Notes = null);
public record QaCorrectionRequest(string TaskTitle, string TaskDescription, DateTime DueDate, Guid? AssignToUserId = null, Guid? AssignToGroupId = null, string? Notes = null, string? TaskType = null, string? Priority = null);
public record ManagerActionRequest(string? Notes = null);
public record ManagerRejectRequest(string RejectionReason, string TaskTitle, string TaskDescription, DateTime DueDate, Guid? AssignToUserId = null, Guid? AssignToGroupId = null, string? TaskType = null, string? Priority = null);
public record FinalReleaseRequest(string? ReleaseNotes = null);
public record FinalReleaseRejectRequest(string RejectionReason, string TaskTitle, string TaskDescription, DateTime DueDate, Guid? AssignToUserId = null, Guid? AssignToGroupId = null, string? TaskType = null, string? Priority = null);
