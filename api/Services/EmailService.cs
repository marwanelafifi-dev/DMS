using Microsoft.AspNetCore.DataProtection;
using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text.Json;
using DMS.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace DMS.Api.Services;

// The two sending methods exposed on the admin Notification Configuration
// page — both are plain Gmail SMTP, just against a different host/account
// type. "Recommended" (personal Gmail + App Password) needs no admin access
// to Google Workspace; the Workspace SMTP relay needs a one-time relay rule
// set up in the Google Admin Console but sends as a real si-ware.com address.
public record EmailNotificationConfig(string Method, string? Email, string? AppPassword, string? SenderName)
{
    public const string GmailAppPassword = "gmail_app_password";
    public const string GoogleWorkspaceSmtpRelay = "google_workspace_smtp_relay";

    internal string CredentialScope => JsonSerializer.Serialize(new[] { Method, Email?.ToUpperInvariant() });
    public string Host => Method == GoogleWorkspaceSmtpRelay ? "smtp-relay.gmail.com" : "smtp.gmail.com";
    public int Port => 587;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Email) && !string.IsNullOrWhiteSpace(AppPassword);
}

public record EmailDeliveryAudit(Guid ActorUserId, string Source, Guid? RecipientId = null, Guid? RelatedId = null, string? Stage = null);

// Thin SMTP wrapper — the only place in the API that actually sends an email.
// Configuration is loaded fresh from dms_app_settings on every send (not
// cached at startup) so a change saved on the admin Notification
// Configuration page takes effect immediately, no restart needed. Falls back
// to the legacy Smtp:User/Password env vars if nothing has been saved there
// yet. A missing/incomplete config never blocks whatever feature is trying
// to notify someone — every send is a no-op logged warning, never a thrown
// exception.
public class EmailService(IServiceScopeFactory scopeFactory, IConfiguration configuration, ILogger<EmailService> logger, IDataProtectionProvider protection)
{
    internal const string SecretPurpose = "DMS.SMTP.Password.v1";
    internal static IDataProtector Protector(IDataProtectionProvider provider, EmailNotificationConfig config) =>
        provider.CreateProtector(SecretPurpose, config.CredentialScope);

    public async Task<EmailNotificationConfig> ResolveSubmittedConfigAsync(EmailNotificationConfig submitted)
    {
        if (!string.IsNullOrEmpty(submitted.AppPassword)) return submitted;
        var saved = await LoadConfigAsync();
        return ResolvePassword(submitted, saved);
    }

    internal static EmailNotificationConfig ResolvePassword(EmailNotificationConfig submitted, EmailNotificationConfig saved)
    {
        if (!string.IsNullOrEmpty(submitted.AppPassword)) return submitted;
        if (submitted.CredentialScope == saved.CredentialScope)
            return submitted with { AppPassword = saved.AppPassword };
        if (!string.IsNullOrEmpty(saved.AppPassword) && !string.IsNullOrWhiteSpace(submitted.Email))
            throw new ArgumentException("Enter a new App Password when changing the sending method or email account.");
        return submitted;
    }

    public string SerializeConfig(EmailNotificationConfig config) =>
        JsonSerializer.Serialize(config with { AppPassword = IntegrationSecrets.Protect(Protector(protection, config), config.AppPassword) });

    public const string SettingKey = "email_notification_config";
    public const string NotificationsEnabledSettingKey = "notifications_enabled";
    private const string LogoContentId = "siwarelogo";
    private static readonly string LogoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "si-ware-logo-dark.png");

    public virtual async Task<EmailNotificationConfig> LoadConfigAsync()
    {
        using var scope = scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DmsContext>();
        var setting = await context.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == SettingKey);

        if (!string.IsNullOrWhiteSpace(setting?.Value))
        {
            try
            {
                var saved = JsonSerializer.Deserialize<EmailNotificationConfig>(setting.Value, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (saved != null)
                    return saved with { AppPassword = IntegrationSecrets.Read(Protector(protection, saved), saved.AppPassword) };
            }
            catch (JsonException ex)
            {
                logger.LogWarning(ex, "Failed to parse saved email notification config — falling back to environment configuration");
            }
        }

        return new EmailNotificationConfig(
            EmailNotificationConfig.GmailAppPassword,
            configuration["Smtp:User"],
            configuration["Smtp:Password"],
            configuration["Smtp:FromName"] ?? "Si-Ware DMS");
    }

    public async Task<bool> IsConfiguredAsync() => (await LoadConfigAsync()).IsConfigured;

    public async Task<bool> AreNotificationsEnabledAsync()
    {
        using var scope = scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DmsContext>();
        var value = await context.AppSettings.AsNoTracking()
            .Where(s => s.Key == NotificationsEnabledSettingKey)
            .Select(s => s.Value)
            .FirstOrDefaultAsync();
        // Existing installations have no row yet and must retain their current
        // behavior. Only an explicit false disables delivery.
        return !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
    }

    // One shared visual identity for every notification email the DMS sends —
    // navy header banner with the actual Si-Ware logo (embedded inline via
    // Content-ID in SendWithConfigAsync below, not a remote <img src>, since email
    // clients often block/never-fetch images from a URL that isn't a real
    // publicly reachable host), a colored accent bar callers can use to
    // signal urgency (e.g. red for "starting in 10 minutes" vs. blue for
    // "just scheduled"), and a plain-language footer so recipients who don't
    // use the DMS directly still know why they got it. Table-based layout +
    // inline styles only, since email clients strip <style> blocks/external
    // stylesheets.
    public static string BuildBrandedHtml(string headline, string accentColor, string bodyHtml)
    {
        return $$"""
            <div style="background:#eef2f7;padding:32px 16px;font-family:Segoe UI,Arial,sans-serif;">
              <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:560px;margin:0 auto;background:#ffffff;border-radius:8px;overflow:hidden;box-shadow:0 1px 3px rgba(0,0,0,0.1);">
                <tr><td style="height:4px;background:{{accentColor}};line-height:4px;font-size:0;">&nbsp;</td></tr>
                <tr>
                  <td style="background:#002E5C;padding:24px 28px;text-align:center;">
                    <img src="cid:{{LogoContentId}}" alt="Si-Ware DMS" height="44" style="display:inline-block;border:0;" />
                  </td>
                </tr>
                <tr>
                  <td style="padding:28px;">
                    <h1 style="margin:0 0 16px;font-size:20px;color:#122344;font-family:Georgia,serif;">{{headline}}</h1>
                    {{bodyHtml}}
                  </td>
                </tr>
                <tr>
                  <td style="padding:16px 28px;background:#f8fafc;border-top:1px solid #e2e8f0;">
                    <p style="margin:0;font-size:12px;color:#718198;">This is an automated notification from DMS - Si-Ware Systems. Please do not reply directly to this email.</p>
                  </td>
                </tr>
              </table>
            </div>
            """;
    }

    public async Task<bool> SendAsync(string toEmail, string subject, string htmlBody, EmailDeliveryAudit audit)
    {
        var (success, _) = await SendAuditedAsync(null, toEmail, subject, htmlBody, audit);
        return success;
    }

    // The admin test uses the submitted credentials. Other sends use saved settings.
    public Task<(bool Success, string? Error)> SendWithConfigAsync(
        EmailNotificationConfig config, string toEmail, string subject, string htmlBody, EmailDeliveryAudit audit) =>
        SendAuditedAsync(config, toEmail, subject, htmlBody, audit, AuditActions.EMAIL_NOTIFICATION_TEST_SENT);

    private async Task<(bool Success, string? Error)> SendAuditedAsync(
        EmailNotificationConfig? config, string toEmail, string subject, string htmlBody, EmailDeliveryAudit audit,
        string successAction = AuditActions.NOTIFICATION_SENT)
    {
        (bool Success, string? Error) result;
        string? reason;
        using var recipientScope = scopeFactory.CreateScope();
        var recipientContext = recipientScope.ServiceProvider.GetRequiredService<DmsContext>();
        var normalizedEmail = toEmail.Trim().ToLowerInvariant();
        var isAuditor = await recipientContext.Users.AsNoTracking().AnyAsync(user =>
            user.Email.ToLower() == normalizedEmail && user.Role != null && user.Role.ToLower() == "auditor");
        if (isAuditor && audit.Source is not ("account_welcome" or "password_reset" or "announcement_selected" or "pcar_evidence_submitted" or "change_request"))
        {
            result = (false, "Email notifications are disabled for Auditor accounts");
            reason = "auditor_email_disabled";
        }
        else if (!await AreNotificationsEnabledAsync())
        {
            result = (false, "Email and in-app notifications are globally disabled");
            reason = "notifications_disabled";
        }
        else
        {
            config ??= await LoadConfigAsync();
            if (!config.IsConfigured)
            {
                result = (false, "Email and App Password are required");
                reason = "smtp_not_configured";
            }
            else
            {
                result = await SendViaSmtpAsync(config, toEmail, subject, htmlBody);
                reason = result.Success ? null : "smtp_send_failed";
            }
        }

        // Record the SMTP outcome with a separate context. A ledger write
        // failure must never turn an accepted email into a retryable send.
        try
        {
            using var scope = scopeFactory.CreateScope();
            var auditService = scope.ServiceProvider.GetRequiredService<AuditService>();
            await auditService.LogAsync(audit.ActorUserId, result.Success ? successAction : AuditActions.NOTIFICATION_NOT_SENT, new
            {
                Channel = "email",
                Outcome = result.Success ? "smtp_accepted" : reason == "smtp_send_failed" ? "failed" : "skipped",
                Reason = reason,
                Title = subject,
                RecipientEmail = toEmail,
                audit.RecipientId,
                audit.Source,
                audit.RelatedId,
                audit.Stage,
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to audit email outcome for {Source} {RelatedId}", audit.Source, audit.RelatedId);
        }
        return result;
    }

    protected virtual SmtpClient CreateMailClient(EmailNotificationConfig config) => new(config.Host, config.Port)
    {
        EnableSsl = true,
        Credentials = new NetworkCredential(config.Email, config.AppPassword),
    };

    private async Task<(bool Success, string? Error)> SendViaSmtpAsync(EmailNotificationConfig config, string toEmail, string subject, string htmlBody)
    {
        try
        {
            using var message = new MailMessage
            {
                From = new MailAddress(config.Email!, config.SenderName ?? "Si-Ware DMS"),
                Subject = subject,
            };
            message.To.Add(toEmail);

            var htmlView = AlternateView.CreateAlternateViewFromString(htmlBody, null, "text/html");

            // Embed the logo inline (cid:) rather than linking it, since this
            // API has no publicly reachable URL for email clients to fetch a
            // remote image from — an inline resource always renders, on any
            // network, in any environment.
            if (File.Exists(LogoPath))
            {
                var logo = new LinkedResource(LogoPath, MediaTypeNames.Image.Png)
                {
                    ContentId = LogoContentId,
                    TransferEncoding = TransferEncoding.Base64,
                };
                htmlView.LinkedResources.Add(logo);
            }
            else
            {
                logger.LogWarning("Si-Ware logo asset not found at {LogoPath} — email will send without it", LogoPath);
            }

            message.AlternateViews.Add(htmlView);

            using var client = CreateMailClient(config);

            await client.SendMailAsync(message);
            return (true, null);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to send email to {ToEmail} ({Subject})", toEmail, subject);
            return (false, ex.Message);
        }
    }
}
