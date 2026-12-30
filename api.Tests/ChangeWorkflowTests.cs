using DMS.Api.Models;
using DMS.Api.Services;
using Xunit;

namespace DMS.Api.Tests;

public class ChangeWorkflowTests
{
    private readonly Guid department = Guid.NewGuid();
    private readonly Guid actor = Guid.NewGuid();
    private static readonly DateOnly Today = new(2027, 1, 15);
    private DmsChangeRequest Request(string status, string stage = "") => new()
    {
        DepartmentId = department, RequesterId = Guid.NewGuid(), OwnerId = Guid.NewGuid(), Status = status, Stage = stage, ReviewDate = Today
    };
    private HashSet<string> Allowed(DmsChangeRequest c, DmsPageAccessRole role, bool mapped = false, bool selected = false) =>
        ChangeWorkflow.Actions(c, new ChangeActor(actor, role, mapped ? [department] : []), selected, Today);

    [Theory]
    [InlineData("draft", "submit")]
    [InlineData("returned", "submit")]
    public void Submission_requires_mapped_department_and_raise_permission(string status,string action)
    {
        var c = Request(status);var role = new DmsPageAccessRole {CanRaiseChangeRequests=true};
        Assert.Contains(action, Allowed(c,role,true));
        Assert.DoesNotContain(action, Allowed(c,role));
        Assert.DoesNotContain(action, Allowed(c,new(),true));
    }

    [Theory]
    [InlineData("quality","route")]
    [InlineData("quality","return")]
    [InlineData("minor","approve")]
    [InlineData("minor","reject")]
    [InlineData("heads","review")]
    [InlineData("management","approve")]
    [InlineData("management","reject")]
    public void Review_and_decision_require_matching_authority(string stage,string action)
    {
        var c=Request("submitted",stage);
        var role=new DmsPageAccessRole{CanReviewChangeRequests=true, CanApproveMinorChanges=true,CanApproveMajorChanges=true};
        Assert.Contains(action,Allowed(c,role,true,true));
        Assert.DoesNotContain(action,Allowed(c,new()));
        if(stage!="quality"){c.RequesterId=actor;Assert.DoesNotContain(action,Allowed(c,role,true,true));}
    }

    [Fact]
    public void Only_owner_implements_and_evaluates_on_or_after_review_date()
    {
        var c=Request("approved");Assert.DoesNotContain("implement",Allowed(c,new()));c.OwnerId=actor;
        Assert.Contains("implement",Allowed(c,new()));c.Status="implemented";c.ReviewDate=Today.AddDays(1);
        Assert.DoesNotContain("evaluate",Allowed(c,new()));c.ReviewDate=Today;Assert.Contains("evaluate",Allowed(c,new()));
        Assert.DoesNotContain("close",Allowed(c,new(){CanCloseChangeRequests=true}));c.EvaluatedAt=DateTime.UtcNow;
        Assert.DoesNotContain("evaluate",Allowed(c,new()));Assert.Contains("close",Allowed(c,new(){CanCloseChangeRequests=true}));
        Assert.Contains("further_action",Allowed(c,new(){CanCloseChangeRequests=true}));
        Assert.DoesNotContain("close",Allowed(c,new()));
    }

    [Theory]
    [InlineData("draft",true)]
    [InlineData("submitted",true)]
    [InlineData("approved",true)]
    [InlineData("returned",true)]
    [InlineData("implemented",true)]
    [InlineData("closed",false)]
    [InlineData("cancelled",false)]
    [InlineData("rejected",false)]
    [InlineData("further_action",false)]
    public void Cancellation_and_permanent_deletion_have_distinct_rules(string status,bool canCancel)
    {
        var c=Request(status);var role=new DmsPageAccessRole{Role="Full Access",CanCancelChangeRequests=true};
        Assert.Equal(canCancel,Allowed(c,role).Contains("cancel"));
        Assert.Equal(status=="draft",Allowed(c,role).Contains("delete"));
        Assert.DoesNotContain("delete",Allowed(c,new(){Role="Quality",CanCancelChangeRequests=true}));
        c.FirstSubmittedAt=DateTime.UtcNow;Assert.DoesNotContain("delete",Allowed(c,role));
    }

    [Theory]
    [InlineData(3,"before-3")]
    [InlineData(1,"before-1")]
    [InlineData(0,"due")]
    [InlineData(-1,"overdue-0")]
    [InlineData(-7,"overdue-0")]
    [InlineData(-8,"overdue-1")]
    [InlineData(-15,"overdue-2")]
    [InlineData(2,null)]
    public void Both_deadlines_follow_the_configured_schedule(int days,string? expected)
    {
        Assert.Equal(expected,ChangeReminderPolicy.Stage(new(),days,7));
        Assert.Null(ChangeReminderPolicy.Stage(new(false),days,7));
    }
    [Fact]
    public void A_completed_owner_evaluation_ends_effectiveness_reminders()
    {
        var c=Request("implemented");c.ReviewDate=Today.AddDays(-1);Assert.True(ChangeWorkflow.Overdue(c,Today));
        c.EvaluatedAt=DateTime.UtcNow;Assert.False(ChangeWorkflow.Overdue(c,Today));
        Assert.Equal("overdue-1",ChangeReminderPolicy.Stage(new(),-4,3));
    }
}
