using System.Text.Json;
using System.Text.Json.Nodes;
using DMS.Api.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace DMS.Api.Services;

internal static class IntegrationSecrets
{
    private const string Prefix = "dms-protected:v1:";

    internal static string? Protect(IDataProtector protector, string? secret) =>
        string.IsNullOrEmpty(secret) ? secret : Prefix + protector.Protect(secret);

    internal static string? Read(IDataProtector protector, string? stored) =>
        stored?.StartsWith(Prefix, StringComparison.Ordinal) == true
            ? protector.Unprotect(stored[Prefix.Length..]) : stored;

    private static string? Upgrade(IDataProtector protector, string? stored) =>
        stored?.StartsWith(Prefix, StringComparison.Ordinal) == true ? stored : Protect(protector, stored);

    internal static async Task UpgradeStoredSecretsAsync(DmsContext context, IDataProtectionProvider protection)
    {
        var settings = await context.AppSettings.AsNoTracking()
            .Where(s => s.Key == EmailService.SettingKey || s.Key == ScheduledBackupKeys.Config).ToListAsync();
        foreach (var setting in settings)
        {
            var smtp = setting.Key == EmailService.SettingKey;
            var options = new JsonNodeOptions { PropertyNameCaseInsensitive = true };
            var json = JsonNode.Parse(setting.Value, options);
            var parent = smtp ? json : json?["NetworkShare"];
            var key = smtp ? "AppPassword" : "Password";
            var stored = (string?)parent?[key];
            if (string.IsNullOrEmpty(stored)) continue;
            var serializerOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var protector = smtp
                ? EmailService.Protector(protection, parent!.Deserialize<EmailNotificationConfig>(serializerOptions)!)
                : ScheduledBackupService.Protector(protection, parent!.Deserialize<NetworkShareConfig>(serializerOptions)!);
            var upgraded = Upgrade(protector, stored);
            if (stored == upgraded) continue;
            parent![key] = upgraded;
            var value = json!.ToJsonString();
            await context.AppSettings.Where(s => s.Key == setting.Key && s.Value == setting.Value)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.Value, value));
        }

        var connections = await context.UserCalendarConnections.AsNoTracking()
            .Where(c => !c.AccessToken.StartsWith(Prefix) || !c.RefreshToken.StartsWith(Prefix))
            .Select(c => new { c.ConnectionId, c.UserId, c.AccessToken, c.RefreshToken }).ToListAsync();
        foreach (var connection in connections)
        {
            var protector = CalendarProtector(protection, connection.UserId);
            var access = Upgrade(protector.CreateProtector("access"), connection.AccessToken)!;
            var refresh = Upgrade(protector.CreateProtector("refresh"), connection.RefreshToken)!;
            if (access == connection.AccessToken && refresh == connection.RefreshToken) continue;
            await context.UserCalendarConnections.Where(c => c.ConnectionId == connection.ConnectionId
                    && c.AccessToken == connection.AccessToken && c.RefreshToken == connection.RefreshToken)
                .ExecuteUpdateAsync(set => set.SetProperty(c => c.AccessToken, access).SetProperty(c => c.RefreshToken, refresh));
        }
    }

    internal static IDataProtector CalendarProtector(IDataProtectionProvider protection, Guid userId) =>
        protection.CreateProtector("DMS.GoogleCalendar.Token.v1", userId.ToString("N"));
}
