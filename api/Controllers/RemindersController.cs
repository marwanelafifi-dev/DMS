using DMS.Api.Data;
using DMS.Api.Services;
using Hangfire;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DMS.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class RemindersController(ReminderService reminderService, DmsContext context, ILogger<RemindersController> logger) : BaseController
{
    // GET /api/reminders — my reminders
    [HttpGet]
    public async Task<ActionResult<object>> GetMyReminders()
    {
        try
        {
            var userId = GetCurrentUserId();
            var role = await GetPageAccessRoleAsync(context, userId);
            var reminders = await reminderService.GetUserRemindersAsync(userId, role?.CanViewAllTasks == true || role?.CanManageAllTasks == true);

            logger.LogInformation("Retrieved {Count} reminders for user {UserId}", reminders.Count, userId);

            return Ok(new { success = true, data = reminders, count = reminders.Count });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error retrieving reminders");
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // GET /api/reminders/pending — pending reminders
    [HttpGet("pending/list")]
    public async Task<ActionResult<object>> GetPendingReminders([FromQuery] int limit = 100)
    {
        try
        {
            var userId = GetCurrentUserId();
            var role = await GetPageAccessRoleAsync(context, userId);
            var pending = await reminderService.GetPendingRemindersAsync(userId, role?.CanViewAllTasks == true || role?.CanManageAllTasks == true, Math.Clamp(limit, 1, 200));

            logger.LogInformation("Retrieved {Count} pending reminders", pending.Count);

            return Ok(new { success = true, data = pending, count = pending.Count });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error retrieving pending reminders");
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // POST /api/reminders/{id}/send — send a specific reminder
    [HttpPost("{id}/send")]
    public async Task<ActionResult<object>> SendReminderManually(Guid id)
    {
        try
        {
            var userId = GetCurrentUserId();
            var role = await GetPageAccessRoleAsync(context, userId);
            var result = await reminderService.MarkReminderSentAsync(id, userId, role?.CanManageAllTasks == true);

            if (!result.Success)
            {
                return result.Error switch
                {
                    "NotFound" => NotFound(new { success = false, error = result.Message }),
                    "Invalid" => BadRequest(new { success = false, error = result.Message }),
                    _ => StatusCode(500, new { success = false, error = result.Message })
                };
            }

            return Ok(new { success = true, data = result.Data });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error sending reminder {ReminderId}", id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // POST /api/reminders/send-due — run a Hangfire scan for all due reminders
    [HttpPost("send-due")]
    public async Task<ActionResult<object>> SendDueReminders([FromServices] IBackgroundJobClient jobClient)
    {
        try
        {
            if ((await GetPageAccessRoleAsync(context, GetCurrentUserId()))?.CanManageAllTasks != true) return StatusCode(StatusCodes.Status403Forbidden);
            var queued = BackgroundJobService.EnqueueManualScan("send-reminders", () =>
                jobClient.Enqueue<ReminderService>(service => service.SendPendingRemindersAsync()));

            return Ok(new { success = true, message = queued ? "Reminder send job queued for immediate execution" : "Reminder send job already pending" });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error queueing reminder send");
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // DELETE /api/reminders/{id} — delete a reminder
    [HttpPut("{id}")]
    public async Task<ActionResult<object>> UpdateReminder(Guid id, [FromBody] UpdateReminderRequest req, [FromServices] AuditService auditService)
    {
        var userId = GetCurrentUserId();
        var role = await GetPageAccessRoleAsync(context, userId);
        var existing = await context.Reminders.AsNoTracking().FirstOrDefaultAsync(r => r.ReminderId == id);
        if (existing == null) return NotFound(new { success = false, error = "Reminder not found" });
        if (existing.RecipientId != userId && role?.CanManageAllTasks != true)
            return StatusCode(403, new { success = false, error = "You do not have permission to edit this reminder" });
        if (existing.IsSent) return Conflict(new { success = false, error = "Sent reminders cannot be edited" });
        if (req.DueDate.ToUniversalTime() <= DateTime.UtcNow)
            return BadRequest(new { success = false, error = "Choose a future date and time" });
        if (!await context.Tasks.AnyAsync(t => t.TaskId == existing.TaskId && t.Status.ToLower() != "completed" && t.Status.ToLower() != "done"))
            return BadRequest(new { success = false, error = "A completed task cannot receive a reminder" });
        var count = await context.Reminders.Where(r => r.ReminderId == id && !r.IsSent && r.DueDate == existing.DueDate && r.SentAt == existing.SentAt && r.RecipientId == existing.RecipientId && r.ReminderType == existing.ReminderType && r.Recurrence == existing.Recurrence)
            .ExecuteUpdateAsync(update => update.SetProperty(r => r.DueDate, req.DueDate.ToUniversalTime()));
        if (count == 0) return Conflict(new { success = false, error = "The reminder changed or was sent. Refresh and try again." });
        await auditService.LogAsync(userId, "REMINDER_UPDATED", new { ReminderId = id, existing.TaskId, existing.RecipientId, OldDueDate = existing.DueDate, DueDate = req.DueDate.ToUniversalTime() });
        return Ok(new { success = true });
    }

    // DELETE /api/reminders/{id} — delete a reminder
    [HttpDelete("{id}")]
    public async Task<ActionResult<object>> DeleteReminder(Guid id)
    {
        try
        {
            var userId = GetCurrentUserId();
            // Real gap found live: this endpoint had no permission check at
            // all — anyone who could see the Reminders page could delete any
            // reminder, not just their own. Now gated on a dedicated,
            // independently-grantable role flag, same pattern as the other
            // blanket capability flags.
            var pageAccessRole = await GetPageAccessRoleAsync(context, userId);
            if (pageAccessRole?.CanDeleteReminders != true)
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, error = "Your role does not have permission to delete reminders" });

            var result = await reminderService.DeleteReminderAsync(id, userId, pageAccessRole.CanManageAllTasks);

            if (!result.Success)
            {
                return result.Error switch
                {
                    "NotFound" => NotFound(new { success = false, error = result.Message }),
                    _ => StatusCode(500, new { success = false, error = result.Message })
                };
            }

            return Ok(new { success = true, data = result.Data });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error deleting reminder {ReminderId}", id);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // POST /api/reminders — create a reminder
    [HttpPost]
    public async Task<ActionResult<object>> CreateReminder([FromBody] CreateReminderRequest req)
    {
        try
        {
            var userId = GetCurrentUserId();
            var role = await GetPageAccessRoleAsync(context, userId);
            var task = await context.Tasks.AsNoTracking().FirstOrDefaultAsync(t => t.TaskId == req.TaskId);
            if (task == null || !await HttpContext.RequestServices.GetRequiredService<TaskService>().CanManageTaskAsync(task, userId, role?.CanManageAllTasks == true))
                return StatusCode(StatusCodes.Status403Forbidden);
            var result = await reminderService.CreateReminderAsync(
                req.TaskId,
                req.RecipientId,
                req.ReminderType,
                req.DueDate,
                req.Recurrence,
                GetCurrentUserId());

            if (!result.Success)
            {
                return result.Error switch
                {
                    "NotFound" => NotFound(new { success = false, error = result.Message }),
                    "Invalid" => BadRequest(new { success = false, error = result.Message }),
                    _ => StatusCode(500, new { success = false, error = result.Message })
                };
            }

            return CreatedAtAction(nameof(GetMyReminders), new { }, new { success = true, data = result.Data });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error creating reminder");
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }
}

public record CreateReminderRequest(
    Guid TaskId,
    Guid RecipientId,
    string ReminderType, // APP, EMAIL, BOTH
    DateTime DueDate,
    string Recurrence = "once"
);

public record UpdateReminderRequest(DateTime DueDate);
