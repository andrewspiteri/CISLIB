using System.Data.Common;

namespace CIS.Management.Service.Persistence;

public static partial class ManagementSchema
{
    private static async Task InstallSchedulerWorkerDiagnosticsAsync(DbConnection connection, DbTransaction transaction,
        string schema, CancellationToken cancellationToken)
    {
        string run = ManagementSql.Table(schema, "scheduler_run");
        await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
            ALTER TABLE {run} ADD COLUMN worker_waiting_body bytea NULL,
                ADD COLUMN worker_waiting_bytes bigint NOT NULL DEFAULT 0;
            ALTER TABLE {run} ADD CONSTRAINT scheduler_worker_waiting_bound
                CHECK(worker_waiting_body IS NULL OR octet_length(worker_waiting_body) BETWEEN 1 AND 1024),
                ADD CONSTRAINT scheduler_worker_waiting_charge
                CHECK(worker_waiting_bytes=CASE WHEN worker_waiting_body IS NULL THEN 0 ELSE octet_length(worker_waiting_body)+128 END);
            """);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
