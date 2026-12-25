using System.Data;
using System.Data.Common;

namespace CIS.Messaging.PostgreSql;

public sealed partial class PostgreSqlMessagingStore
{
    // Unlimited mode takes no budget update lock. Finite accounting rechecks the live row under the native update lock.
    // The classification probe is lazy and runs only on a miss. An existing owner never executes an INSERT on storage_budget.
    private string StageSql(string insert)
    {
        const string owner = "application=@application AND environment=@environment";
        string admission = settings.MaximumRetainedEnvelopeBytes is null
            ? $"SELECT true FROM {Budget}, gate WHERE {owner} AND maximum_bytes IS NULL AND gate.supported"
            : $"""
                UPDATE {Budget} SET retained_bytes = retained_bytes + @length
                FROM gate WHERE {owner} AND gate.supported
                    AND maximum_bytes = @maximum AND retained_bytes <= maximum_bytes - @length
                RETURNING true
                """;

        return $"""
            WITH layout AS MATERIALIZED (
                SELECT version, pg_catalog.to_regclass(@guard) IS NOT NULL AS guarded
                FROM {settings.Table("schema_version")} WHERE singleton
            ), gate AS MATERIALIZED (
                SELECT guarded,
                    CASE version WHEN 2 THEN NOT @enforcing OR guarded WHEN 3 THEN @compatible ELSE false END AS supported,
                    CASE WHEN guarded THEN pg_catalog.set_config('cis.messaging_expiry_xid',
                        CASE WHEN @enforcing THEN pg_catalog.pg_current_xact_id()::text ELSE '' END,true) END,
                    CASE WHEN guarded THEN pg_catalog.set_config('cis.messaging_ordinary_only',
                        CASE WHEN @enforcing THEN 'no' ELSE 'yes' END,true) END
                FROM layout
            ), admitted AS (
                {admission}
            ), outgoing AS (
                {insert}
            )
            SELECT gate.supported, gate.guarded,
                CASE WHEN gate.supported AND outgoing.staged IS NULL AND NOT EXISTS (SELECT FROM admitted)
                     THEN (SELECT maximum_bytes IS NOT DISTINCT FROM @maximum FROM {Budget} WHERE {owner})
                     ELSE false END AS matched, outgoing.*
            FROM gate LEFT JOIN outgoing ON true
            """;
    }

    private async Task<MessageDeliveryExpiry?> ExecuteStageAsync(DbCommand command, DbConnection connection,
        DbTransaction transaction, MessageOutgoingRecord record, MessageDeliveryExpiryBinding? binding, CancellationToken token)
    {
        Parameter(command, "guard", DbType.String, settings.Table("delivery_expiry_activation"));
        Parameter(command, "enforcing", DbType.Boolean, SupportsDeliveryExpiry);
        Parameter(command, "compatible", DbType.Boolean, SupportsDeliveryExpiry || settings.UsePreparedContract);
        Parameter(command, "maximum", DbType.Int64, settings.MaximumRetainedEnvelopeBytes);
        bool requireGuard = false;
        for (int attempt = 0; ; attempt++)
        {
            await using (DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                if (!await reader.ReadAsync(token).ConfigureAwait(false) || !reader.GetBoolean(0)
                    || (requireGuard && !reader.GetBoolean(1)))
                {
                    throw new InvalidOperationException("The selected messaging schema version is unsupported.");
                }

                if (!reader.IsDBNull(3))
                {
                    return binding is null ? null : ReadLifetime(reader, binding, 4);
                }

                if (!reader.IsDBNull(2) && reader.GetBoolean(2))
                {
                    throw new MessageStorageCapacityException();
                }
                if (!reader.IsDBNull(2) || attempt != 0)
                {
                    throw new InvalidOperationException("Messaging storage capacity mode differs from the owner's immutable deployed mode.");
                }

                requireGuard = reader.GetBoolean(1);
            }

            // No budget, no debit and no outgoing row. Arbitrate first use and observe the winner on a fresh snapshot.
            await using DbCommand initialize = Command(connection, transaction, $"""
                INSERT INTO {Budget}(application, environment, maximum_bytes) VALUES (@application, @environment, @maximum)
                ON CONFLICT (application, environment) DO NOTHING RETURNING true
                """);
            AddOwner(initialize, record.Application, record.Environment);
            Parameter(initialize, "maximum", DbType.Int64, settings.MaximumRetainedEnvelopeBytes);
            await initialize.ExecuteScalarAsync(token).ConfigureAwait(false);
        }
    }
}
