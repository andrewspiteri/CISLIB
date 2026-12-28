using System.Data.Common;
using CIS.Management.Wire;

namespace CIS.Management.Service.Persistence;

public static partial class ManagementSchema
{
    private static async Task InstallSchedulerHistoryAsync(DbConnection connection, DbTransaction transaction,
        string schema, CancellationToken cancellationToken)
    {
        string T(string name) => ManagementSql.Table(schema, name);
        await using (DbCommand retained = ManagementSql.Command(connection, transaction,
            $"SELECT run_id,application_id,state,octet_length(body),body FROM {T("scheduler_run")} ORDER BY run_id"))
        await using (DbDataReader reader = await retained.ExecuteReaderAsync(System.Data.CommandBehavior.SequentialAccess, cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                Guid run = reader.GetGuid(0);
                Guid app = reader.GetGuid(1);
                string state = reader.GetString(2);
                int bytes = reader.GetInt32(3);
                if (bytes is < 1 or > 1048576)
                {
                    throw new ManagementSchemaException("The retained Scheduler run exceeds its existing bound.");
                }
                ManagementSchedulerRun? value = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerRun>(reader.GetFieldValue<byte[]>(4));
                if (value is null || value.RunId != run.ToString("D") || value.ApplicationId != app.ToString("D") || value.State != state)
                {
                    throw new ManagementSchemaException("The retained Scheduler run is unreadable or conflicts with its native identity.");
                }
            }
        }
        await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
            ALTER TABLE {T("scheduler_run")} DROP CONSTRAINT scheduler_run_run_id_fkey;
            ALTER TABLE {T("scheduler_run")} ADD COLUMN business_attempts_used integer NOT NULL DEFAULT 0 CHECK(business_attempts_used BETWEEN 0 AND 16),
                ADD COLUMN terminal_established boolean NOT NULL DEFAULT false,
                ADD COLUMN all_settled boolean NOT NULL DEFAULT false,
                ADD COLUMN history_pruned boolean NOT NULL DEFAULT false,
                ADD COLUMN completed_at timestamptz NULL,
                ADD COLUMN provenance_body bytea NOT NULL DEFAULT decode('7b227374617465223a22756e6b6e6f776e227d','hex') CHECK(octet_length(provenance_body)<=16384);
            ALTER TABLE {T("scheduler_run")} ADD CONSTRAINT scheduler_run_provenance_budget
                CHECK(octet_length(body)+octet_length(provenance_body)<=record_byte_limit);
            UPDATE {T("scheduler_run")} SET terminal_established=true,all_settled=true,
                completed_at=(convert_from(body,'UTF8')::jsonb->>'completedAtUtc')::timestamptz
                WHERE state='cancelled' AND ordinary_records_used=0;
            CREATE TABLE {T("scheduler_attempt")} (
                run_id uuid NOT NULL REFERENCES {T("scheduler_run")}(run_id), attempt_id uuid NOT NULL,
                number bigint NOT NULL CHECK(number BETWEEN 1 AND 65),
                admission_kind text COLLATE "C" NOT NULL CHECK(admission_kind IN ('execution','terminalReconciliation')),
                admission_digest bytea NOT NULL CHECK(octet_length(admission_digest)=32),
                body bytea NOT NULL, report_body bytea NULL,
                report_digest bytea NULL CHECK(report_digest IS NULL OR octet_length(report_digest)=32),
                report_sequence bigint NOT NULL DEFAULT 0 CHECK(report_sequence>=0),
                terminal_sequence bigint NULL CHECK(terminal_sequence IS NULL OR terminal_sequence>0),
                terminal_digest bytea NULL CHECK(terminal_digest IS NULL OR octet_length(terminal_digest)=32),
                terminal_received_at timestamptz NULL,
                last_progress_at timestamptz NULL,
                record_byte_limit integer NOT NULL CHECK(record_byte_limit BETWEEN 1 AND 1048576),
                CHECK(octet_length(body)+coalesce(octet_length(report_body),0)<=record_byte_limit),
                logical_bytes bigint NOT NULL CHECK(logical_bytes=octet_length(body)+coalesce(octet_length(report_body),0)+256),
                PRIMARY KEY(run_id,attempt_id), UNIQUE(run_id,number));
            CREATE INDEX scheduler_attempt_id ON {T("scheduler_attempt")}(attempt_id,run_id);
            CREATE INDEX scheduler_run_terminal_history ON {T("scheduler_run")}(completed_at,run_id)
                WHERE terminal_established AND all_settled;
            CREATE TABLE {T("scheduler_daily_aggregate")} (
                application_id uuid NOT NULL, task_id uuid NOT NULL,
                execution_scope text COLLATE "C" NOT NULL, job_id text COLLATE "C" NOT NULL,
                day date NOT NULL, outcome text COLLATE "C" NOT NULL, run_count bigint NOT NULL CHECK(run_count>0),
                logical_bytes bigint NOT NULL CHECK(logical_bytes>0),
                PRIMARY KEY(application_id,task_id,execution_scope,job_id,day,outcome));
            """);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
