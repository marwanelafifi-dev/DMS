using DMS.Api.Models;

namespace DMS.Api.Services;

public record ChangeActor(Guid Id, DmsPageAccessRole Role, Guid[] Departments);
public record ChangeDecision(int Version, string? Notes = null, string? Classification = null,
    Dictionary<Guid, Guid>? Reviewers = null, Guid? FollowUpId = null, Guid? FollowUpPcarId = null);
public record ChangeEdit(int Version, ChangePlan Plan, Guid? PcarId = null, bool FromResponse = false);
public sealed class ChangeProblem(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public static class ChangeWorkflow
{
    public static readonly string[] Categories = ["strategy_objectives", "process_procedure", "organization_roles", "resources_facilities", "business_tools_systems", "supplier_outsourcing", "legal_customer_requirement", "other"];
    public static readonly string[] Sources = ["objective", "organizational_context", "management_review", "pcar", "risk", "legal_customer", "improvement_idea", "other"];
    public static bool Active(string status) => status is "draft" or "submitted" or "returned" or "approved" or "implemented";
    public static bool Overdue(DmsChangeRequest cr, DateOnly today) =>
        cr.Status == "approved" && cr.TargetDate < today || cr.Status == "implemented" && cr.EvaluatedAt == null && cr.ReviewDate < today;
    public static bool IsIt(string department) => department.Trim().ToUpperInvariant() is "IT" or "INFORMATION TECHNOLOGY";

    public static void Require(bool condition, string message, int status = 400)
    {
        if (!condition) throw new ChangeProblem(status, message);
    }

    public static void Validate(ChangePlan p, bool isIt, bool complete)
    {
        Require(!string.IsNullOrWhiteSpace(p.Title) && p.OwnerId != Guid.Empty && p.DepartmentId != Guid.Empty, "Enter a title, department and one owner.");
        Require(!(p.ProductDesign || isIt) || !string.IsNullOrWhiteSpace(p.ExternalReference), "Enter the SolarWinds change or Arena ECR/ECO reference.");
        Require(p.Category == "" || Categories.Contains(p.Category), "Select a valid category.");
        Require(p.Source == "" || Sources.Contains(p.Source), "Select a valid source.");
        Require(p.Classification is "" or "minor" or "major", "Select Minor or Major.");
        if (!complete) return;
        string[] required = [p.Category, p.Source, p.Classification, p.PurposeBenefit, p.Description, p.AffectedProcesses, p.AffectedDocuments, p.AffectedSystems, p.AffectedCustomers, p.AffectedSuppliers, p.ConsequencesRisks, p.RiskRegisterReference, p.QmsIntegrity, p.ResourcesInformation, p.ResponsibilitiesAuthorities, p.CommunicationTraining, p.ImplementationPlan, p.EffectivenessCriteria];
        Require(required.All(value => !string.IsNullOrWhiteSpace(value)), "Complete every planning field, including the risk register reference.");
        Require(p.NoOtherDepartments != (p.AffectedDepartmentIds.Length > 0), "Select affected departments or confirm there are no other affected departments.");
        Require(p.TargetDate.HasValue && p.ReviewDate >= p.TargetDate, "Select a target date and an effectiveness review date on or after it.");
    }

    public static HashSet<string> Actions(DmsChangeRequest cr, ChangeActor actor, bool pendingReview, DateOnly today)
    {
        var actions = new HashSet<string>();
        var head = actor.Departments.Contains(cr.DepartmentId);
        var requester = actor.Id == cr.RequesterId;
        var owner = actor.Id == cr.OwnerId;
        var role = actor.Role;
        if (cr.Status is "draft" or "returned")
        {
            if (requester || owner || head && role.CanRaiseChangeRequests) actions.Add("edit");
            if (head && role.CanRaiseChangeRequests) actions.Add("submit");
        }
        if (cr.Status == "submitted")
        {
            if (role.CanReviewChangeRequests) actions.Add("return");
            if (cr.Stage == "quality" && role.CanReviewChangeRequests) actions.Add("route");
            if (!requester && cr.Stage == "heads" && pendingReview) actions.UnionWith(["review", "return"]);
            if (!requester && (cr.Stage == "minor" && head && role.CanApproveMinorChanges || cr.Stage == "management" && role.CanApproveMajorChanges))
                actions.UnionWith(["approve", "reject"]);
        }
        if (cr.Status == "approved")
        {
            if (requester || owner || head && role.CanRaiseChangeRequests) actions.Add("edit");
            if (owner) actions.Add("implement");
        }
        if (cr.Status == "implemented")
        {
            if (owner && !cr.EvaluatedAt.HasValue && today >= cr.ReviewDate) actions.Add("evaluate");
            if (cr.EvaluatedAt.HasValue && role.CanCloseChangeRequests) actions.UnionWith(["close", "further_action"]);
        }
        if (Active(cr.Status) && role.CanCancelChangeRequests) actions.Add("cancel");
        if (cr.Status == "draft" && !cr.FirstSubmittedAt.HasValue && role.Role == "Full Access") actions.Add("delete");
        return actions;
    }
}
