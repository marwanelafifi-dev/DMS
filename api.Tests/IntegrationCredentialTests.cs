using System.Text.Json;
using DMS.Api.Controllers;
using DMS.Api.Services;
using Microsoft.AspNetCore.DataProtection;
using Xunit;

namespace DMS.Api.Tests;

public class IntegrationCredentialTests
{
    [Fact]
    public void EmailAndShareSettingsReturnPublicFieldsOnly()
    {
        var config = new EmailNotificationConfig(EmailNotificationConfig.GmailAppPassword, "sender@example.invalid", "test-mail-pass", "DMS");
        var response = JsonSerializer.SerializeToElement(EmailConfigController.Redacted(config));
        Assert.True(response.GetProperty("IsConfigured").GetBoolean());
        Assert.False(response.TryGetProperty("AppPassword", out _));

        var schedule = ScheduledBackupConfig.Default with { NetworkShare = NetworkShareConfig.Default with { Password = "test-share-pass" } };
        Assert.Null(DatabaseBackupController.RedactSchedule(schedule).NetworkShare!.Password);
        Assert.Equal("test-share-pass", schedule.NetworkShare!.Password);
    }

    [Fact]
    public void CredentialReuseIsLimitedToTheSameDestinationAndAccount()
    {
        var provider = new EphemeralDataProtectionProvider();
        var email = new EmailNotificationConfig(EmailNotificationConfig.GmailAppPassword, "sender@example.invalid", "sample", "DMS");
        var unchanged = email with { SenderName = "DMS notifications", AppPassword = null };
        Assert.Equal("sample", EmailService.ResolvePassword(unchanged, email).AppPassword);
        var changed = unchanged with { Method = EmailNotificationConfig.GoogleWorkspaceSmtpRelay };
        Assert.Throws<ArgumentException>(() => EmailService.ResolvePassword(changed, email));
        Assert.Equal("replacement", EmailService.ResolvePassword(changed with { AppPassword = "replacement" }, email).AppPassword);

        var share = new NetworkShareConfig(true, "storage", "archives", "domain", "svc", "sample", "dms");
        var saved = ScheduledBackupConfig.Default with { NetworkShare = share, DestinationPath = "/backups" };
        Assert.False(ScheduledBackupService.ChangesCopyDestination(saved, saved with { Time = "04:00" }));
        Assert.True(ScheduledBackupService.ChangesCopyDestination(saved, saved with { DestinationPath = "/other" }));
        Assert.True(ScheduledBackupService.ChangesCopyDestination(saved, saved with { NetworkShare = share with { SubPath = "other" } }));
        Assert.True(ScheduledBackupService.ChangesCopyDestination(saved with { NetworkShare = share with { Enabled = false } }, saved));
        var encrypted = IntegrationSecrets.Protect(ScheduledBackupService.Protector(provider, share), share.Password);
        Assert.Equal("sample", IntegrationSecrets.Read(ScheduledBackupService.Protector(provider, share), encrypted));
        Assert.Throws<System.Security.Cryptography.CryptographicException>(() =>
            IntegrationSecrets.Read(ScheduledBackupService.Protector(provider, share with { Host = "other" }), encrypted));
    }

    [Theory]
    [InlineData("email_notification_config", false)]
    [InlineData("scheduled_backup_config", false)]
    [InlineData("global_signout_before", false)]
    [InlineData("sync_calendar_on_login", true)]
    [InlineData("active_iso_9001_programme_year", true)]
    public void GenericSettingsAllowOnlySupportedPreferences(string key, bool allowed) =>
        Assert.Equal(allowed, AppSettingsController.IsPublicSetting(key));

    [Fact]
    public void AuditResponsesWithholdHistoricalCredentialsAndPreserveOriginalEvidence()
    {
        using var evidence = JsonSerializer.SerializeToDocument(new {
            Group = ScheduledBackupKeys.Config, req = new { NetworkShare = new { Password = "test-share-pass" } }
        });
        using var response = AuditService.ReadableMetadata(AuditActions.APP_SETTING_UPDATED, evidence);
        Assert.False(response!.RootElement.TryGetProperty("req", out _));
        Assert.True(evidence.RootElement.TryGetProperty("req", out _));
    }

    [Fact]
    public void SavedIntegrationCredentialsRoundTripUnderTheirPurpose()
    {
        var provider = new EphemeralDataProtectionProvider();
        var protector = IntegrationSecrets.CalendarProtector(provider, Guid.NewGuid()).CreateProtector("refresh");
        var stored = IntegrationSecrets.Protect(protector, "sample-token");
        Assert.DoesNotContain("sample-token", stored);
        Assert.Equal("sample-token", IntegrationSecrets.Read(protector, stored));
        Assert.Equal("legacy", IntegrationSecrets.Read(protector, "legacy"));
    }
}
