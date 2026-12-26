using DMS.Api.Models;

namespace DMS.Api.Services;

// Applies the shared release invariant to the reviewed current version.
// Callers authorize the stage and persist the audit and these changes together.
internal static class ApprovalReleaseRules
{
    internal static string? Apply(DmsApprovalDocument approval, DmsDocument document, DmsDocumentVersion? version, Guid userId, string? notes, DateTime now)
    {
        var action = approval.IsObsoleteRequest ? "marking it obsolete" : "releasing it";
        if (document.CurrentVersionId != approval.VersionId)
            return $"The current file has changed. Refresh the workflow and review the current version before {action}.";
        if (version == null || version.VersionId != approval.VersionId || version.DocumentId != document.DocumentId)
            return "The reviewed version is unavailable.";
        if (version.IsCheckedOut)
            return $"Check in the reviewed version before {action}.";

        if (approval.IsObsoleteRequest)
        {
            if (document.Status != "released")
                return "Only a released document can be marked obsolete.";

            version.Status = "obsolete";
            version.UpdatedAt = now;
            document.Status = "obsolete";
            document.UpdatedAt = now;
            approval.CurrentStage = "obsolete";
            approval.Status = "approved";
            approval.UpdatedAt = now;
            return null;
        }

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
