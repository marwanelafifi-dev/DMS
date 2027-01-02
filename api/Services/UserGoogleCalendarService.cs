using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using DMS.Api.Data;
using DMS.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace DMS.Api.Services;

public class UserGoogleCalendarService(
    DmsContext context,
    IGoogleOAuthCalendarClient googleClient,
    AuditService auditService,
    IDataProtectionProvider protection,
    JwtTokenService sessions,
    ILogger<UserGoogleCalendarService> logger)
{
    public async Task<object> GetStatusAsync(Guid userId)
    {
        var connection = await context.UserCalendarConnections
            .FirstOrDefaultAsync(c => c.UserId == userId && c.IsActive);

        return new
        {
            Connected = connection != null,
            connection?.ConnectedAt,
            connection?.LastSyncedAt,
            connection?.LastSyncError,
            GoogleConfigured = googleClient.IsConfigured,
        };
    }

    internal static readonly TimeSpan LinkLifetime = TimeSpan.FromMinutes(10);
    private const string LinkPrefix = "calendar_oauth_state_";
    private readonly ITimeLimitedDataProtector sessionProtector =
        protection.CreateProtector("DMS.GoogleCalendar.LinkSession.v1").ToTimeLimitedDataProtector();

    private static string StateKey(string state, string cookie) =>
        LinkPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(state + "." + cookie)));

    public async Task<(GoogleCalendarResult Result, string? Cookie)> BeginLinkAsync(Guid userId, string bearer)
    {
        if (!googleClient.IsConfigured) return (GoogleCalendarResult.NotConfigured(), null);
        var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var cookie = sessionProtector.Protect(bearer, LinkLifetime);
        var now = DateTime.UtcNow;
        var expired = now.Subtract(LinkLifetime);
        await context.AppSettings.Where(s => s.Key.StartsWith(LinkPrefix) && s.UpdatedAt <= expired).ExecuteDeleteAsync();
        context.AppSettings.Add(new DmsAppSetting { Key = StateKey(state, cookie), Value = "", UpdatedAt = now, UpdatedById = userId });
        await context.SaveChangesAsync();
        return (GoogleCalendarResult.Ok(new { authUrl = googleClient.BuildAuthorizationUrl(state) }), cookie);
    }

    public async Task<GoogleCalendarResult> HandleCallbackAsync(string state, string? cookie, string code)
    {
        if (state.Length != 64 || !state.All(Uri.IsHexDigit) || string.IsNullOrEmpty(cookie))
            return GoogleCalendarResult.Invalid("Invalid OAuth state");
        string bearer;
        try { bearer = sessionProtector.Unprotect(cookie); }
        catch (CryptographicException) { return GoogleCalendarResult.Invalid("Expired or invalid calendar session"); }
        if (await sessions.ValidateTokenAndGetUserIdAsync(bearer) is not Guid userId)
            return GoogleCalendarResult.Invalid("Expired or invalid calendar session");

        var key = StateKey(state, cookie);
        var cutoff = DateTime.UtcNow.Subtract(LinkLifetime);
        var consumed = await context.AppSettings.Where(s => s.Key == key && s.UpdatedById == userId && s.UpdatedAt > cutoff)
            .ExecuteDeleteAsync();
        if (consumed != 1 || !await context.Users.AnyAsync(u => u.UserId == userId && u.IsActive))
            return GoogleCalendarResult.Invalid("Expired or invalid calendar session");

        try
        {
            var tokens = await googleClient.ExchangeCodeForTokensAsync(code);

            var connection = await context.UserCalendarConnections.FirstOrDefaultAsync(c => c.UserId == userId);
            if (connection == null)
            {
                connection = new DmsUserCalendarConnection
                {
                    ConnectionId = Guid.NewGuid(),
                    UserId = userId,
                    ConnectedAt = DateTime.UtcNow,
                };
                context.UserCalendarConnections.Add(connection);
            }

            var protector = IntegrationSecrets.CalendarProtector(protection, userId);
            connection.AccessToken = IntegrationSecrets.Protect(protector.CreateProtector("access"), tokens.AccessToken)!;
            connection.RefreshToken = IntegrationSecrets.Protect(protector.CreateProtector("refresh"), tokens.RefreshToken)!;
            connection.TokenExpiresAt = tokens.ExpiresAtUtc;
            connection.IsActive = true;
            connection.LastSyncError = null;

            await context.SaveChangesAsync();
            await auditService.LogAsync(userId, AuditActions.GOOGLE_CALENDAR_CONNECTED, new { userId });

            logger.LogInformation("User {UserId} connected their Google Calendar", userId);
            return GoogleCalendarResult.Ok(new { connected = true });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Google Calendar OAuth callback failed for user {UserId}", userId);
            return GoogleCalendarResult.Fail(ex.Message);
        }
    }

    public async Task<GoogleCalendarResult> DisconnectAsync(Guid userId)
    {
        var connection = await context.UserCalendarConnections.FirstOrDefaultAsync(c => c.UserId == userId);
        if (connection == null)
            return GoogleCalendarResult.NotFound("No calendar connection to remove");

        context.UserCalendarConnections.Remove(connection);
        await context.SaveChangesAsync();
        await auditService.LogAsync(userId, AuditActions.GOOGLE_CALENDAR_DISCONNECTED, new { userId });

        logger.LogInformation("User {UserId} disconnected their Google Calendar", userId);
        return GoogleCalendarResult.Ok(new { connected = false });
    }

    // Pushes every upcoming audit event into this one user's Google Calendar,
    // creating new entries or updating ones already synced. Called by the
    // "Sync Now" button and by the daily 6 AM Hangfire sweep.
    public async Task<GoogleCalendarResult> SyncUserAsync(Guid userId)
    {
        var connection = await context.UserCalendarConnections.FirstOrDefaultAsync(c => c.UserId == userId && c.IsActive);
        if (connection == null)
            return GoogleCalendarResult.NotFound("Google Calendar is not connected for this user");

        if (!googleClient.IsConfigured)
        {
            connection.LastSyncError = "Google Calendar sync is not configured on the server";
            await context.SaveChangesAsync();
            return GoogleCalendarResult.NotConfigured();
        }

        try
        {
            var accessToken = await EnsureFreshAccessTokenAsync(connection);

            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var upcomingEvents = await context.AuditCalendarEvents
                .Where(e => e.EventDate >= today)
                .ToListAsync();

            var existingSyncs = await context.UserCalendarEventSyncs
                .Where(s => s.UserId == userId)
                .ToDictionaryAsync(s => s.EventId);

            var pushed = 0;
            var errors = new List<string>();

            foreach (var auditEvent in upcomingEvents)
            {
                try
                {
                    existingSyncs.TryGetValue(auditEvent.EventId, out var existingSync);
                    var googleEventId = await googleClient.UpsertEventAsync(
                        accessToken, existingSync?.GoogleEventId, auditEvent.Title, auditEvent.EventDate, auditEvent.Notes);

                    if (existingSync != null)
                    {
                        existingSync.GoogleEventId = googleEventId;
                        existingSync.SyncedAt = DateTime.UtcNow;
                    }
                    else
                    {
                        context.UserCalendarEventSyncs.Add(new DmsUserCalendarEventSync
                        {
                            SyncId = Guid.NewGuid(),
                            UserId = userId,
                            EventId = auditEvent.EventId,
                            GoogleEventId = googleEventId,
                            SyncedAt = DateTime.UtcNow,
                        });
                    }
                    pushed++;
                }
                catch (Exception ex)
                {
                    errors.Add($"{auditEvent.Title}: {ex.Message}");
                    logger.LogWarning(ex, "Failed to sync audit event {EventId} for user {UserId}", auditEvent.EventId, userId);
                }
            }

            connection.LastSyncedAt = DateTime.UtcNow;
            connection.LastSyncError = errors.Count > 0 ? string.Join("; ", errors) : null;
            await context.SaveChangesAsync();

            await auditService.LogAsync(userId, AuditActions.GOOGLE_CALENDAR_SYNCED, new
            {
                userId,
                Pushed = pushed,
                Failed = errors.Count,
                SyncedAt = connection.LastSyncedAt,
            });

            logger.LogInformation("Synced {Pushed} audit events to user {UserId}'s Google Calendar ({Failed} failed)", pushed, userId, errors.Count);
            return GoogleCalendarResult.Ok(new { pushed, failed = errors.Count, errors });
        }
        catch (Exception ex)
        {
            connection.LastSyncError = ex.Message;
            await context.SaveChangesAsync();
            logger.LogError(ex, "Google Calendar sync failed for user {UserId}", userId);
            return GoogleCalendarResult.Fail(ex.Message);
        }
    }

    // Used by the daily Hangfire job to sweep every connected user. Failures for
    // one user (expired refresh token, revoked access, etc.) don't stop the rest.
    public async Task SyncAllActiveUsersAsync()
    {
        var userIds = await context.UserCalendarConnections
            .Where(c => c.IsActive)
            .Select(c => c.UserId)
            .ToListAsync();

        logger.LogInformation("Starting daily Google Calendar sync for {Count} connected users", userIds.Count);

        var succeeded = 0;
        foreach (var userId in userIds)
        {
            var result = await SyncUserAsync(userId);
            if (result.Success) succeeded++;
        }

        logger.LogInformation("Daily Google Calendar sync complete: {Succeeded}/{Total} users synced", succeeded, userIds.Count);
    }

    // Read-only pull for the personal "My Google Calendar" view — never
    // persisted, fetched live every time so it's always current. [timeMinUtc,
    // timeMaxUtc) lets the frontend browse any month, like a real calendar.
    public async Task<GoogleCalendarResult> GetEventsAsync(Guid userId, DateTime timeMinUtc, DateTime timeMaxUtc)
    {
        var events = await TryGetEventsAsync(userId, timeMinUtc, timeMaxUtc);
        if (events == null)
        {
            var connectionExists = await context.UserCalendarConnections.AnyAsync(c => c.UserId == userId && c.IsActive);
            if (!connectionExists)
                return GoogleCalendarResult.NotFound("Google Calendar is not connected for this user");
            if (!googleClient.IsConfigured)
                return GoogleCalendarResult.NotConfigured();
            return GoogleCalendarResult.Fail("Failed to fetch Google Calendar events");
        }

        return GoogleCalendarResult.Ok(new { events });
    }

    // Typed variant for internal callers (e.g. GoogleMeetingReminderService)
    // that need the list itself rather than the HTTP-shaped GoogleCalendarResult
    // wrapper. Returns null on any failure — not connected, not configured, or
    // a real API error — since the reminder scanner just needs to skip a user
    // it can't currently reach, not surface why.
    public async Task<List<GoogleCalendarEventSummary>?> TryGetEventsAsync(Guid userId, DateTime timeMinUtc, DateTime timeMaxUtc)
    {
        var connection = await context.UserCalendarConnections.FirstOrDefaultAsync(c => c.UserId == userId && c.IsActive);
        if (connection == null || !googleClient.IsConfigured)
            return null;

        try
        {
            var accessToken = await EnsureFreshAccessTokenAsync(connection);
            var events = await googleClient.ListEventsAsync(accessToken, timeMinUtc, timeMaxUtc);
            await context.SaveChangesAsync(); // persist any refreshed token from EnsureFreshAccessTokenAsync
            return events;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to fetch Google Calendar events for user {UserId}", userId);
            return null;
        }
    }

    private async Task<string> EnsureFreshAccessTokenAsync(DmsUserCalendarConnection connection)
    {
        var protector = IntegrationSecrets.CalendarProtector(protection, connection.UserId);
        if (connection.TokenExpiresAt > DateTime.UtcNow.AddMinutes(2))
            return IntegrationSecrets.Read(protector.CreateProtector("access"), connection.AccessToken)!;

        var refreshed = await googleClient.RefreshAccessTokenAsync(IntegrationSecrets.Read(protector.CreateProtector("refresh"), connection.RefreshToken)!);
        connection.AccessToken = IntegrationSecrets.Protect(protector.CreateProtector("access"), refreshed.AccessToken)!;
        connection.TokenExpiresAt = refreshed.ExpiresAtUtc;
        // Google does not always return a new refresh token on refresh — keep the
        // existing one unless a new one was actually issued.
        if (!string.IsNullOrEmpty(refreshed.RefreshToken))
            connection.RefreshToken = IntegrationSecrets.Protect(protector.CreateProtector("refresh"), refreshed.RefreshToken)!;

        return refreshed.AccessToken;
    }
}

public class GoogleCalendarResult
{
    public bool Success { get; set; }
    public string? Message { get; set; }
    public object? Data { get; set; }
    public string? Error { get; set; }

    public static GoogleCalendarResult Ok(object data) => new() { Success = true, Data = data };
    public static GoogleCalendarResult NotFound(string message) => new() { Success = false, Message = message, Error = "NotFound" };
    public static GoogleCalendarResult Invalid(string message) => new() { Success = false, Message = message, Error = "Invalid" };
    public static GoogleCalendarResult Fail(string message) => new() { Success = false, Message = message, Error = "InternalError" };
    public static GoogleCalendarResult NotConfigured() => new() { Success = false, Message = "Google Calendar sync is not configured on the server yet", Error = "NotConfigured" };
}
