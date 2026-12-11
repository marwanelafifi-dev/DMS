using DMS.Api.Models;

namespace DMS.Api.Services;

internal static class VpApprovalVisibilityRules
{
    internal static bool CanViewDetail(bool isAssignedVp, bool canMonitorAll) => isAssignedVp || canMonitorAll;

    internal static IQueryable<DmsApprovalDocument> ApplyQueueScope(
        IQueryable<DmsApprovalDocument> queue, IQueryable<DmsFolderVp> assignments, Guid userId, bool canMonitorAll) =>
        canMonitorAll ? queue : queue.Where(ad => assignments.Any(v => v.FolderId == ad.Document!.FolderId && v.UserId == userId));
}
