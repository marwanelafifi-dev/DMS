using DMS.Api.Models;
using DMS.Api.Services;
using Xunit;

namespace DMS.Api.Tests;

public class ManagerFolderAccessRulesTests
{
    [Theory]
    [InlineData(AccessOverrideActions.Read)]
    [InlineData(AccessOverrideActions.FileRead)]
    [InlineData(AccessOverrideActions.Download)]
    [InlineData(AccessOverrideActions.DownloadForEditing)]
    [InlineData(AccessOverrideActions.Write)]
    [InlineData(AccessOverrideActions.UploadUpdatedFile)]
    [InlineData(AccessOverrideActions.FileRename)]
    [InlineData(AccessOverrideActions.FileEdit)]
    [InlineData(AccessOverrideActions.FolderEdit)]
    [InlineData(AccessOverrideActions.FileDelete)]
    public void Assigned_manager_receives_requested_file_and_metadata_access(string action)
    {
        Assert.True(ManagerFolderAccessRules.AppliesTo(action));
        Assert.Equal(ManagerFolderDecision.Allow, ManagerFolderAccessRules.Decide(action, true, false));
    }

    [Theory]
    [InlineData(AccessOverrideActions.Delete)]
    [InlineData(AccessOverrideActions.Cut)]
    [InlineData(AccessOverrideActions.ManagePermissions)]
    [InlineData(AccessOverrideActions.FileManagePermissions)]
    public void Assigned_manager_cannot_delete_move_or_manage_permissions(string action)
    {
        Assert.True(ManagerFolderAccessRules.AppliesTo(action));
        Assert.Equal(ManagerFolderDecision.Deny, ManagerFolderAccessRules.Decide(action, true, false));
    }

    [Fact]
    public void Independent_stronger_access_and_other_users_are_not_restricted_by_manager_assignment()
    {
        Assert.Equal(ManagerFolderDecision.Unchanged, ManagerFolderAccessRules.Decide(AccessOverrideActions.Delete, true, true));
        Assert.Equal(ManagerFolderDecision.Unchanged, ManagerFolderAccessRules.Decide(AccessOverrideActions.Delete, false, false));
        Assert.Equal(ManagerFolderDecision.Unchanged, ManagerFolderAccessRules.Decide(AccessOverrideActions.CreateSubfolder, true, false));
    }
}
