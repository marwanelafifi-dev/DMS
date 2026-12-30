using DMS.Api.Data;
using DMS.Api.Models;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Text.Json;

namespace DMS.Api.Services;

public record ChangeDeadlinePolicy(bool Enabled = true, int FirstDays = 3, int SecondDays = 1, bool OnDate = true);
public record ChangeReminderPolicy(ChangeDeadlinePolicy Implementation, ChangeDeadlinePolicy Effectiveness, int RepeatDays = 7)
{
    public static ChangeReminderPolicy Default => new(new(), new());
    public bool Valid => RepeatDays is >= 1 and <= 365 && new[] { Implementation, Effectiveness }.All(p => p != null && p.SecondDays >= 1 && p.FirstDays > p.SecondDays && p.FirstDays <= 365);
    public static string? Stage(ChangeDeadlinePolicy p, int days, int repeat)
    {
        if (!p.Enabled) return null;
        if (days == p.FirstDays || days == p.SecondDays) return $"before-{days}";
        if (days == 0 && p.OnDate) return "due";
        return days < 0 ? $"overdue-{(-days - 1) / repeat}" : null;
    }
}

public class ChangeNotices(DmsContext db, EmailService email, MinioService objects, IConfiguration config, ILogger<ChangeNotices> log)
{
    public const string PolicyKey = "change_request_reminder_policy";
    public async Task<DateOnly> Today()
    {
        var settings = await PlatformSettingsService.LoadGeneralAsync(db);
        var now = DateTime.UtcNow;
        return DateOnly.FromDateTime(TimeZoneInfo.TryFindSystemTimeZoneById(settings.Timezone ?? "UTC", out var zone) ? TimeZoneInfo.ConvertTimeFromUtc(now, zone) : now);
    }
    public async Task<ChangeReminderPolicy> Policy()
    {
        var raw = await db.AppSettings.Where(s => s.Key == PolicyKey).Select(s => s.Value).FirstOrDefaultAsync();
        return raw == null ? ChangeReminderPolicy.Default : JsonSerializer.Deserialize<ChangeReminderPolicy>(raw) ?? ChangeReminderPolicy.Default;
    }
    private IQueryable<Guid> Quality() => from u in db.Users join r in db.PageAccessRoles on u.Role equals r.Role where u.IsActive && r.CanReviewChangeRequests select u.UserId;

    private async Task Queue(DmsChangeRequest c, Guid actor, Guid recipient, string title)
    {
        var n = new DmsNotification { NotificationId = Guid.NewGuid(), UserId = recipient, ChangeRequestId = c.Id, Title = c.Number + " - " + title, Body = c.Title, CreatedAt = DateTime.UtcNow };
        db.Notifications.Add(n);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO dms_cr_mail_queue(notification_id,actor_id) VALUES ({n.NotificationId},{actor})");
    }

    public async Task Event(DmsChangeRequest c, Guid actor, string title)
    {
        if (!await email.AreNotificationsEnabledAsync()) return;
        var recipients = new HashSet<Guid> { c.RequesterId, c.OwnerId };
        if (c.Stage == "confirmation")
            recipients.UnionWith(await (from u in db.Users join r in db.PageAccessRoles on u.Role equals r.Role where u.IsActive && r.CanCloseChangeRequests select u.UserId).ToListAsync());
        if (c.Stage == "quality" || c.Status is "closed" or "further_action" or "cancelled")
            recipients.UnionWith(await Quality().ToListAsync());
        if (c.Stage == "minor")
            recipients.UnionWith(await (from h in db.ChangeDepartmentHeads
                                        join u in db.Users on h.UserId equals u.UserId
                                        join r in db.PageAccessRoles on u.Role equals r.Role
                                        where h.DepartmentId == c.DepartmentId && h.UserId != c.RequesterId && r.CanApproveMinorChanges
                                        select h.UserId).ToListAsync());
        if (c.Stage == "heads") recipients.UnionWith(await db.ChangeReviews.Where(r => r.ChangeRequestId == c.Id && r.Revision == c.Revision && r.DecidedAt == null).Select(r => r.ReviewerId).ToListAsync());
        if (c.Stage == "management") recipients.UnionWith(await (from u in db.Users join r in db.PageAccessRoles on u.Role equals r.Role where r.CanApproveMajorChanges && u.UserId != c.RequesterId select u.UserId).ToListAsync());
        foreach (var id in await db.Users.Where(u => u.IsActive && recipients.Contains(u.UserId)).Select(u => u.UserId).ToListAsync())
            await Queue(c, actor, id, title);
    }

    public async Task Scan()
    {
        if (!await email.AreNotificationsEnabledAsync()) return;
        var policy = await Policy(); var today = await Today();
        var ids = await db.ChangeRequests.Where(c => c.Status == "approved" || c.Status == "implemented" && c.EvaluatedAt == null).Select(c => c.Id).ToListAsync();
        foreach (var id in ids)
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM dms_change_requests WHERE id={id} FOR UPDATE");
            var c = await db.ChangeRequests.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
            if (c == null || !(c.Status == "approved" || c.Status == "implemented" && c.EvaluatedAt == null)) continue;
            var implementation = c.Status == "approved";
            var deadline = implementation ? c.TargetDate : c.ReviewDate;
            if (!deadline.HasValue) continue;
            var days = deadline.Value.DayNumber - today.DayNumber;
            var kind = implementation ? "Implementation" : "Effectiveness review";
            var stage = ChangeReminderPolicy.Stage(implementation ? policy.Implementation : policy.Effectiveness, days, policy.RepeatDays);
            if (stage == null) continue;
            var recipients = new HashSet<Guid> { c.OwnerId };
            if (days < 0) recipients.UnionWith(await Quality().ToListAsync());
            foreach (var recipient in recipients)
            {
                var claimStage = days < 0 ? $"overdue-{today:yyyyMMdd}" : stage;
                var earliest = today.AddDays(-policy.RepeatDays);
                var claimed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO dms_cr_reminder_claims(change_request_id,revision,deadline,kind,stage,recipient_id,claimed_on)
                    SELECT {id},{c.Revision},{deadline.Value},{kind},{claimStage},{recipient},{today}
                    WHERE NOT EXISTS (
                        SELECT 1 FROM dms_cr_reminder_claims WHERE {days} < 0 AND change_request_id={id} AND revision={c.Revision}
                        AND deadline={deadline.Value} AND kind={kind} AND recipient_id={recipient}
                        AND stage LIKE 'overdue-%' AND claimed_on > {earliest})
                    ON CONFLICT DO NOTHING
                    """);
                if (claimed == 1) await Queue(c, c.RequesterId, recipient, kind + (days < 0 ? " overdue" : " due") + " " + deadline.Value.ToString("yyyy-MM-dd"));
            }
            await tx.CommitAsync();
        }
    }

    public async Task Deliver()
    {
        if (!await email.AreNotificationsEnabledAsync() || !await email.IsConfiguredAsync()) return;
        for (var i = 0; i < 100; i++)
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var rows = await db.Database.SqlQuery<Guid>($"SELECT notification_id AS \"Value\" FROM dms_cr_mail_queue WHERE available_at<=now() ORDER BY available_at LIMIT 1 FOR UPDATE SKIP LOCKED").ToListAsync();
            if (rows.Count == 0) break;
            var id = rows[0];
            var message = await (from item in db.Notifications join u in db.Users on item.UserId equals u.UserId where item.NotificationId == id select new { n = item, u.Email, u.IsActive }).SingleAsync();
            var n = message.n;
            var url = (config["Google:FrontendRedirectUrl"] ?? "").TrimEnd('/') + "/changes/" + n.ChangeRequestId;
            var html = EmailService.BuildBrandedHtml(WebUtility.HtmlEncode(n.Title), "#002E5C", "<p>" + WebUtility.HtmlEncode(n.Body) + "</p><a href=\"" + WebUtility.HtmlEncode(url) + "\">Open change request</a>");
            var actor = await db.Database.SqlQuery<Guid>($"SELECT actor_id AS \"Value\" FROM dms_cr_mail_queue WHERE notification_id={id}").SingleAsync();
            if (!message.IsActive || n.ChangeRequestId == null || await email.SendAsync(message.Email, n.Title, html, new EmailDeliveryAudit(actor, "change_request", n.UserId, n.ChangeRequestId)))
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM dms_cr_mail_queue WHERE notification_id={id}");
            else await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dms_cr_mail_queue SET available_at=now()+interval '15 minutes' WHERE notification_id={id}");
            await tx.CommitAsync();
        }
    }
    public async Task RemoveObjects(IEnumerable<string> keys)
    {
        foreach (var key in keys) try { await objects.DeleteAsync(key); } catch (Exception e) { log.LogWarning(e, "CR object cleanup failed for {Object}", key); }
    }
}
