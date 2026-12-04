using System.Data.Common;

namespace CIS.Persistence.PostgreSql;

public sealed partial class PostgreSqlMigrationContext
{
    /// <summary>Observes whether this schema has recorded a specific module step.</summary>
    /// <remarks>A recorded identity can require a compatible target to verify installed behavior that its manifest does not install.</remarks>
    public async Task<bool> HasRecordedStepAsync(string module, string step, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(module);
        ArgumentException.ThrowIfNullOrWhiteSpace(step);
        string table = QuoteIdentifier(Schema) + ".cis_migration_history";
        await using (DbCommand inventory = Command("SELECT to_regclass(@table) IS NOT NULL", ("table", table)))
        {
            if (await inventory.ExecuteScalarAsync(token).ConfigureAwait(false) is not true)
            {
                return false;
            }
        }

        await using DbCommand history = Command($"""
            SELECT EXISTS (SELECT 1 FROM {table} WHERE module = @module AND step = @step)
            """, ("module", module), ("step", step));
        return await history.ExecuteScalarAsync(token).ConfigureAwait(false) is true;
    }
}
