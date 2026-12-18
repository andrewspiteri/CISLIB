using System.Data.Common;

namespace CIS.Persistence.PostgreSql;

/// <summary>Verified concurrent-index preparation and recovery for module-owned PostgreSQL indexes.</summary>
public static class PostgreSqlMigrationIndex
{
    /// <summary>Creates a missing index or recreates an invalid index with the same packaged definition.</summary>
    public static async Task ApplyAsync(PostgreSqlMigrationContext context, string name, string definition, string createSql,
        CancellationToken cancellationToken)
    {
        if (context.Transaction is not null)
        {
            throw new PostgreSqlMigrationException("Concurrent index changes require a nontransactional step.");
        }
        bool? valid = await IsValidAsync(context, name, definition, cancellationToken).ConfigureAwait(false);
        if (valid is true)
        {
            return;
        }
        if (valid is false)
        {
            string index = PostgreSqlMigrationContext.QuoteIdentifier(context.Schema) + "." + PostgreSqlMigrationContext.QuoteIdentifier(name);
            await using DbCommand drop = context.Command($"DROP INDEX CONCURRENTLY {index}");
            _ = await drop.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await using DbCommand create = context.Command(createSql);
        _ = await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await VerifyAsync(context, name, definition, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Requires a valid, ready, live index matching the exact packaged catalog definition.</summary>
    public static async Task VerifyAsync(PostgreSqlMigrationContext context, string name, string definition, CancellationToken cancellationToken)
    {
        if (await IsValidAsync(context, name, definition, cancellationToken).ConfigureAwait(false) is not true)
        {
            throw new PostgreSqlMigrationException($"Required index {name} is missing, invalid or interrupted.");
        }
    }

    private static async Task<bool?> IsValidAsync(PostgreSqlMigrationContext context, string name, string definition, CancellationToken token)
    {
        _ = PostgreSqlMigrationContext.QuoteIdentifier(name);
        await using DbCommand command = context.Command("""
            SELECT pg_get_indexdef(c.oid), i.indisvalid AND i.indisready AND i.indislive
            FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
            LEFT JOIN pg_index i ON i.indexrelid=c.oid
            WHERE n.nspname=@schema AND c.relname=@name
            """, ("schema", context.Schema), ("name", name));
        await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
        {
            return null;
        }
        if (reader.IsDBNull(0) || reader.GetString(0) != definition || reader.IsDBNull(1))
        {
            throw new PostgreSqlMigrationException($"The object named {name} does not match the packaged index definition.");
        }
        return reader.GetBoolean(1);
    }
}
