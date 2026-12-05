using System.Data;
using System.Data.Common;

namespace CIS.Operations.PostgreSql;

public sealed partial class PostgreSqlOperationJournal
{
    internal async Task<bool> CheckLifecycleScopeAsync(DbConnection connection, DbTransaction transaction,
        string application, string environment, string scope, CancellationToken token)
    {
        int physical = await CheckVersionAsync(connection, transaction, token).ConfigureAwait(false);
        if (!settings.UsePreparedSchema)
        {
            return physical == PostgreSqlOperationSchema.LifecycleVersion;
        }

        // Keep a compatible worker that selected the ordinary path from crossing activation mid-transaction.
        await using (DbCommand ownership = Command(connection, transaction, PostgreSqlOperationSchema.OwnerLockSql(shared: true)))
        {
            Parameter(ownership, "schema", DbType.String, settings.Schema);
            AddScopeParameters(ownership, application, environment, scope);
            await ownership.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }

        string activationTable = $"\"{settings.Schema}\".\"operation_lifecycle_scope\"";
        await using (DbCommand inventory = Command(connection, transaction, "SELECT pg_catalog.to_regclass(@name) IS NOT NULL"))
        {
            Parameter(inventory, "name", DbType.String, activationTable);
            if (await inventory.ExecuteScalarAsync(token).ConfigureAwait(false) is not true)
            {
                return physical == PostgreSqlOperationSchema.LifecycleVersion;
            }
        }

        await using (DbCommand activation = Command(connection, transaction, $"""
            SELECT "{settings.Schema}".operation_lifecycle_scope_permission(@application, @environment, @scope)
            """))
        {
            AddScopeParameters(activation, application, environment, scope);
            switch (await activation.ExecuteScalarAsync(token).ConfigureAwait(false))
            {
                case null:
                case DBNull:
                    return physical == PostgreSqlOperationSchema.LifecycleVersion;
                case false:
                    throw new InvalidOperationException("The operation lifecycle scope requires its compatible runtime login.");
            }
        }

        await using DbCommand marker = Command(connection, transaction, """
            SELECT pg_catalog.set_config('cis.operations_lifecycle_xid', pg_catalog.pg_current_xact_id()::text, true)
            """);
        await marker.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        return true;
    }

    private static void AddScopeParameters(DbCommand command, string application, string environment, string scope)
    {
        Parameter(command, "application", DbType.String, application);
        Parameter(command, "environment", DbType.String, environment);
        Parameter(command, "scope", DbType.String, scope);
    }
}
