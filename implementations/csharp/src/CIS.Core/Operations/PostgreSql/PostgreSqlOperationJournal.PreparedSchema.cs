using System.Data;
using System.Data.Common;

namespace CIS.Operations.PostgreSql;

public sealed partial class PostgreSqlOperationJournal
{
    internal async Task<bool> CheckLifecycleScopeAsync(DbConnection connection, DbTransaction transaction,
        string application, string environment, string scope, CancellationToken token)
    {
        if (!settings.UsePreparedSchema)
        {
            return await CheckVersionAsync(connection, transaction, token).ConfigureAwait(false)
                == PostgreSqlOperationSchema.LifecycleVersion;
        }

        // Lock before the next statement's snapshot. A compatible owner cannot cross activation mid-transaction.
        await using (DbCommand ownership = Command(connection, transaction, PostgreSqlOperationSchema.OwnerLockSql(shared: true)))
        {
            Parameter(ownership, "schema", DbType.String, settings.Schema);
            AddScopeParameters(ownership, application, environment, scope);
            await ownership.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }

        int physical;
        await using (DbCommand inventory = Command(connection, transaction, $"""
            SELECT version, pg_catalog.to_regclass(@name) IS NOT NULL FROM {settings.VersionTable} WHERE singleton
            """))
        {
            Parameter(inventory, "name", DbType.String, $"\"{settings.Schema}\".\"operation_lifecycle_scope\"");
            await using DbDataReader reader = await inventory.ExecuteReaderAsync(token).ConfigureAwait(false);
            if (!await reader.ReadAsync(token).ConfigureAwait(false)
                || (physical = reader.GetInt32(0)) is not (PostgreSqlOperationSchema.Version or PostgreSqlOperationSchema.LifecycleVersion))
            {
                throw UnsupportedVersion();
            }

            if (!reader.GetBoolean(1))
            {
                return physical == PostgreSqlOperationSchema.LifecycleVersion;
            }
        }

        await using DbCommand activation = Command(connection, transaction, $"""
            SELECT CASE "{settings.Schema}".operation_lifecycle_scope_permission(@application, @environment, @scope)
                WHEN true THEN pg_catalog.set_config('cis.operations_lifecycle_xid', pg_catalog.pg_current_xact_id()::text, true)
                WHEN false THEN '' END
            """);
        AddScopeParameters(activation, application, environment, scope);
        return await activation.ExecuteScalarAsync(token).ConfigureAwait(false) switch
        {
            null or DBNull => physical == PostgreSqlOperationSchema.LifecycleVersion,
            "" => throw new InvalidOperationException("The operation lifecycle scope requires its compatible runtime login."),
            _ => true
        };
    }

    private static void AddScopeParameters(DbCommand command, string application, string environment, string scope)
    {
        Parameter(command, "application", DbType.String, application);
        Parameter(command, "environment", DbType.String, environment);
        Parameter(command, "scope", DbType.String, scope);
    }
}
