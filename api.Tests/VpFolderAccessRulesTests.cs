using DMS.Api.Models;
using DMS.Api.Services;
using Xunit;

namespace DMS.Api.Tests;

public class VpFolderAccessRulesTests
{
    [Theory]
    [InlineData("VP", true, true)]
    [InlineData(" vp ", true, true)]
    [InlineData("VP", false, false)]
    [InlineData("Manager", true, false)]
    [InlineData(null, true, false)]
    public void Only_active_users_with_the_vp_role_can_receive_assignment_access(string? role, bool active, bool expected)
    {
        Assert.Equal(expected, VpFolderAccessRules.CanHaveAssignedAccess(new DmsUser { Role = role, IsActive = active }, Guid.NewGuid()));
    }

    [Fact]
    public void Assignment_never_grants_access_without_a_folder_or_user()
    {
        Assert.False(VpFolderAccessRules.CanHaveAssignedAccess(new DmsUser { Role = "VP", IsActive = true }, null));
        Assert.False(VpFolderAccessRules.CanHaveAssignedAccess(null, Guid.NewGuid()));
    }
}
