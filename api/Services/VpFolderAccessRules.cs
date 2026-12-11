using DMS.Api.Models;

namespace DMS.Api.Services;

internal static class VpFolderAccessRules
{
    // The assignment lookup must always be scoped to a real folder and an
    // active VP. Other users retain only their independent permissions.
    internal static bool CanHaveAssignedAccess(DmsUser? user, Guid? folderId) =>
        folderId.HasValue && user?.IsActive == true
        && string.Equals(user.Role?.Trim(), "VP", StringComparison.OrdinalIgnoreCase);
}
