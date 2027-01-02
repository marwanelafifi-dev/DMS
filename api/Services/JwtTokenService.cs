using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using DMS.Api.Data;
using DMS.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace DMS.Api.Services;

// Issues and validates the JWT bearer tokens login sessions run on. Kept
// deliberately separate from ASP.NET's built-in authentication scheme —
// JwtAuthMiddleware validates the token directly and forwards the resulting
// user id into the existing X-User-Id-based RBAC pipeline, so none of the
// existing permission-checking code had to change.
public class JwtTokenService(IConfiguration configuration, IServiceScopeFactory scopeFactory)
{
    public const string ForceSignOutSettingKey = "global_signout_before";

    private readonly string _secret = RequireSigningSecret(configuration["Jwt:Secret"]);

    internal static string RequireSigningSecret(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret) || Encoding.UTF8.GetByteCount(secret) < 32
            || secret == "dev_only_change_me_before_deploying_this_must_be_at_least_32_chars_long" || secret == "change_me_dev_only_jwt_secret_local_dev")
            throw new InvalidOperationException("Configure JWT_SECRET with a unique signing secret of at least 32 bytes.");
        return secret;
    }
    private readonly string _issuer = configuration["Jwt:Issuer"] ?? "dms-api";
    private readonly string _audience = configuration["Jwt:Audience"] ?? "dms-web";

    internal static bool PasswordExpired(DateTime? changedAt, DateTime now) =>
        changedAt == null || changedAt.Value.AddDays(90) <= now;

    public async Task<string> IssueAsync(DmsContext context, DmsUser user, bool localPassword)
    {
        var security = await PlatformSettingsService.LoadSecurityAsync(context);
        var sessionId = Guid.NewGuid();
        var updated = await context.Users.Where(u => u.UserId == user.UserId && u.IsActive
                && u.CredentialVersion == user.CredentialVersion)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.ActiveSessionId, sessionId));
        if (updated != 1)
            throw new InvalidOperationException("Account changed during sign-in. Sign in again.");
        return GenerateToken(user, sessionId, localPassword, security.SessionTimeoutHours * 60);
    }

    private string GenerateToken(DmsUser user, Guid sessionId, bool localPassword, int expiryMinutes)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_secret));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var issuedAt = DateTime.UtcNow;

        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.UserId.ToString()),
            new Claim(JwtRegisteredClaimNames.Email, user.Email),
            new Claim("name", user.FullName),
            new Claim("sid", sessionId.ToString()),
            new Claim("credential_version", user.CredentialVersion.ToString()),
            new Claim("auth_method", localPassword ? "password" : "google"),
            // Explicit custom claim (not the standard "iat") since
            // JwtSecurityTokenHandler doesn't surface the auto-added
            // registered "iat" back out as a friendly ClaimsPrincipal entry —
            // this is what "Force sign-out all users" compares against.
            new Claim("issued_at", new DateTimeOffset(issuedAt).ToUnixTimeSeconds().ToString()),
        };

        var token = new JwtSecurityToken(
            issuer: _issuer,
            audience: _audience,
            claims: claims,
            notBefore: issuedAt,
            expires: issuedAt.AddMinutes(expiryMinutes),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    internal sealed record ValidatedSession(Guid UserId, Guid SessionId, DateTime ExpiresAt);
    public async Task<Guid?> ValidateTokenAndGetUserIdAsync(string token) => (await ValidateAsync(token))?.UserId;

    internal async Task<ValidatedSession?> ValidateAsync(string token)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_secret));
        // Without this, ValidateToken silently renames the "sub" claim to the long
        // ClaimTypes.NameIdentifier URI, so FindFirst(JwtRegisteredClaimNames.Sub)
        // below would always return null post-validation.
        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };

        try
        {
            var principal = handler.ValidateToken(token, new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = _issuer,
                ValidateAudience = true,
                ValidAudience = _audience,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = key,
                ClockSkew = TimeSpan.FromSeconds(30),
            }, out var validated);

            var subject = principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
            if (!Guid.TryParse(subject, out var userId))
                return null;

            // "Force sign-out all users" works by recording the moment it was
            // pressed — any token issued before that moment is treated as
            // expired, without needing a per-token revocation list.
            var issuedAtClaim = principal.FindFirst("issued_at")?.Value;
            if (!long.TryParse(issuedAtClaim, out var issuedAtUnix)
                || !Guid.TryParse(principal.FindFirst("sid")?.Value, out var sessionId)
                || !Guid.TryParse(principal.FindFirst("credential_version")?.Value, out var credentialVersion))
                return null;
            using var scope = scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<DmsContext>();
            var account = await context.Users.AsNoTracking().Where(u => u.UserId == userId && u.IsActive
                    && !context.RevokedSessions.Any(s => s.SessionId == sessionId))
                .Select(u => new { u.CredentialVersion, u.ActiveSessionId, u.PasswordChangedAt }).SingleOrDefaultAsync();
            if (account == null || account.CredentialVersion != credentialVersion)
                return null;
            var policy = await PlatformSettingsService.LoadSecurityAsync(context);
            var issuedAt = DateTimeOffset.FromUnixTimeSeconds(issuedAtUnix).UtcDateTime;
            if (issuedAt.AddHours(policy.SessionTimeoutHours) <= DateTime.UtcNow)
                return null;
            if (!policy.AllowMultipleSessions && account.ActiveSessionId != sessionId)
                return null;
            if (policy.PasswordExpiry && principal.FindFirst("auth_method")?.Value == "password"
                && PasswordExpired(account.PasswordChangedAt, DateTime.UtcNow))
                return null;
            var setting = await context.AppSettings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Key == ForceSignOutSettingKey);

            if (DateTime.TryParse(setting?.Value, null, System.Globalization.DateTimeStyles.RoundtripKind, out var cutoff))
            {
                if (issuedAt < cutoff)
                    return null;
            }

            return new ValidatedSession(userId, sessionId, validated.ValidTo);
        }
        catch
        {
            return null;
        }
    }
}
