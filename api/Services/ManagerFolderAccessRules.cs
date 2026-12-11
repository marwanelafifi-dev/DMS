using DMS.Api.Models;

namespace DMS.Api.Services;

internal enum ManagerFolderDecision { Unchanged, Allow, Deny }

internal static class ManagerFolderAccessRules
{
    internal static bool AppliesTo(string action) => action is
        AccessOverrideActions.Read or AccessOverrideActions.FileRead or AccessOverrideActions.Download
        or AccessOverrideActions.DownloadForEditing or AccessOverrideActions.Write
        or AccessOverrideActions.UploadUpdatedFile or AccessOverrideActions.FileRename
        or AccessOverrideActions.FileEdit or AccessOverrideActions.FolderEdit or AccessOverrideActions.FileDelete
        or AccessOverrideActions.Delete or AccessOverrideActions.Cut
        or AccessOverrideActions.ManagePermissions or AccessOverrideActions.FileManagePermissions;

    internal static ManagerFolderDecision Decide(string action, bool assignedManager, bool hasStrongerFolderAccess)
    {
        if (!assignedManager || hasStrongerFolderAccess) return ManagerFolderDecision.Unchanged;
        return action switch
        {
            AccessOverrideActions.Delete or AccessOverrideActions.Cut or AccessOverrideActions.ManagePermissions
                or AccessOverrideActions.FileManagePermissions => ManagerFolderDecision.Deny,
            AccessOverrideActions.Read or AccessOverrideActions.FileRead or AccessOverrideActions.Download
                or AccessOverrideActions.DownloadForEditing or AccessOverrideActions.Write
                or AccessOverrideActions.UploadUpdatedFile or AccessOverrideActions.FileRename
                or AccessOverrideActions.FileEdit or AccessOverrideActions.FolderEdit or AccessOverrideActions.FileDelete
                => ManagerFolderDecision.Allow,
            _ => ManagerFolderDecision.Unchanged,
        };
    }
}
