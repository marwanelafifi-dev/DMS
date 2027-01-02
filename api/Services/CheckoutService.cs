using DMS.Api.Data;
using DMS.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace DMS.Api.Services;

public class CheckoutService(DmsContext context, AuditService auditService, ILogger<CheckoutService> logger)
{
    private const int CheckoutTimeoutMinutes = 60; // Automatic unlock after 1 hour

    internal static System.Linq.Expressions.Expression<Func<DmsDocumentVersion, bool>> VersionMatches(Guid documentId, Guid versionId) =>
        version => version.DocumentId == documentId && version.VersionId == versionId;

    private Task<DmsDocumentVersion?> FindVersionAsync(Guid documentId, Guid versionId) =>
        context.DocumentVersions.FirstOrDefaultAsync(VersionMatches(documentId, versionId));

    public async Task<CheckoutResult> CheckoutAsync(Guid documentId, Guid versionId, Guid userId, string? reason = null)
    {
        try
        {
            var version = await FindVersionAsync(documentId, versionId);

            if (version == null)
                return CheckoutResult.NotFound("Version not found");

            if (version.IsCheckedOut && version.CheckedOutById != userId)
                return CheckoutResult.AlreadyCheckedOut($"Checked out by another user at {version.CheckedOutAt:g}");

            // Prevent checkout if already approved/released
            if (version.Status is "released" or "archived" or "obsolete")
                return CheckoutResult.Invalid($"Cannot checkout {version.Status} documents");

            var newCheckout = !version.IsCheckedOut;
            version.IsCheckedOut = true;
            version.CheckedOutById = userId;
            version.CheckedOutAt = DateTime.UtcNow;
            version.CheckoutReason = reason?.Trim();
            version.UpdatedAt = DateTime.UtcNow;

            context.DocumentVersions.Update(version);
            await context.SaveChangesAsync();

            await auditService.LogAsync(userId, AuditActions.DOCUMENT_CHECKOUT, new
            {
                version.VersionId,
                version.DocumentId,
                version.VersionNumber,
                reason,
                version.CheckedOutAt
            });

            logger.LogInformation("Document version {VersionId} checked out by user {UserId}", versionId, userId);

            return CheckoutResult.Ok(new
            {
                version.VersionId,
                version.DocumentId,
                version.VersionNumber,
                version.FileName,
                version.Status,
                version.CheckedOutAt,
                CheckoutTimeoutMinutes,
                UnlockAt = version.CheckedOutAt?.AddMinutes(CheckoutTimeoutMinutes)
            }, newCheckout: newCheckout);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error checking out version {VersionId}", versionId);
            return CheckoutResult.Fail(ex.Message);
        }
    }

    public async Task<CheckoutResult> CheckinAsync(Guid documentId, Guid versionId, Guid userId)
    {
        try
        {
            var version = await FindVersionAsync(documentId, versionId);

            if (version == null)
                return CheckoutResult.NotFound("Version not found");

            if (!version.IsCheckedOut)
                return CheckoutResult.Invalid("Document is not checked out");

            if (version.CheckedOutById != userId)
                return CheckoutResult.Forbidden("Only the user who checked out can check in");

            version.IsCheckedOut = false;
            version.CheckedOutById = null;
            version.CheckedOutAt = null;
            version.CheckoutReason = null;
            version.UpdatedAt = DateTime.UtcNow;

            context.DocumentVersions.Update(version);
            await context.SaveChangesAsync();

            await auditService.LogAsync(userId, AuditActions.DOCUMENT_CHECKIN, new
            {
                version.VersionId,
                version.DocumentId,
                version.VersionNumber,
                version.FileName,
                CheckedInAt = DateTime.UtcNow
            });

            logger.LogInformation("Document version {VersionId} checked in by user {UserId}", versionId, userId);

            return CheckoutResult.Ok(new
            {
                version.VersionId,
                version.DocumentId,
                version.VersionNumber,
                version.Status,
                Message = "Document checked in successfully"
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error checking in version {VersionId}", versionId);
            return CheckoutResult.Fail(ex.Message);
        }
    }

    // Unlocks a version regardless of who checked it out — gated by the
    // AdminForceUnlock permission flag in DocumentsController, not by
    // ownership like CheckinAsync.
    public async Task<CheckoutResult> ForceUnlockAsync(Guid documentId, Guid versionId, Guid adminUserId)
    {
        try
        {
            var version = await FindVersionAsync(documentId, versionId);

            if (version == null)
                return CheckoutResult.NotFound("Version not found");

            if (!version.IsCheckedOut)
                return CheckoutResult.Invalid("Document is not checked out");

            var previousOwnerId = version.CheckedOutById;

            version.IsCheckedOut = false;
            version.CheckedOutById = null;
            version.CheckedOutAt = null;
            version.CheckoutReason = null;
            version.UpdatedAt = DateTime.UtcNow;

            context.DocumentVersions.Update(version);
            await context.SaveChangesAsync();

            await auditService.LogAsync(adminUserId, AuditActions.DOCUMENT_CHECKOUT_FORCE_UNLOCKED, new
            {
                version.VersionId,
                version.DocumentId,
                version.VersionNumber,
                PreviousOwnerId = previousOwnerId,
                ForceUnlockedAt = DateTime.UtcNow
            });

            logger.LogInformation("Document version {VersionId} force-unlocked by {AdminUserId} (was checked out by {PreviousOwnerId})", versionId, adminUserId, previousOwnerId);

            return CheckoutResult.Ok(new
            {
                version.VersionId,
                version.DocumentId,
                version.VersionNumber,
                version.Status,
                Message = "Document force-unlocked successfully"
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error force-unlocking version {VersionId}", versionId);
            return CheckoutResult.Fail(ex.Message);
        }
    }

    public async Task<object?> GetCheckoutStatusAsync(Guid documentId, Guid versionId)
    {
        try
        {
            var version = await FindVersionAsync(documentId, versionId);

            if (version == null)
                return null;

            if (!version.IsCheckedOut)
                return new
                {
                    IsCheckedOut = false,
                    Message = "Document is not checked out"
                };

            var user = await context.Users
                .FirstOrDefaultAsync(u => u.UserId == version.CheckedOutById);

            var unlockAt = version.CheckedOutAt?.AddMinutes(CheckoutTimeoutMinutes);
            var isExpired = unlockAt < DateTime.UtcNow;

            return new
            {
                IsCheckedOut = true,
                CheckedOutBy = user?.FullName,
                CheckedOutByEmail = user?.Email,
                CheckedOutAt = version.CheckedOutAt,
                CheckoutReason = version.CheckoutReason,
                UnlockAt = unlockAt,
                IsExpired = isExpired,
                TimeRemaining = isExpired ? TimeSpan.Zero : (unlockAt - DateTime.UtcNow)
            };
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error getting checkout status for version {VersionId}", versionId);
            return null;
        }
    }

    public async Task<int> AutoUnlockExpiredCheckoutsAsync()
    {
        try
        {
            var expiredCheckouts = await context.DocumentVersions
                .Where(v => v.IsCheckedOut &&
                           v.CheckedOutAt != null &&
                           v.CheckedOutAt.Value.AddMinutes(CheckoutTimeoutMinutes) < DateTime.UtcNow)
                .ToListAsync();

            if (expiredCheckouts.Count == 0)
                return 0;

            foreach (var version in expiredCheckouts)
            {
                var userId = version.CheckedOutById;
                version.IsCheckedOut = false;
                version.CheckedOutById = null;
                version.CheckedOutAt = null;
                version.CheckoutReason = null;
                version.UpdatedAt = DateTime.UtcNow;

                context.DocumentVersions.Update(version);

                if (userId.HasValue)
                {
                    await auditService.LogAsync(userId.Value, AuditActions.DOCUMENT_CHECKOUT_EXPIRED, new
                    {
                        version.VersionId,
                        version.DocumentId,
                        version.VersionNumber,
                        Message = "Checkout expired (60 min timeout)"
                    });
                }
            }

            await context.SaveChangesAsync();

            logger.LogInformation("Auto-unlocked {Count} expired checkouts", expiredCheckouts.Count);
            return expiredCheckouts.Count;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error auto-unlocking expired checkouts");
            return 0;
        }
    }
}

public class CheckoutResult
{
    public bool Success { get; set; }
    public string? Message { get; set; }
    public object? Data { get; set; }
    public string? Error { get; set; }
    public bool NewCheckout { get; set; }

    public static CheckoutResult Ok(object data, bool newCheckout = false) =>
        new() { Success = true, Data = data, NewCheckout = newCheckout };
    public static CheckoutResult NotFound(string message) => new() { Success = false, Message = message, Error = "NotFound" };
    public static CheckoutResult AlreadyCheckedOut(string message) => new() { Success = false, Message = message, Error = "AlreadyCheckedOut" };
    public static CheckoutResult Invalid(string message) => new() { Success = false, Message = message, Error = "Invalid" };
    public static CheckoutResult Forbidden(string message) => new() { Success = false, Message = message, Error = "Forbidden" };
    public static CheckoutResult Fail(string message) => new() { Success = false, Message = message, Error = "InternalError" };
}
