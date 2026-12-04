using System.Data.Common;

namespace CIS.Persistence.PostgreSql;

/// <summary>Verifies the dedicated PostgreSQL login boundary used by a scoped semantic activation.</summary>
public static class PostgreSqlMigrationRoleFence
{
    /// <summary>Requires a separate ordinary runtime login and fully retired, unprivileged old logins.</summary>
    /// <remarks>The deployment revokes the old logins' schema access and LOGIN privilege, drains their
    /// connection pools and establishes exclusive custody of the compatible login before calling this method.</remarks>
    public static Task RequireRetiredAsync(PostgreSqlMigrationContext context, string compatibleRole,
        IReadOnlyList<string> retiredRoles, CancellationToken cancellationToken) =>
        RequireRetiredAsync(context, compatibleRole, retiredRoles, allowRemoved: false, cancellationToken);

    internal static Task RequireRetiredOrRemovedAsync(PostgreSqlMigrationContext context, string compatibleRole,
        IReadOnlyList<string> retiredRoles, CancellationToken cancellationToken) =>
        RequireRetiredAsync(context, compatibleRole, retiredRoles, allowRemoved: true, cancellationToken);

    private static async Task RequireRetiredAsync(PostgreSqlMigrationContext context, string compatibleRole,
        IReadOnlyList<string> retiredRoles, bool allowRemoved, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(compatibleRole);
        ArgumentNullException.ThrowIfNull(retiredRoles);
        if (retiredRoles.Count is < 1 or > 16 || retiredRoles.Any(string.IsNullOrWhiteSpace)
            || retiredRoles.Distinct(StringComparer.Ordinal).Count() != retiredRoles.Count
            || retiredRoles.Contains(compatibleRole, StringComparer.Ordinal))
        {
            throw new ArgumentException("Supply distinct dedicated old logins and a separate compatible login.", nameof(retiredRoles));
        }

        await RequireCompatibleAsync(context, compatibleRole, cancellationToken).ConfigureAwait(false);
        foreach (string retiredRole in retiredRoles)
        {
            await using DbCommand command = context.Command($"""
                SELECT COALESCE((SELECT {DedicatedRoleCondition}
                        AND NOT login.rolcanlogin AND NOT has_schema_privilege(login.oid, scope.oid, 'USAGE')
                        AND NOT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND usesysid = login.oid)
                        AND NOT EXISTS (SELECT 1 FROM pg_prepared_xacts WHERE database = current_database() AND owner = login.rolname)
                    FROM pg_roles AS login CROSS JOIN pg_namespace AS scope
                    WHERE login.rolname = @role AND scope.nspname = @schema),
                    @allow_removed AND NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = @role))
                """, ("role", retiredRole), ("schema", context.Schema), ("allow_removed", allowRemoved));
            if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not true)
            {
                throw new PostgreSqlMigrationException("An old PostgreSQL login still has access or unsettled work. Revoke its schema access and LOGIN, then drain sessions and prepared transactions before activation.");
            }
        }
    }

    /// <summary>Checks that the compatible runtime login can use the schema and cannot bypass its access policies.</summary>
    public static async Task RequireCompatibleAsync(PostgreSqlMigrationContext context, string compatibleRole,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(compatibleRole);
        await using DbCommand command = context.Command($"""
            SELECT {DedicatedRoleCondition} AND login.rolcanlogin
                AND has_schema_privilege(login.oid, scope.oid, 'USAGE')
                AND NOT has_schema_privilege(login.oid, scope.oid, 'CREATE')
            FROM pg_roles AS login CROSS JOIN pg_namespace AS scope
            WHERE login.rolname = @role AND scope.nspname = @schema
            """, ("role", compatibleRole), ("schema", context.Schema));
        if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not true)
        {
            throw new PostgreSqlMigrationException("The compatible PostgreSQL login must be dedicated, have schema USAGE, and lack ownership, role membership, CREATE and policy bypass privileges.");
        }
    }

    private const string DedicatedRoleCondition = """
        NOT (login.rolsuper OR login.rolbypassrls OR login.rolcreaterole OR login.rolcreatedb OR login.rolreplication)
        AND login.oid <> scope.nspowner
        AND NOT EXISTS (SELECT 1 FROM pg_database WHERE datname = current_database() AND datdba = login.oid)
        AND NOT EXISTS (SELECT 1 FROM pg_class WHERE relnamespace = scope.oid AND relowner = login.oid)
        AND NOT EXISTS (SELECT 1 FROM pg_auth_members WHERE roleid = login.oid OR member = login.oid)
        """;
}
