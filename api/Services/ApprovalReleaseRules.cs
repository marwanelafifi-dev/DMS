using DMS.Api.Models;

namespace DMS.Api.Services;

// Applies the shared release invariant to the reviewed current version.
// Callers authorize the stage and persist the audit and these changes together.
internal static class ApprovalReleaseRules
{
    internal static string? Apply(DmsApprovalDocument approval, DmsDocument document, DmsDocumentVersion? version, Guid userId, string? notes, DateTime now)
    {
        if (document.CurrentVersionId != approval.VersionId)
            return "The current file has changed. Refresh the workflow and review the current version before releasing it.";
        if (version == null || version.VersionId != approval.VersionId || version.DocumentId != document.DocumentId)
            return "The reviewed version is unavailable.";
        if (version.IsCheckedOut)
            return "Check in the reviewed version before releasing it.";

        version.Status = "released";
        version.ApprovedById = userId;
        version.ApprovedAt = now;
        version.ApprovalComment = notes?.Trim();
        version.UpdatedAt = now;
        document.Status = "released";
        document.UpdatedAt = now;
        approval.CurrentStage = "released";
        approval.Status = "approved";
        approval.UpdatedAt = now;
        return null;
    }
}
