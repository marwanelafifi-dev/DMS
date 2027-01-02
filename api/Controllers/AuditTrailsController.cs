using DMS.Api.Data;
using DMS.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DMS.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AuditTrailsController(DmsContext context, AuditService auditService, ILogger<AuditTrailsController> logger) : BaseController
{
    private async Task<bool> CanViewAuditTrailAsync() =>
        (await GetPageAccessRoleAsync(context, GetCurrentUserId()))?.CanViewAdminPanel == true;

    // GET /api/audittrails — list all logs (paginated)
    [HttpGet]
    public async Task<ActionResult<object>> GetAuditTrails(
        [FromQuery] Guid? userId,
        [FromQuery] string? action,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        [FromQuery] int? limit = null)
    {
        try
        {
            if (!await CanViewAuditTrailAsync()) return StatusCode(403, new { success = false, error = "Admin Panel access is required" });
            // `limit` kept for backward compatibility with existing callers — maps to a single-page request.
            if (limit.HasValue)
                pageSize = limit.Value;

            var (trails, totalCount) = await auditService.GetAuditTrailPageAsync(userId, action, page, pageSize);

            logger.LogInformation("Retrieved {Count}/{Total} audit trails (page {Page})", trails.Count, totalCount, page);

            return Ok(new
            {
                success = true,
                data = trails,
                count = trails.Count,
                page,
                pageSize,
                totalCount,
                totalPages = (int)Math.Ceiling(totalCount / (double)pageSize)
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error retrieving audit trails");
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // GET /api/audittrails/{logId} — details of a single log
    [HttpGet("{logId}")]
    public async Task<ActionResult<object>> GetAuditTrail(Guid logId)
    {
        try
        {
            if (!await CanViewAuditTrailAsync()) return StatusCode(403, new { success = false, error = "Admin Panel access is required" });
            var trail = await context.AuditTrails
                .FirstOrDefaultAsync(a => a.LogId == logId);

            if (trail == null)
                return NotFound(new { success = false, error = "Log not found" });

            logger.LogInformation("Retrieved audit trail {LogId}", logId);

            return Ok(new
            {
                success = true,
                data = new
                {
                    trail.LogId,
                    trail.UserId,
                    trail.Action,
                    Metadata = AuditService.ReadableMetadata(trail.Action, trail.Metadata),
                    trail.CreatedAt
                }
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error retrieving audit trail {LogId}", logId);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // GET /api/audittrails/user/{userId} — logs for a specific user
    [HttpGet("user/{userId}")]
    public async Task<ActionResult<object>> GetUserAuditTrails(Guid userId, [FromQuery] int limit = 100)
    {
        try
        {
            if (!await CanViewAuditTrailAsync()) return StatusCode(403, new { success = false, error = "Admin Panel access is required" });
            // Verify user exists
            var userExists = await context.Users.AnyAsync(u => u.UserId == userId);
            if (!userExists)
                return NotFound(new { success = false, error = "User not found" });

            var trails = await auditService.GetAuditTrailAsync(userId, null, limit);

            logger.LogInformation("Retrieved {Count} audit trails for user {UserId}", trails.Count, userId);

            return Ok(new { success = true, data = trails, count = trails.Count, userId });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error retrieving audit trails for user {UserId}", userId);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // GET /api/audittrails/action/{action} — logs for a specific action
    [HttpGet("action/{action}")]
    public async Task<ActionResult<object>> GetActionAuditTrails(string action, [FromQuery] int limit = 100)
    {
        try
        {
            if (!await CanViewAuditTrailAsync()) return StatusCode(403, new { success = false, error = "Admin Panel access is required" });
            if (string.IsNullOrEmpty(action))
                return BadRequest(new { success = false, error = "Action name is required" });

            var trails = await auditService.GetAuditTrailAsync(null, action, limit);

            logger.LogInformation("Retrieved {Count} audit trails for action {Action}", trails.Count, action);

            return Ok(new { success = true, data = trails, count = trails.Count, action });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error retrieving audit trails for action {Action}", action);
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }
}
