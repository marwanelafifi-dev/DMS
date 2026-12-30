using System.Text.Json;
using DMS.Api.Data;
using DMS.Api.Models;
using Microsoft.EntityFrameworkCore;
using static DMS.Api.Services.ChangeWorkflow;

namespace DMS.Api.Services;

public class ChangeRequestService(DmsContext db, AuditService audit, TaskService tasks, AccessOverrideService access, ChangeNotices notices)
{
    public async Task<ChangeActor> Actor(Guid id)
    {
        var role = await (from u in db.Users
                          where u.UserId == id && u.IsActive
                          join r in db.PageAccessRoles on u.Role equals r.Role
                          select r).AsNoTracking().FirstOrDefaultAsync();
        Require(role != null && role.Role != "No Access", "DMS access required.", 403);
        return new(id, role!, await db.ChangeDepartmentHeads.Where(h => h.UserId == id).Select(h => h.DepartmentId).ToArrayAsync());
    }

    public IQueryable<DmsChangeRequest> Visible(ChangeActor a)
    {
        var query = db.ChangeRequests.AsQueryable();
        if (a.Role.CanViewAllChangeRequests || a.Role.Role == "Full Access") return query;
        return query.Where(c => c.RequesterId == a.Id || c.OwnerId == a.Id || a.Departments.Contains(c.DepartmentId)
            || c.AffectedDepartmentIds.Intersect(a.Departments).Any()
            || a.Role.CanApproveMajorChanges && c.Classification == "major"
            || c.Status == "submitted" && c.Stage == "quality" && a.Role.CanReviewChangeRequests
            || c.Status == "implemented" && c.EvaluatedAt.HasValue && a.Role.CanCloseChangeRequests
            || c.Status == "submitted" && c.Stage == "heads" && db.ChangeReviews.Any(r => r.ChangeRequestId == c.Id
                && r.Revision == c.Revision && !r.DecidedAt.HasValue && r.ReviewerId == a.Id && a.Departments.Contains(r.DepartmentId)));
    }

    public async Task<DmsChangeRequest> Get(ChangeActor a, Guid id) =>
        await Visible(a).FirstOrDefaultAsync(c => c.Id == id) ?? throw new ChangeProblem(404, "Change request unavailable.");

    public async Task<DmsChangeRequest> Locked(ChangeActor a, Guid id, int version)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM dms_change_requests WHERE id={id} FOR UPDATE");
        var cr = await Get(a, id);
        Require(version == cr.Version, "This request changed. Reload it before continuing.", 409);
        return cr;
    }

    public async Task<HashSet<string>> Allowed(DmsChangeRequest c, ChangeActor a)
    {
        var pending = await db.ChangeReviews.AnyAsync(r => r.ChangeRequestId == c.Id && r.Revision == c.Revision && r.ReviewerId == a.Id
            && a.Departments.Contains(r.DepartmentId) && !r.DecidedAt.HasValue);
        return Actions(c, a, pending, await notices.Today());
    }

    public async Task ValidatePlan(ChangePlan p, ChangeActor a, bool complete, DmsChangeRequest? original = null)
    {
        var departments = await db.DropdownItems.Where(i => i.ListKey == "department").Select(i => new { i.ItemId, i.Label }).ToListAsync();
        var department = departments.Find(d => d.ItemId == p.DepartmentId);
        Require(department != null, "Select a Company Data department.");
        p.AffectedDepartmentIds = (p.AffectedDepartmentIds ?? []).Distinct().Order().ToArray();
        Require(p.AffectedDepartmentIds.All(id => departments.Any(d => d.ItemId == id)), "Unknown affected department.");
        Validate(p, IsIt(department!.Label), complete);
        Require(await db.Users.AnyAsync(u => u.UserId == p.OwnerId && u.IsActive && u.Role != null && u.Role != "No Access"), "Select an active DMS owner.");
        if (p.DocumentId.HasValue && original?.DocumentId != p.DocumentId)
        {
            var doc = await db.Documents.FindAsync(p.DocumentId.Value);
            Require(doc != null && await access.HasDocumentReadAccessAsync(a.Id, doc.DocumentId, doc.FolderId), "Select a document you can read.");
        }
        if (p.AuditRecordId.HasValue && original?.AuditRecordId != p.AuditRecordId)
            Require(await db.AuditRecords.AnyAsync(r => r.AuditRecordId == p.AuditRecordId &&
                (r.Standard == "ISO 9001:2015" && a.Role.CanViewIso9001AuditPlan || r.Standard == "ISO 27001:2022" && a.Role.CanViewIso27001Workspace)), "Select an accessible audit or management review.");
    }

    public async Task<DmsTask> Pcar(ChangeActor a, Guid id, bool edit)
    {
        var p = await db.Tasks.FirstOrDefaultAsync(t => t.TaskId == id && t.TaskType == "pcar");
        Require(p != null && a.Role.CanViewPcar && await tasks.CanViewTaskAsync(p, a.Id, a.Role.CanViewAllTasks || a.Role.CanManageAllTasks), "Finding unavailable.", 404);
        if (edit) Require(p!.Status == "open" && await tasks.CanManageTaskAsync(p, a.Id, a.Role.CanManageAllTasks), "Only an authorized responder can link this open finding.", 403);
        return p!;
    }

    public async Task Link(ChangeActor a, DmsChangeRequest c, Guid taskId, bool fromResponse)
    {
        await tasks.LockTaskAsync(taskId);
        var p = await Pcar(a, taskId, fromResponse);
        if (await db.ChangePcars.AnyAsync(l => l.TaskId == taskId && l.ChangeRequestId == c.Id)) return;
        db.ChangePcars.Add(new ChangePcar { TaskId = taskId, ChangeRequestId = c.Id });
        audit.StageEntry(a.Id, "PCAR_CHANGE_LINKED", new { TaskId = taskId, p.FindingNumber, ChangeRequestId = c.Id, c.Number });
    }

    public async Task<DmsChangeRequest> Create(ChangeActor a, ChangeEdit input)
    {
        Require(a.Role.CanCreateChangeRequests, "Creation permission required.", 403);
        await ValidatePlan(input.Plan, a, false);
        await using var tx = await db.Database.BeginTransactionAsync();
        var seq = await db.Database.SqlQuery<long>($"SELECT nextval('dms_cr_number_seq') AS \"Value\"").SingleAsync();
        var c = new DmsChangeRequest { Id = Guid.NewGuid(), Number = $"CR-{seq:D4}", RequesterId = a.Id, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        db.ChangeRequests.Add(c).CurrentValues.SetValues(input.Plan);
        if (input.PcarId.HasValue) await Link(a, c, input.PcarId.Value, input.FromResponse);
        audit.StageEntry(a.Id, "CR_CREATED", new { ChangeRequestId = c.Id, c.Number, Plan = input.Plan, c.Status });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return c;
    }

    public async Task Save(ChangeActor a, DmsChangeRequest c, string action, string? notes = null)
    {
        c.Version++;
        c.UpdatedAt = DateTime.UtcNow;
        var values = db.Entry(c).Properties.Where(p => p.Metadata.Name != nameof(c.UpdatedAt))
            .Select(p => (p.Metadata.Name, p.OriginalValue, p.CurrentValue)).ToArray();
        audit.StageEntry(a.Id, "CR_" + action.ToUpperInvariant(), new { ChangeRequestId = c.Id, c.Number, c.Revision, Notes = notes, Changes = AuditService.BuildChanges(values) });
        await db.SaveChangesAsync();
    }

    private async Task Snapshot(DmsChangeRequest c)
    {
        var plan = JsonSerializer.Serialize<ChangePlan>(c);
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO dms_cr_revisions(change_request_id,revision,snapshot) VALUES ({c.Id},{c.Revision},{plan}::jsonb) ON CONFLICT(change_request_id,revision) DO UPDATE SET snapshot=excluded.snapshot");
    }

    public async Task Edit(ChangeActor a, Guid id, ChangeEdit input)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var c = await Locked(a, id, input.Version);
        Require((await Allowed(c, a)).Contains("edit"), "Plan is not editable by this user.", 403);
        await ValidatePlan(input.Plan, a, c.Status == "approved", c);
        if (c.Status == "approved")
            Require(input.Plan.Classification == c.Classification, "Classification changes require Quality review.");
        db.Entry(c).CurrentValues.SetValues(input.Plan);
        db.ChangeTracker.DetectChanges();
        var changed = db.Entry(c).Properties.Any(p => p.IsModified);
        if (!changed && !input.PcarId.HasValue) return;
        var reapproval = changed && c.Status == "approved";
        if (reapproval)
        {
            c.Revision++;
            c.Status = "submitted";
            c.Stage = c.Classification == "major" ? "quality" : "minor";
            await Snapshot(c);
        }
        if (input.PcarId.HasValue) await Link(a, c, input.PcarId.Value, input.FromResponse);
        await Save(a, c, "edited");
        if (reapproval) await notices.Event(c, a.Id, "Approval needed for revised plan");
        await tx.CommitAsync();
    }

    public async Task Decide(ChangeActor a, Guid id, string action, ChangeDecision d)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var c = await Locked(a, id, d.Version);
        Require(action != "edit" && (await Allowed(c, a)).Contains(action), "This action is not available to you at this stage.", 403);
        if (action is "return" or "approve" or "reject" or "cancel" or "delete" or "evaluate" or "close" or "further_action")
            Require(!string.IsNullOrWhiteSpace(d.Notes), "Enter a decision reason or result.");
        switch (action)
        {
            case "submit":
                await ValidatePlan(c, a, true, c);
                if (c.FirstSubmittedAt.HasValue) c.Revision++;
                c.FirstSubmittedAt ??= DateTime.UtcNow;
                c.Status = "submitted"; c.Stage = "quality";
                await Snapshot(c);
                break;
            case "route":
                Require(d.Classification is "minor" or "major", "Quality must confirm the classification.");
                c.Classification = d.Classification!;
                c.Stage = c.Classification == "major" ? "heads" : "minor";
                if (c.Stage == "heads")
                {
                    var reviewers = d.Reviewers ?? [];
                    var departments = c.AffectedDepartmentIds.Length > 0 ? c.AffectedDepartmentIds : [c.DepartmentId];
                    Require(departments.ToHashSet().SetEquals(reviewers.Keys), "Select one head for each affected department.");
                    foreach (var pair in reviewers)
                    {
                        Require(pair.Value != c.RequesterId && await db.ChangeDepartmentHeads.AnyAsync(h => h.DepartmentId == pair.Key && h.UserId == pair.Value)
                            && await db.Users.AnyAsync(u => u.UserId == pair.Value && u.IsActive && u.Role != null && u.Role != "No Access"), "Select an independent active head for each department.");
                        db.ChangeReviews.Add(new ChangeReview { Id = Guid.NewGuid(), ChangeRequestId = c.Id, Revision = c.Revision, DepartmentId = pair.Key, ReviewerId = pair.Value });
                    }
                }
                else Require(await (from h in db.ChangeDepartmentHeads
                                    join u in db.Users on h.UserId equals u.UserId
                                    join r in db.PageAccessRoles on u.Role equals r.Role
                                    where h.DepartmentId == c.DepartmentId && h.UserId != c.RequesterId && u.IsActive && r.CanApproveMinorChanges
                                    select h).AnyAsync(), "Map an independent minor approver for this department.");
                break;
            case "review":
                var reviews = await db.ChangeReviews.Where(r => r.ChangeRequestId == id && r.Revision == c.Revision && r.DecidedAt == null).ToListAsync();
                foreach (var r in reviews.Where(r => r.ReviewerId == a.Id && a.Departments.Contains(r.DepartmentId)))
                {
                    r.DecidedAt = DateTime.UtcNow;
                    audit.StageEntry(a.Id, "CR_DEPARTMENT_REVIEWED", new { ChangeRequestId = id, c.Number,
                        c.Revision, r.DepartmentId, r.ReviewerId, Changes = AuditService.BuildChanges(("DecidedAt", null, r.DecidedAt)) });
                }
                if (reviews.All(r => r.DecidedAt.HasValue)) c.Stage = "management";
                break;
            case "return": c.Status = "returned"; c.Stage = ""; break;
            case "approve":
                await Snapshot(c);
                c.Status = "approved";
                c.Stage = "";
                break;
            case "reject": c.Status = "rejected"; c.Stage = ""; break;
            case "implement":
                Require(await db.ChangeAttachments.AnyAsync(x => x.ChangeRequestId == id && x.Implementation && x.Revision == c.Revision), "Attach implementation evidence for this revision.");
                c.Status = "implemented"; c.ImplementedAt = DateTime.UtcNow; break;
            case "evaluate":
                c.Evaluation = d.Notes!.Trim(); c.EvaluatedAt = DateTime.UtcNow; c.EvaluatedBy = a.Id; c.Stage = "confirmation"; break;
            case "close": c.Status = "closed"; c.Stage = ""; break;
            case "further_action":
                Require(d.FollowUpId.HasValue != d.FollowUpPcarId.HasValue, "Link a new CR or a P-CAR.");
                if (d.FollowUpId.HasValue) Require(await Visible(a).AnyAsync(x => x.Id == d.FollowUpId && x.Id != id && x.CreatedAt >= c.ImplementedAt && x.Status != "cancelled"), "Select a new follow-up CR.");
                if (d.FollowUpPcarId.HasValue) await Link(a, c, d.FollowUpPcarId.Value, false);
                c.FollowUpId = d.FollowUpId; c.FollowUpPcarId = d.FollowUpPcarId; c.Status = "further_action"; c.Stage = ""; break;
            case "cancel": c.Status = "cancelled"; c.Stage = ""; break;
            case "delete":
                Require(!await db.ChangeRequests.AnyAsync(x => x.FollowUpId == id), "This draft is referenced by an effectiveness decision and must be retained.", 409);
                var keys = await db.ChangeAttachments.Where(x => x.ChangeRequestId == id).Select(x => x.ObjectKey).ToListAsync();
                audit.StageEntry(a.Id, "CR_DELETED", new { ChangeRequestId = id, c.Number, Reason = d.Notes });
                db.ChangeRequests.Remove(c);
                await db.SaveChangesAsync(); await tx.CommitAsync();
                await notices.RemoveObjects(keys);
                return;
        }
        await Save(a, c, action, d.Notes);
        await notices.Event(c, a.Id, action switch { "submit" => "Submitted for Quality review", "route" => "Approval needed", "review" => "Department review recorded", "approve" => "Approved", "reject" => "Rejected", "return" => "Returned to requester", "evaluate" => "Effectiveness evaluation ready for Quality", "implement" => "Implemented", "close" => "Closed as effective", "further_action" => "Further action required", _ => "Cancelled" });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }
}
