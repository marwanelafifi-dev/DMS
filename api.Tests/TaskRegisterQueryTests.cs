using DMS.Api.Data;
using DMS.Api.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace DMS.Api.Tests;

public class TaskRegisterQueryTests
{
    [Fact]
    public void RegisterFiltersAndCountersTranslateForPostgres()
    {
        var options = new DbContextOptionsBuilder<DmsContext>().UseNpgsql().Options;
        using var context = new DmsContext(options);
        var register = context.Tasks.Where(task => task.TaskType != "pcar");
        var filters = new TaskRegisterFilters
        {
            Search = "Software Development", Priority = "medium", AuditStage = "preparation",
            FindingSeverity = "observation", Clause = "7.5", OwnerId = Guid.NewGuid()
        };

        var listSql = TaskService.ApplyRegisterFilters(register, filters, "done")
            .OrderBy(task => task.TaskId).Skip(10).Take(10).ToQueryString();
        var countersSql = TaskService.GetRegisterStatsQuery(register, DateTime.UtcNow.Date).ToQueryString();

        Assert.Contains("task_type", listSql);
        Assert.Contains("audit_stage", listSql);
        Assert.Contains("standard_clause", listSql);
        Assert.Contains("assigned_to_group_id", listSql);
        Assert.Contains("'completed'", listSql);
        Assert.Contains("'done'", listSql);
        Assert.Contains("LIMIT", listSql);
        Assert.Contains("count(", countersSql);
        Assert.Contains("due_date", countersSql);
        Assert.DoesNotContain("LIMIT", countersSql);
    }
}
