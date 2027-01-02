using DMS.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace DMS.Api.Services;

internal static class PasswordLoginLimit
{
    // Shared across API replicas. Hash buckets bound storage regardless of supplied addresses.
    internal static async Task<bool> AllowAsync(DmsContext context, string email, string peer) =>
        await ConsumeAsync(context, "peer", peer, 600) && await ConsumeAsync(context, "account", email, 10);

    private static async Task<bool> ConsumeAsync(DmsContext context, string scope, string value, int maximum)
    {
        var affected = await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.dms_login_limits AS limits (scope, bucket, window_start, attempts)
            VALUES ({scope}, hashtext({value}) & 65535, statement_timestamp(), 1)
            ON CONFLICT (scope, bucket) DO UPDATE SET
                window_start = CASE WHEN limits.window_start <= statement_timestamp() - interval '5 minutes'
                                    THEN statement_timestamp() ELSE limits.window_start END,
                attempts = CASE WHEN limits.window_start <= statement_timestamp() - interval '5 minutes'
                                THEN 1 ELSE limits.attempts + 1 END
            WHERE limits.attempts < {maximum} OR limits.window_start <= statement_timestamp() - interval '5 minutes'
            """);
        return affected == 1;
    }
}
