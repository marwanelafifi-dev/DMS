using DMS.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace DMS.Api.Services;

internal static class AdminBootstrap
{
    internal static readonly Guid UserId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    internal static async Task<int> RunAsync(DmsContext context)
    {
        if (!Console.IsInputRedirected)
        {
            Console.Error.WriteLine("Supply the initial password on standard input from a hidden prompt.");
            return 1;
        }
        var password = await Console.In.ReadLineAsync();
        if (string.IsNullOrWhiteSpace(password)) return 1;
        var error = PasswordPolicy.Validate(password, await PlatformSettingsService.LoadSecurityAsync(context));
        if (error != null)
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        var hash = PasswordHasher.Hash(password);
        var updated = await context.Users
            .Where(user => user.UserId == UserId && user.IsActive && user.PasswordHash == null)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.PasswordHash, hash)
                .SetProperty(user => user.UpdatedAt, DateTime.UtcNow));
        Console.Error.WriteLine(updated == 1 ? "Initialized the seeded administrator." : "No active, uninitialized seeded administrator found.");
        return updated == 1 ? 0 : 1;
    }
}
