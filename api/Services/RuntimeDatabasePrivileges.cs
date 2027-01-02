using DMS.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace DMS.Api.Services;

internal static class RuntimeDatabasePrivileges
{
    internal static async Task CheckAsync(DmsContext context)
    {
        var elevated = await context.Database.SqlQueryRaw<bool>("""
            SELECT (rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls
                OR has_schema_privilege(current_user, 'public', 'CREATE')
                OR has_table_privilege(current_user, 'public.dms_audit_trails', 'UPDATE,DELETE,TRUNCATE')
                OR pg_has_role(current_user, 'pg_database_owner', 'MEMBER')
            ) AS "Value" FROM pg_roles WHERE rolname = current_user
            """).SingleAsync();
        if (elevated)
            throw new InvalidOperationException("Production requires a restricted database role. Apply migration 158 and configure the API runtime credential.");
    }
}
