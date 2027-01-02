using DMS.Api.Data;
using DMS.Api.Services;
using Hangfire;
using Microsoft.AspNetCore.Mvc;

namespace DMS.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class BackgroundJobsController(DmsContext context, ILogger<BackgroundJobsController> logger) : BaseController
{
    // GET /api/backgroundjobs/status — status of background jobs
    [HttpGet("status")]
    public async Task<ActionResult<object>> GetBackgroundJobStatus()
    {
        try
        {
            if ((await GetPageAccessRoleAsync(context, GetCurrentUserId()))?.BypassFolderPermissions != true) return StatusCode(StatusCodes.Status403Forbidden);
            var stats = JobStorage.Current.GetMonitoringApi().GetStatistics();

            logger.LogInformation("Retrieved background job statistics");

            return Ok(new
            {
                success = true,
                data = new
                {
                    Enqueued = stats.Enqueued,
                    Failed = stats.Failed,
                    Processing = stats.Processing,
                    Scheduled = stats.Scheduled,
                    Succeeded = stats.Succeeded,
                    Deleted = stats.Deleted,
                    Recurring = stats.Recurring,
                    TimestampUtc = DateTime.UtcNow
                }
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error retrieving background job status");
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // POST /api/backgroundjobs/run-auto-unlock — manual trigger
    [HttpPost("run-auto-unlock")]
    public async Task<ActionResult<object>> RunAutoUnlockManually([FromServices] IBackgroundJobClient jobs)
    {
        try
        {
            if ((await GetPageAccessRoleAsync(context, GetCurrentUserId()))?.BypassFolderPermissions != true) return StatusCode(StatusCodes.Status403Forbidden);
            var queued = BackgroundJobService.EnqueueManualScan("unlock", () =>
                jobs.Enqueue<BackgroundJobService>(service => service.RunAutoUnlockCheckoutsAsync()));

            return Ok(new
            {
                success = true,
                message = queued ? "Auto-unlock job queued for immediate execution" : "Auto-unlock job already pending"
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error queuing auto-unlock job");
            return StatusCode(500, new { success = false, error = ex.Message });
        }
    }

    // GET /api/backgroundjobs/dashboard-url — Hangfire dashboard link
    [HttpGet("dashboard-url")]
    public async Task<ActionResult<object>> GetDashboardUrl()
    {
        if ((await GetPageAccessRoleAsync(context, GetCurrentUserId()))?.BypassFolderPermissions != true) return StatusCode(StatusCodes.Status403Forbidden);
        return Ok(new
        {
            success = true,
            data = new
            {
                dashboardUrl = "/hangfire",
                description = "Hangfire job dashboard (read-only for now)"
            }
        });
    }
}
