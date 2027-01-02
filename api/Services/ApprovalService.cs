using DMS.Api.Data;
using DMS.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace DMS.Api.Services;

public class ApprovalService(DmsContext context, ILogger<ApprovalService> logger)
{
    // Direct legacy submission and decisions cannot represent the per-document
    // QA / Manager / Final Quality / optional VP route. Retain these endpoints
    // as explicit errors for old clients; the Document Workflow owns transitions.
    private const string LegacyWorkflowMessage = "Use Document Workflow for submission and approval decisions.";

    public Task<ApprovalResult> SubmitForApprovalAsync(Guid documentId, Guid versionId, Guid userId, string? comment = null) =>
        Task.FromResult(ApprovalResult.Invalid(LegacyWorkflowMessage));

    public Task<ApprovalResult> ApproveAsync(Guid documentId, Guid versionId, Guid managerId, string? comment = null) =>
        Task.FromResult(ApprovalResult.Invalid(LegacyWorkflowMessage));

    public Task<ApprovalResult> RejectAsync(Guid documentId, Guid versionId, Guid managerId, string reason) =>
        Task.FromResult(ApprovalResult.Invalid(LegacyWorkflowMessage));
    public async Task<object?> GetApprovalStatusAsync(Guid documentId, Guid versionId)
    {
        try
        {
            var version = await context.DocumentVersions
                .FirstOrDefaultAsync(v => v.VersionId == versionId && v.DocumentId == documentId);

            if (version == null)
                return null;

            var submittedBy = version.SubmittedById.HasValue
                ? await context.Users.FirstOrDefaultAsync(u => u.UserId == version.SubmittedById)
                : null;

            var approvedBy = version.ApprovedById.HasValue
                ? await context.Users.FirstOrDefaultAsync(u => u.UserId == version.ApprovedById)
                : null;

            return new
            {
                version.VersionId,
                version.DocumentId,
                version.VersionNumber,
                Status = version.Status,
                SubmittedBy = submittedBy?.FullName,
                SubmittedAt = version.SubmittedAt,
                ApprovedBy = approvedBy?.FullName,
                ApprovedAt = version.ApprovedAt,
                ApprovalComment = version.ApprovalComment,
                IsPending = version.Status == "pending_approval",
                IsApproved = version.Status == "released",
                IsRejected = version.Status == "rejected"
            };
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error getting approval status for version {VersionId}", versionId);
            return null;
        }
    }

    public async Task<(List<object> Items, int TotalCount)> GetPendingApprovalsAsync(Guid userId, DmsPageAccessRole role,
        AccessOverrideService access, Guid? folderId = null, int page = 1, int pageSize = 100)
    {
        try
        {
            if (!role.CanViewApprovals) return ([], 0);
            var workflow = context.ApprovalDocuments.Where(ad => ad.Status == "pending" &&
                ad.VersionId == ad.Document!.CurrentVersionId &&
                ((role.CanViewQaStage && ad.CurrentStage == "qa_review") ||
                 (role.CanViewFinalReleaseStage && ad.CurrentStage == "final_release") ||
                 (role.CanViewManagerStage && ad.CurrentStage == "manager_review" &&
                     (context.Folders.Any(f => f.FolderId == ad.Document.FolderId && f.OwnerId == userId) ||
                      context.FolderManagers.Any(m => m.FolderId == ad.Document.FolderId && m.UserId == userId))) ||
                 (role.CanViewVpApprovalStage && ad.CurrentStage == "vp_approval" &&
                     (role.BypassFolderPermissions || context.FolderVps.Any(v => v.FolderId == ad.Document.FolderId && v.UserId == userId)))));
            var query = context.Documents.Where(d => d.Status == "pending_approval" &&
                workflow.Any(ad => ad.DocumentId == d.DocumentId));

            if (folderId.HasValue)
            {
                query = query.Where(d => d.FolderId == folderId);
            }

            var candidates = await query.Select(d => new { d.DocumentId, d.FolderId }).ToListAsync();
            var visibleIds = new HashSet<Guid>();
            foreach (var candidate in candidates)
                if (await access.HasDocumentReadAccessAsync(userId, candidate.DocumentId, candidate.FolderId))
                    visibleIds.Add(candidate.DocumentId);
            query = query.Where(d => visibleIds.Contains(d.DocumentId));
            var totalCount = visibleIds.Count;

            var pending = await query
                .OrderByDescending(d => d.UpdatedAt).ThenBy(d => d.DocumentId)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(d => new
                {
                    ApprovalId = d.DocumentId,
                    d.DocumentId,
                    VersionId = d.CurrentVersionId,
                    Document = new
                    {
                        d.DocumentId,
                        Name = d.Title,
                        d.Title,
                        d.FolderId,
                        d.Status
                    },
                    d.Status,
                    ApprovalStatus = "pending",
                    SubmittedBy = d.OwnerId,
                    SubmittedByUser = d.Owner == null ? null : new
                    {
                        d.Owner.UserId,
                        d.Owner.FullName,
                        d.Owner.Email
                    },
                    SubmittedAt = d.UpdatedAt,
                    d.FolderId,
                    Comments = ""
                })
                .ToListAsync();

            return (pending.Cast<object>().ToList(), totalCount);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error getting pending approvals");
            throw;
        }
    }
}

public class ApprovalResult
{
    public bool Success { get; set; }
    public string? Message { get; set; }
    public object? Data { get; set; }
    public string? Error { get; set; }

    public static ApprovalResult Ok(object data) => new() { Success = true, Data = data };
    public static ApprovalResult NotFound(string message) => new() { Success = false, Message = message, Error = "NotFound" };
    public static ApprovalResult Invalid(string message) => new() { Success = false, Message = message, Error = "Invalid" };
    public static ApprovalResult Fail(string message) => new() { Success = false, Message = message, Error = "InternalError" };
}
