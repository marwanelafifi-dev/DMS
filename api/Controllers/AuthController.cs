using System.Text.Json;
using DMS.Api.Data;
using DMS.Api.Models;
using DMS.Api.Services;
using Google.Apis.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static DMS.Api.Services.AuditActions;

namespace DMS.Api.Controllers;

[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/auth")]
public class AuthController(DmsContext context, JwtTokenService jwtTokenService, AuditService auditService, IConfiguration configuration, UserGoogleCalendarService calendarService, ILogger<AuthController> logger) : BaseController
{
    // Only Google accounts on this Workspace domain may sign in — enforced
    // server-side (never trust the client) against the verified token's email.
    private const string AllowedGoogleDomain = "si-ware.com";

    internal static bool IsWorkspaceIdentity(bool verified, string email, string? hostedDomain) =>
        verified && string.Equals(hostedDomain, AllowedGoogleDomain, StringComparison.OrdinalIgnoreCase)
        && email.EndsWith($"@{AllowedGoogleDomain}", StringComparison.OrdinalIgnoreCase);

    internal static bool AllowsLocalPassword(DmsUser user) =>
        user.UserId == AdminBootstrap.UserId || string.IsNullOrEmpty(user.SsoSubject);

    // Must match TOKEN_STORAGE_KEY in web/src/utils/api.ts — this is the
    // localStorage key the SPA reads its bearer token from on every request.
    private const string SessionTokenStorageKey = "dms_session_token";

    // POST /api/auth/login — local email+password login. Google-SSO-only
    // accounts (no PasswordHash set) can't use this until real Google OAuth
    // login is wired up — see CLAUDE.md for that follow-up.
    [HttpPost("login")]
    public async Task<ActionResult<object>> Login([FromBody] LoginRequest req)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(req.Email) || string.IsNullOrWhiteSpace(req.Password))
                return BadRequest(new { success = false, error = "Email and password are required" });

            var email = req.Email.Trim().ToLowerInvariant();
            if (!await PasswordLoginLimit.AllowAsync(context, email, HttpContext.Connection.RemoteIpAddress?.ToString() ?? "local"))
            {
                Response.Headers.RetryAfter = "300";
                return StatusCode(StatusCodes.Status429TooManyRequests, new { success = false, error = "Too many sign-in attempts. Try again in five minutes." });
            }
            var user = await context.Users.FirstOrDefaultAsync(u => u.Email == email);

            if (user == null || !AllowsLocalPassword(user) || string.IsNullOrEmpty(user.PasswordHash) || !PasswordHasher.Verify(req.Password, user.PasswordHash))
            {
                logger.LogWarning("Failed login attempt for {Email}", req.Email);
                return Unauthorized(new { success = false, error = "Invalid email or password" });
            }

            if (!user.IsActive)
                return Unauthorized(new { success = false, error = "This account has been deactivated" });

            var policy = await PlatformSettingsService.LoadSecurityAsync(context);
            if (policy.PasswordExpiry && JwtTokenService.PasswordExpired(user.PasswordChangedAt, DateTime.UtcNow))
                return Unauthorized(new { success = false, error = "Password expired. Contact your DMS administrator to reset it." });

            var maintenanceBlock = await GetMaintenanceBlockMessageAsync(user);
            if (maintenanceBlock != null)
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new { success = false, error = maintenanceBlock });

            var now = DateTime.UtcNow;
            user.LastLoginAt = now;
            user.LastHeartbeatAt = now;
            await context.SaveChangesAsync();

            var token = await jwtTokenService.IssueAsync(context, user, localPassword: true);

            await auditService.LogAsync(user.UserId, USER_LOGIN, new { user.UserId, user.Email, LoggedInAt = now });
            await TriggerCalendarSyncIfEnabledAsync(user.UserId);

            return Ok(new
            {
                success = true,
                data = new
                {
                    token,
                    user = new { user.UserId, user.Email, user.FullName, user.IsActive, user.AvatarUrl, user.Role },
                },
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error during login");
            return StatusCode(500, new { success = false, error = "The authentication request could not be completed." });
        }
    }

    // While Maintenance Mode is on, only a Full Access role may log in —
    // returns the rejection message, or null if this user is allowed through.
    private async Task<string?> GetMaintenanceBlockMessageAsync(DmsUser user)
    {
        var maintenance = await SystemControlsService.LoadMaintenanceModeAsync(context);
        if (!maintenance.Enabled)
            return null;

        var pageAccessRole = await GetPageAccessRoleAsync(context, user.UserId);
        if (pageAccessRole?.BypassFolderPermissions == true) return null;

        // The admin's own free-text message (shown as an informational banner
        // elsewhere, e.g. the Login page header) is left exactly as configured
        // there — this appends an actionable instruction only to the message
        // actually shown when a login attempt is rejected, so someone hitting
        // this wall knows what to do next regardless of what the admin typed.
        return $"{maintenance.Message} Contact your system administrator.";
    }

    private async Task TriggerCalendarSyncIfEnabledAsync(Guid userId)
    {
        try
        {
            var setting = await context.AppSettings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Key == AppSettingKeys.SyncCalendarOnLogin);
            if (setting?.Value != "true")
                return;

            await calendarService.SyncUserAsync(userId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Sync-on-login failed for user {UserId} (non-fatal)", userId);
        }
    }

    // POST /api/auth/google — Google Identity Services login for the JS
    // popup flow: the frontend renders Google's own Sign-In button, gets an
    // ID token back via a JS callback, and posts it here as JSON.
    [HttpPost("google")]
    public async Task<ActionResult<object>> GoogleLogin([FromBody] GoogleLoginRequest req)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(req.IdToken))
                return BadRequest(new { success = false, error = "Missing Google credential" });

            var (success, error, user) = await VerifyGoogleIdTokenAndUpsertUserAsync(req.IdToken);
            if (!success || user == null)
                return Unauthorized(new { success = false, error });

            var maintenanceBlock = await GetMaintenanceBlockMessageAsync(user);
            if (maintenanceBlock != null)
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new { success = false, error = maintenanceBlock });

            var token = await jwtTokenService.IssueAsync(context, user, localPassword: false);
            return Ok(new
            {
                success = true,
                data = new
                {
                    token,
                    user = new { user.UserId, user.Email, user.FullName, user.IsActive, user.AvatarUrl, user.Role },
                },
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error during Google login");
            return StatusCode(500, new { success = false, error = "The authentication request could not be completed." });
        }
    }

    // POST /api/auth/google/callback — Google Identity Services "redirect" UX
    // mode. Instead of a JS popup, the whole tab navigates to Google and back;
    // Google posts the ID token here as a real top-level form submission (not
    // a fetch), so there's no JS callback to hand the JWT to directly. Google
    // also sets a same-site g_csrf_token cookie alongside a form field of the
    // same name for exactly this flow — verifying they match is Google's
    // documented anti-CSRF check for this endpoint (double-submit cookie).
    // The response is a tiny same-origin HTML shim that hands the freshly
    // issued JWT to the SPA's own localStorage before redirecting into the
    // app, keeping the whole app on one bearer-token session model instead of
    // introducing a second, cookie-based one just for this path.
    [HttpPost("google/callback")]
    [Consumes("application/x-www-form-urlencoded")]
    public async Task<IActionResult> GoogleLoginCallback([FromForm] string? credential, [FromForm(Name = "g_csrf_token")] string? csrfTokenField)
    {
        const string errorPath = "/login?error=google_signin_failed";

        var csrfCookie = Request.Cookies["g_csrf_token"];
        if (string.IsNullOrEmpty(csrfCookie) || string.IsNullOrEmpty(csrfTokenField) || csrfCookie != csrfTokenField)
        {
            logger.LogWarning("Google sign-in callback rejected: CSRF token mismatch");
            return Redirect(errorPath);
        }

        if (string.IsNullOrWhiteSpace(credential))
            return Redirect(errorPath);

        try
        {
            var (success, error, user) = await VerifyGoogleIdTokenAndUpsertUserAsync(credential);
            if (!success || user == null)
            {
                logger.LogWarning("Google sign-in callback failed: {Error}", error);
                return Redirect($"{errorPath}&reason={Uri.EscapeDataString(error ?? "unknown")}");
            }

            var maintenanceBlock = await GetMaintenanceBlockMessageAsync(user);
            if (maintenanceBlock != null)
                return Redirect($"{errorPath}&reason={Uri.EscapeDataString(maintenanceBlock)}");

            var token = await jwtTokenService.IssueAsync(context, user, localPassword: false);
            var html = $$"""
                <!doctype html>
                <html><head><meta charset="utf-8"><title>Signing in…</title></head>
                <body>
                <script>
                  localStorage.setItem({{JsonSerializer.Serialize(SessionTokenStorageKey)}}, {{JsonSerializer.Serialize(token)}});
                  window.location.replace("/");
                </script>
                </body></html>
                """;
            return Content(html, "text/html");
        }
        catch (Exception ex) when (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            var reference = HttpContext.TraceIdentifier;
            logger.LogError(ex, "Google sign-in callback failed unexpectedly. Reference {Reference}", reference);
            var reason = $"DMS couldn't complete Google sign-in. Try again. If this continues, contact IT with reference {reference}.";
            return Redirect($"{errorPath}&reason={Uri.EscapeDataString(reason)}");
        }
    }

    // Verifies a Google ID token against Google's own keys (never trust the
    // client), gates on the verified email's domain so only si-ware.com
    // Workspace accounts can sign in, and upserts the matching dms_users row.
    // First-time sign-in auto-provisions the account (no roles/permissions —
    // an admin still has to grant those). Shared by both Google login routes.
    private async Task<(bool Success, string? Error, DmsUser? User)> VerifyGoogleIdTokenAndUpsertUserAsync(string idToken)
    {
        var clientId = configuration["Google:ClientId"];
        if (string.IsNullOrWhiteSpace(clientId))
            return (false, "Google sign-in is not configured", null);

        GoogleJsonWebSignature.Payload payload;
        try
        {
            payload = await GoogleJsonWebSignature.ValidateAsync(idToken, new GoogleJsonWebSignature.ValidationSettings
            {
                Audience = [clientId],
            });
        }
        catch (InvalidJwtException)
        {
            return (false, "Invalid Google credential", null);
        }

        var email = payload.Email?.ToLowerInvariant().Trim() ?? "";
        var isAllowedDomain = IsWorkspaceIdentity(payload.EmailVerified, email, payload.HostedDomain);
        if (!isAllowedDomain)
        {
            logger.LogWarning("Rejected Google sign-in for {Email} (domain not allowed)", email);
            return (false, $"Only @{AllowedGoogleDomain} Google accounts can sign in", null);
        }

        var now = DateTime.UtcNow;
        var user = await context.Users.FirstOrDefaultAsync(u => u.Email == email);

        if (user == null)
        {
            user = new DmsUser
            {
                UserId = Guid.NewGuid(),
                Email = email,
                FullName = string.IsNullOrWhiteSpace(payload.Name) ? email : payload.Name,
                SsoSubject = payload.Subject,
                AvatarUrl = payload.Picture,
                Role = await context.GetNewGoogleAccountRoleAsync(),
                IsActive = true,
                CreatedAt = now,
            };
            context.Users.Add(user);
            await auditService.LogAsync(user.UserId, USER_CREATED, new { user.UserId, user.Email, user.FullName, Method = "google" });
        }
        else
        {
            if (!user.IsActive)
                return (false, "This account has been deactivated", null);
            if (!string.IsNullOrEmpty(user.SsoSubject) && user.SsoSubject != payload.Subject)
                return (false, "This Google identity does not match the linked DMS account. Contact IT.", null);
            if (string.IsNullOrEmpty(user.SsoSubject))
            {
                user.SsoSubject = payload.Subject;
                // The very first time an existing local account signs in via
                // Google, it converts to Google-only from that point on —
                // clearing the local password blocks the old local-login path
                // immediately, instead of leaving both methods open
                // indefinitely. Per explicit design: a batch of local
                // accounts is meant to naturally migrate to Google the moment
                // each person actually uses it, with no separate admin
                // conversion step or account downtime beforehand — except the
                // seeded System Admin account, which always keeps its local
                // password regardless of whether it's ever used with Google.
                if (user.PasswordHash != null && user.UserId != AdminBootstrap.UserId)
                {
                    user.PasswordHash = null;
                    await auditService.LogAsync(user.UserId, USER_CONVERTED_TO_GOOGLE, new { user.UserId, user.Email });
                }
            }
            // Keep the avatar fresh — Google's photo can change over time.
            if (!string.IsNullOrEmpty(payload.Picture))
                user.AvatarUrl = payload.Picture;
        }

        user.LastLoginAt = now;
        user.LastHeartbeatAt = now;
        user.UpdatedAt = now;
        await context.SaveChangesAsync();

        await auditService.LogAsync(user.UserId, USER_LOGIN, new { user.UserId, user.Email, LoggedInAt = now, Method = "google" });
        await TriggerCalendarSyncIfEnabledAsync(user.UserId);

        return (true, null, user);
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        if (HttpContext.Items[typeof(JwtTokenService.ValidatedSession)] is not JwtTokenService.ValidatedSession session)
            return Unauthorized();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.dms_revoked_sessions(session_id, expires_at) VALUES ({session.SessionId}, {session.ExpiresAt})
            ON CONFLICT DO NOTHING
            """);
        var cutoff = DateTime.UtcNow.AddMinutes(-1);
        await context.RevokedSessions.Where(s => s.ExpiresAt < cutoff).ExecuteDeleteAsync();
        return NoContent();
    }

    // GET /api/auth/me — resolve the current session's user (app bootstrap on reload).
    [HttpGet("me")]
    public async Task<ActionResult<object>> Me()
    {
        try
        {
            var userId = GetCurrentUserId();
            var user = await context.Users.FirstOrDefaultAsync(u => u.UserId == userId);
            if (user == null)
                return NotFound(new { success = false, error = "User not found" });

            return Ok(new
            {
                success = true,
                data = new { user.UserId, user.Email, user.FullName, user.IsActive, user.AvatarUrl, user.Role },
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error resolving current session");
            return StatusCode(500, new { success = false, error = "The authentication request could not be completed." });
        }
    }

    // POST /api/auth/heartbeat — called periodically by the frontend while a tab
    // is open so the Users admin page can show real Online/Offline presence.
    [HttpPost("heartbeat")]
    public async Task<ActionResult<object>> Heartbeat()
    {
        try
        {
            var userId = GetCurrentUserId();
            var user = await context.Users.FirstOrDefaultAsync(u => u.UserId == userId);
            if (user == null)
                return NotFound(new { success = false, error = "User not found" });

            user.LastHeartbeatAt = DateTime.UtcNow;
            await context.SaveChangesAsync();

            return Ok(new { success = true });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error recording heartbeat");
            return StatusCode(500, new { success = false, error = "The authentication request could not be completed." });
        }
    }
}

public record LoginRequest(string Email, string Password);
public record GoogleLoginRequest(string IdToken);
