using System.Text.Json;
using DMS.Api.Data;
using DMS.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace DMS.Api.Services;

internal sealed class TaskAssignmentNoticeCommand(DmsContext context, AuditService auditService,
    NotificationService notificationService, EmailService emailService)
{
    private const string ClaimAction = "TASK_ASSIGNMENT_NOTICE_CLAIMED";
    private const string AuditSource = "task_assignment_recovery";

    internal async Task<int> RunAsync(string[] args, TextWriter output)
    {
        if (!TryParse(args, out var actorId, out var apply, out var numbers))
        {
            await output.WriteLineAsync("Usage: notify-task-assignees --actor <Full Access user UUID> [--apply] TASK-000024 [TASK-000025 ...]");
            return 2;
        }

        var actorExists = await (
            from user in context.Users.AsNoTracking()
            join role in context.PageAccessRoles.AsNoTracking() on user.Role equals role.Role
            where user.UserId == actorId && user.IsActive && role.BypassFolderPermissions
            select user.UserId
        ).AnyAsync();
        if (!actorExists)
        {
            await output.WriteLineAsync("The actor must be an active DMS user with Full Access.");
            return 2;
        }

        var tasks = await context.Tasks.AsNoTracking()
            .Where(task => task.TaskType != "pcar" && task.TaskNumber != null && numbers.Contains(task.TaskNumber))
            .Select(task => new { task.TaskNumber, task.Status })
            .ToListAsync();
        var missing = numbers.Except(tasks.Select(task => task.TaskNumber)).ToArray();
        if (missing.Length > 0)
        {
            await output.WriteLineAsync($"Tasks not found: {string.Join(", ", missing)}");
            return 2;
        }

        var deliveryEnabled = await emailService.AreNotificationsEnabledAsync();
        await output.WriteLineAsync($"Global Notification Delivery: {(deliveryEnabled ? "On" : "Off")}");
        await output.WriteLineAsync($"Email configured: {(await emailService.IsConfiguredAsync() ? "Yes" : "No")}");
        if (apply && !deliveryEnabled)
        {
            await output.WriteLineAsync("Turn on Global Notification Delivery before applying.");
            return 2;
        }

        var recipients = await GetRecipients(numbers)
            .OrderBy(row => row.TaskNumber)
            .ThenBy(row => row.RecipientName)
            .ThenBy(row => row.RecipientId)
            .ToListAsync();
        foreach (var task in tasks.Where(task => recipients.All(row => row.TaskNumber != task.TaskNumber)))
            await output.WriteLineAsync($"{task.TaskNumber}: skipped ({task.Status}; no eligible assignees)");

        var attempted = 0;
        var inAppSent = 0;
        var emailSent = 0;
        var failures = 0;
        foreach (var recipient in recipients)
        {
            var label = $"{recipient.TaskNumber} | {recipient.RecipientName} | {recipient.TaskTitle}";
            if (!apply)
            {
                var claimed = await HasClaimAsync(recipient);
                await output.WriteLineAsync($"{label} | {(claimed ? "Already attempted" : "Ready")}");
                continue;
            }

            if (!await emailService.AreNotificationsEnabledAsync())
            {
                await output.WriteLineAsync("Global Notification Delivery was turned off. Stopping the batch.");
                failures++;
                break;
            }
            if (!await TryClaimAsync(numbers, recipient, actorId))
            {
                await output.WriteLineAsync($"{label} | Skipped: already attempted or assignment changed");
                continue;
            }

            attempted++;
            var (inApp, email) = await notificationService.NotifyWithDeliveryResultAsync(
                recipient.RecipientId, actorId, "Task assignment notification", recipient.TaskDescription, taskId: recipient.TaskId,
                includeActor: true, deliveryAudit: new EmailDeliveryAudit(actorId, AuditSource, recipient.RecipientId, recipient.TaskId));
            if (inApp) inAppSent++;
            if (email) emailSent++;
            if (!inApp && !email) failures++;
            await output.WriteLineAsync($"{label} | In-app: {(inApp ? "created" : "not created")} | Email: {(email ? "accepted by SMTP" : "not sent")}");
        }

        await output.WriteLineAsync(apply
            ? $"Attempted: {attempted}. In-app created: {inAppSent}. Emails accepted by SMTP: {emailSent}."
            : $"Preview only. Selected task-recipient pairs: {recipients.Count}.");
        return failures == 0 ? 0 : 1;
    }

    internal IQueryable<Recipient> GetRecipients(string[] numbers, Guid? taskId = null, Guid? recipientId = null) =>
        from task in context.Tasks.AsNoTracking()
        where task.TaskType != "pcar" && task.TaskNumber != null && numbers.Contains(task.TaskNumber)
            && (task.Status == "open" || task.Status == "in_progress")
            && (!taskId.HasValue || task.TaskId == taskId.Value)
        from user in context.Users.AsNoTracking()
        where user.IsActive && (!recipientId.HasValue || user.UserId == recipientId.Value)
            && (task.AssignedToId == user.UserId || (task.AssignedToGroupId.HasValue && context.GroupMembers.Any(member =>
                member.GroupId == task.AssignedToGroupId && member.UserId == user.UserId)))
            && (user.Role == null || user.Role.ToLower() != "auditor" || user.UserId == task.ManagerId)
        select new Recipient
        {
            TaskId = task.TaskId, TaskNumber = task.TaskNumber!, TaskTitle = task.Title,
            TaskDescription = task.Description, RecipientId = user.UserId, RecipientName = user.FullName,
        };

    private async Task<bool> TryClaimAsync(string[] numbers, Recipient recipient, Guid actorId)
    {
        await using var transaction = await context.Database.BeginTransactionAsync();
        // Serialize the short claim transaction. Delivery happens after commit.
        await context.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(1699375329)");
        if (await HasClaimAsync(recipient) || !await GetRecipients(numbers, recipient.TaskId, recipient.RecipientId).AnyAsync())
            return false;

        await auditService.LogAsync(actorId, ClaimAction, new
        {
            recipient.TaskId, recipient.TaskNumber, recipient.RecipientId, Source = AuditSource
        });
        await transaction.CommitAsync();
        return true;
    }

    private Task<bool> HasClaimAsync(Recipient recipient) => GetClaims(recipient.TaskId, recipient.RecipientId).AnyAsync();

    internal IQueryable<DmsAuditTrail> GetClaims(Guid taskId, Guid recipientId)
    {
        var key = JsonSerializer.Serialize(new { TaskId = taskId, RecipientId = recipientId, Source = AuditSource });
        return context.AuditTrails.Where(entry => entry.Action == ClaimAction
            && entry.Metadata != null && EF.Functions.JsonContains(entry.Metadata, key));
    }

    internal static bool TryParse(string[] args, out Guid actorId, out bool apply, out string[] numbers)
    {
        actorId = Guid.Empty;
        apply = false;
        numbers = [];
        if (args.Length < 3 || args[0] != "--actor" || !Guid.TryParse(args[1], out actorId) || actorId == Guid.Empty)
            return false;

        apply = args[2] == "--apply";
        numbers = args[(apply ? 3 : 2)..].Select(value => value.ToUpperInvariant()).Distinct().ToArray();
        return numbers.Length > 0 && numbers.All(number =>
            number.StartsWith("TASK-", StringComparison.Ordinal) && number.Length > 5 && number[5..].All(char.IsAsciiDigit));
    }

    internal sealed class Recipient
    {
        public Guid TaskId { get; init; }
        public required string TaskNumber { get; init; }
        public required string TaskTitle { get; init; }
        public string? TaskDescription { get; init; }
        public Guid RecipientId { get; init; }
        public required string RecipientName { get; init; }
    }
}
