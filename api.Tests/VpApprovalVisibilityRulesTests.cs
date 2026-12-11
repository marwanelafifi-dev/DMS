using DMS.Api.Models;
using DMS.Api.Services;
using DMS.Api.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace DMS.Api.Tests;

public class VpApprovalVisibilityRulesTests
{
    [Fact]
    public void Full_access_can_monitor_all_vp_items_while_other_users_only_see_assigned_folders()
    {
        var userId = Guid.NewGuid();
        var folderA = Guid.NewGuid();
        var folderB = Guid.NewGuid();
        var queue = new[] {
            new DmsApprovalDocument { Document = new DmsDocument { FolderId = folderA } },
            new DmsApprovalDocument { Document = new DmsDocument { FolderId = folderB } },
        }.AsQueryable();
        var assignments = new[] { new DmsFolderVp { UserId = userId, FolderId = folderA } }.AsQueryable();
        Assert.Equal(2, VpApprovalVisibilityRules.ApplyQueueScope(queue, assignments, userId, true).Count());
        Assert.Single(VpApprovalVisibilityRules.ApplyQueueScope(queue, assignments, userId, false));
        Assert.Empty(VpApprovalVisibilityRules.ApplyQueueScope(queue, assignments, Guid.NewGuid(), false));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void Detail_visibility_is_limited_to_assigned_vp_or_full_access(bool assigned, bool monitorAll, bool expected)
    {
        Assert.Equal(expected, VpApprovalVisibilityRules.CanViewDetail(assigned, monitorAll));
    }

    [Fact]
    public void Assigned_queue_filter_translates_to_postgresql_before_pagination()
    {
        var options = new DbContextOptionsBuilder<DmsContext>().UseNpgsql("Host=localhost;Database=dms;Username=dms;Password=not-used").Options;
        using var context = new DmsContext(options);
        var query = VpApprovalVisibilityRules.ApplyQueueScope(context.ApprovalDocuments, context.FolderVps, Guid.NewGuid(), false).Take(10);
        var sql = query.ToQueryString();
        Assert.Contains("dms_folder_vps", sql);
        Assert.Contains("LIMIT", sql);
    }
}
