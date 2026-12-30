using System.Text.Json;
using DMS.Api.Data;
using DMS.Api.Models;
using DMS.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using static DMS.Api.Services.ChangeWorkflow;

namespace DMS.Api.Controllers;

public class ChangeErrorFilterAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        if (context.Exception is not ChangeProblem e) return;
        context.Result = new ObjectResult(new { error = e.Message }) { StatusCode = e.Status };
        context.ExceptionHandled = true;
    }
}

public record ChangeFilter(string? Status = null, Guid? Department = null, string? Category = null, string? Source = null,
    string? Classification = null, Guid? Owner = null, bool? Overdue = null, bool Mine = false);
public record ChangeLinkInput(int Version, Guid TaskId);
public record HeadInput(Guid[] Users);
[ApiController, Route("api/changes"), ChangeErrorFilter]
public class ChangeRequestsController(DmsContext db, ChangeRequestService service, ChangeNotices notices, AuditService audit, MinioService objects) : BaseController
{
    private Task<ChangeActor> Actor() => service.Actor(GetCurrentUserId());

    [HttpGet("options")]
    public async Task<IActionResult> Options()
    {
        var a = await Actor();
        return Ok(new
        {
            categories = Categories,
            sources = Sources,
            departments = await db.DropdownItems.Where(d => d.ListKey == "department").OrderBy(d => d.Label).Select(d => new { id = d.ItemId, name = d.Label }).ToListAsync(),
            users = await db.Users.Where(u => u.IsActive && u.Role != null && u.Role != "No Access").OrderBy(u => u.FullName).Select(u => new { id = u.UserId, name = u.FullName }).ToListAsync(),
            heads = await db.ChangeDepartmentHeads.AsNoTracking().ToListAsync(),
            canCreate = a.Role.CanCreateChangeRequests,
            admin = a.Role.Role == "Full Access",
            managePolicy = a.Role.CanManageTaskReminderPolicy
        });
    }

    [HttpPut("departments/{id:guid}/heads")]
    public async Task<IActionResult> Heads(Guid id, HeadInput input)
    {
        var a = await Actor();
        Require(a.Role.Role == "Full Access", "Full Access required.", 403);
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT item_id FROM dms_dropdown_items WHERE item_id={id} FOR UPDATE");
        Require(await db.DropdownItems.AnyAsync(d => d.ItemId == id && d.ListKey == "department"), "Unknown department.");
        var users = input.Users.Distinct().ToArray();
        Require(await db.Users.CountAsync(u => users.Contains(u.UserId) && u.IsActive && u.Role != null && u.Role != "No Access") == users.Length, "Select active DMS users.");
        var old = await db.ChangeDepartmentHeads.Where(h => h.DepartmentId == id).ToListAsync();
        var removed = old.Where(h => !users.Contains(h.UserId)).ToList();
        var removedIds = removed.Select(h => h.UserId).ToArray();
        Require(!await (from r in db.ChangeReviews
                        join c in db.ChangeRequests on r.ChangeRequestId equals c.Id
                        where c.Stage == "heads" && r.Revision == c.Revision && r.DepartmentId == id && r.DecidedAt == null && removedIds.Contains(r.ReviewerId)
                        select r).AnyAsync(), "Finish or return the outstanding department review before removing its reviewer.", 409);
        db.ChangeDepartmentHeads.RemoveRange(removed);
        foreach (var user in users.Except(old.Select(h => h.UserId))) db.ChangeDepartmentHeads.Add(new() { DepartmentId = id, UserId = user });
        audit.StageEntry(a.Id, "CR_DEPARTMENT_HEADS", new { DepartmentId = id, From = old.Select(h => h.UserId), To = users });
        await db.SaveChangesAsync(); await tx.CommitAsync(); return Ok();
    }

    [HttpGet("policy")]
    public async Task<IActionResult> Policy() { await Actor(); return Ok(await notices.Policy()); }
    [HttpPut("policy")]
    public async Task<IActionResult> Policy(ChangeReminderPolicy policy)
    {
        var a = await Actor(); Require(a.Role.CanManageTaskReminderPolicy, "Reminder policy permission required.", 403);
        Require(policy.Valid, "Use two distinct lead times between 1 and 365 days, earliest first, and a repeat interval of 1 to 365 days.");
        var old = await notices.Policy(); var setting = await db.AppSettings.FindAsync(ChangeNotices.PolicyKey);
        if (setting == null) { setting = new() { Key = ChangeNotices.PolicyKey }; db.AppSettings.Add(setting); }
        setting.Value = JsonSerializer.Serialize(policy); setting.UpdatedAt = DateTime.UtcNow; setting.UpdatedById = a.Id;
        audit.StageEntry(a.Id, "CR_REMINDER_POLICY", new { From = old, To = policy }); await db.SaveChangesAsync(); return Ok(policy);
    }

    private IQueryable<DmsChangeRequest> Filter(ChangeActor a, ChangeFilter f, DateOnly today)
    {
        var q = service.Visible(a).AsNoTracking();
        if (f.Mine) q = q.Where(c => (c.OwnerId == a.Id || c.RequesterId == a.Id) && c.Status != "cancelled" && c.Status != "closed" && c.Status != "further_action" && c.Status != "rejected");
        if (f.Status != null) q = q.Where(c => c.Status == f.Status);
        if (f.Department.HasValue) q = q.Where(c => c.DepartmentId == f.Department);
        if (f.Category != null) q = q.Where(c => c.Category == f.Category);
        if (f.Source != null) q = q.Where(c => c.Source == f.Source);
        if (f.Classification != null) q = q.Where(c => c.Classification == f.Classification);
        if (f.Owner.HasValue) q = q.Where(c => c.OwnerId == f.Owner);
        if (f.Overdue.HasValue) q = q.Where(c => (c.Status == "approved" && c.TargetDate < today || c.Status == "implemented" && c.EvaluatedAt == null && c.ReviewDate < today) == f.Overdue);
        return q.OrderByDescending(c => c.CreatedAt);
    }

    [HttpGet]
    public async Task<IActionResult> Register([FromQuery] ChangeFilter filter, int page = 1)
    {
        var a = await Actor(); var today = await notices.Today(); var q = Filter(a, filter, today);
        var counts = await q.GroupBy(c => c.Status).Select(g => new { status = g.Key, count = g.Count() }).ToListAsync();
        var overdue = await q.CountAsync(c => c.Status == "approved" && c.TargetDate < today || c.Status == "implemented" && c.EvaluatedAt == null && c.ReviewDate < today);
        var total = counts.Sum(g => g.count);
        page = Math.Clamp(page, 1, Math.Max(1, (total + 49) / 50));
        var rows = await q.Skip((page - 1) * 50).Take(50).Select(c => new { c.Id, c.Number, c.Title, c.Status, c.Stage, c.Classification, c.DepartmentId, c.OwnerId, c.Source, c.Category, c.TargetDate, c.ReviewDate, c.Version }).ToListAsync();
        return Ok(new { rows, counts, overdue, total, page });
    }

    [HttpGet("export/{format}")]
    public async Task<IActionResult> Export(string format, [FromQuery] ChangeFilter filter)
    {
        var today = await notices.Today(); var query = Filter(await Actor(), filter, today);
        var items = await (from c in query
                           join d in db.DropdownItems on c.DepartmentId equals d.ItemId
                           join u in db.Users on c.OwnerId equals u.UserId
                           orderby c.CreatedAt descending
                           select new { c, d.Label, u.FullName }).ToListAsync();
        string[] columns = ["CR No.", "Title", "Department", "Owner", "Category", "Source", "Classification", "Status", "Awaiting", "Target date", "Review date", "Overdue"];
        var rows = items.Select(i => new string?[]{i.c.Number,i.c.Title,i.Label,i.FullName,i.c.Category,i.c.Source,i.c.Classification,i.c.Status,i.c.Stage,
            i.c.TargetDate?.ToString("yyyy-MM-dd"),i.c.ReviewDate?.ToString("yyyy-MM-dd"),Overdue(i.c,today)?"Yes":"No"}).ToList();
        return format switch
        {
            "xlsx" => File(PcarRegisterExport.Excel(rows, columns, "Change register"), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "change-register.xlsx"),
            "pdf" => File(PcarRegisterExport.Pdf(rows, columns, "Change register"), "application/pdf", "change-register.pdf"),
            _ => BadRequest()
        };
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Detail(Guid id)
    {
        var a = await Actor(); var cr = await service.Get(a, id);
        var pcars = await db.ChangePcars.Where(l => l.ChangeRequestId == id).Join(db.Tasks, l => l.TaskId, t => t.TaskId, (l, t) => t).ToListAsync();
        var links = new List<object>();
        foreach (var p in pcars) try { await service.Pcar(a, p.TaskId, false); links.Add(new { p.TaskId, p.FindingNumber, p.Title }); } catch (ChangeProblem) { }
        var attachments = await db.ChangeAttachments.Where(x => x.ChangeRequestId == id).Select(x => new { x.Id, x.FileName, x.Implementation, x.Revision, x.UploadedBy, x.CreatedAt }).ToListAsync();
        var reviews = await db.ChangeReviews.Where(r => r.ChangeRequestId == id).OrderBy(r => r.Revision).ToListAsync();
        var history = await db.AuditTrails.Where(e => e.Metadata != null && e.Metadata.RootElement.GetProperty("ChangeRequestId").GetString() == id.ToString())
            .OrderByDescending(e => e.CreatedAt).Select(e => new { e.Action, e.CreatedAt, e.UserId, e.Metadata }).ToListAsync();
        return Ok(new { cr, pcars = links, attachments, reviews, history, actions = await service.Allowed(cr, a) });
    }

    [HttpPost] public async Task<IActionResult> Create(ChangeEdit input) { var c = await service.Create(await Actor(), input); return StatusCode(201, new { c.Id, c.Number }); }
    [HttpPut("{id:guid}")] public async Task<IActionResult> Edit(Guid id, ChangeEdit input) { await service.Edit(await Actor(), id, input); return Ok(); }
    [HttpPost("{id:guid}/actions/{decision}")] public async Task<IActionResult> Decide(Guid id, string decision, ChangeDecision d) { await service.Decide(await Actor(), id, decision, d); return Ok(); }

    [HttpGet("for-pcar/{taskId:guid}")]
    public async Task<IActionResult> ForPcar(Guid taskId)
    {
        var a = await Actor(); await service.Pcar(a, taskId, false);
        return Ok(await service.Visible(a).Where(c => db.ChangePcars.Any(l => l.TaskId == taskId && l.ChangeRequestId == c.Id)).Select(c => new { c.Id, c.Number, c.Title }).ToListAsync());
    }
    [HttpPost("{id:guid}/pcars")]
    public async Task<IActionResult> Link(Guid id, ChangeLinkInput input)
    {
        var a = await Actor(); await using var tx = await db.Database.BeginTransactionAsync();
        var c = await service.Locked(a, id, input.Version); await service.Link(a, c, input.TaskId, true);
        await service.Save(a, c, "pcar_linked"); await tx.CommitAsync(); return Ok();
    }
    [HttpPost("{id:guid}/attachments")]
    public async Task<IActionResult> Upload(Guid id, IFormFile file, [FromForm] int version)
    {
        var a = await Actor(); await using var tx = await db.Database.BeginTransactionAsync(); var c = await service.Locked(a, id, version);
        var actions = await service.Allowed(c, a);
        var implementation = c.Status == "approved";
        Require(actions.Contains(implementation ? "implement" : "edit") && file.Length > 0, "Upload a nonempty file during planning or implementation.", 403);
        var key = Guid.NewGuid(); var objectKey = $"changes/{id}/{key}";
        var item = new ChangeAttachment
        {
            Id = key,
            ChangeRequestId = id,
            Revision = c.Revision,
            FileName = Path.GetFileName(file.FileName),
            ObjectKey = objectKey,
            ContentType = file.ContentType,
            Implementation = implementation,
            UploadedBy = a.Id,
            CreatedAt = DateTime.UtcNow
        };
        using var stream = file.OpenReadStream(); await objects.UploadAsync(objectKey, stream, file.ContentType);
        try { db.ChangeAttachments.Add(item); await service.Save(a, c, "attachment_uploaded", item.Id + " " + item.FileName); await tx.CommitAsync(); }
        catch { await notices.RemoveObjects([objectKey]); throw; }
        return Ok(new { item.Id });
    }
    [HttpGet("{id:guid}/attachments/{fileId:guid}")]
    public async Task<IActionResult> Download(Guid id, Guid fileId)
    {
        await service.Get(await Actor(), id);
        var f = await db.ChangeAttachments.FirstOrDefaultAsync(x => x.Id == fileId && x.ChangeRequestId == id);
        return f == null ? NotFound() : File(await objects.DownloadAsync(f.ObjectKey), "application/octet-stream", f.FileName);
    }
    [HttpDelete("{id:guid}/attachments/{fileId:guid}")]
    public async Task<IActionResult> DeleteAttachment(Guid id, Guid fileId, int version)
    {
        var a = await Actor(); await using var tx = await db.Database.BeginTransactionAsync(); var c = await service.Locked(a, id, version);
        var f = await db.ChangeAttachments.FirstOrDefaultAsync(x => x.Id == fileId && x.ChangeRequestId == id);
        if (f == null) return NotFound();
        var actions = await service.Allowed(c, a);
        Require(f.Revision == c.Revision && (f.Implementation ? actions.Contains("implement") : c.Status is "draft" or "returned" && actions.Contains("edit")), "Evidence is locked.", 403);
        db.ChangeAttachments.Remove(f); await service.Save(a, c, "attachment_deleted", f.Id + " " + f.FileName); await tx.CommitAsync();
        await notices.RemoveObjects([f.ObjectKey]); return Ok();
    }
}
