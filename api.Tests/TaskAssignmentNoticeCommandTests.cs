using DMS.Api.Data;
using DMS.Api.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace DMS.Api.Tests;

public class TaskAssignmentNoticeCommandTests
{
    [Fact]
    public void DeliveryRequiresAnExplicitApplyFlagAndTaskNumbers()
    {
        var actor = Guid.NewGuid();
        Assert.True(TaskAssignmentNoticeCommand.TryParse(
            ["--actor", actor.ToString(), "task-000024", "TASK-000024"], out var parsedActor, out var apply, out var numbers));
        Assert.Equal(actor, parsedActor);
        Assert.False(apply);
        Assert.Equal(["TASK-000024"], numbers);
        Assert.True(TaskAssignmentNoticeCommand.TryParse(
            ["--actor", actor.ToString(), "--apply", "TASK-000024"], out _, out apply, out _));
        Assert.True(apply);
        Assert.False(TaskAssignmentNoticeCommand.TryParse(["--actor", actor.ToString(), "--apply"], out _, out _, out _));
        Assert.False(TaskAssignmentNoticeCommand.TryParse(["--actor", actor.ToString(), "TASK-*"], out _, out _, out _));
    }

    [Fact]
    public void RecipientSelectionAndDuplicateCheckTranslateForPostgres()
    {
        var options = new DbContextOptionsBuilder<DmsContext>().UseNpgsql().Options;
        using var context = new DmsContext(options);
        var command = new TaskAssignmentNoticeCommand(context, null!, null!, null!);
        var taskId = Guid.NewGuid();
        var recipientId = Guid.NewGuid();

        var recipientsSql = command.GetRecipients(["TASK-000024"], taskId, recipientId)
            .OrderBy(row => row.TaskNumber).ThenBy(row => row.RecipientName).ToQueryString();
        var claimsSql = command.GetClaims(taskId, recipientId).ToQueryString();

        Assert.Contains("assigned_to_id", recipientsSql);
        Assert.Contains("dms_group_members", recipientsSql);
        Assert.Contains("is_active", recipientsSql);
        Assert.Contains("'in_progress'", recipientsSql);
        Assert.Contains("TASK_ASSIGNMENT_NOTICE_CLAIMED", claimsSql);
        Assert.Contains("@>", claimsSql);
    }
}
