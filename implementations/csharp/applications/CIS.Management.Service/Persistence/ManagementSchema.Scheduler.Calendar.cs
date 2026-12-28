using System.Data.Common;

namespace CIS.Management.Service.Persistence;

public static partial class ManagementSchema
{
    private static async Task InstallSchedulerCalendarAsync(DbConnection connection, DbTransaction transaction,
        string schema, CancellationToken token)
    {
        string T(string name) => ManagementSql.Table(schema, name);
        await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
            CREATE TABLE {T("scheduler_calendar")} (
                application_id uuid NOT NULL, trigger_id uuid NOT NULL,
                active_revision bigint NOT NULL CHECK(active_revision>0),
                control_revision bigint NOT NULL CHECK(control_revision>0),
                calendar_body bytea NOT NULL CHECK(octet_length(calendar_body)<=16384),
                calendar_digest bytea NOT NULL CHECK(octet_length(calendar_digest)=32),
                boundary_utc timestamptz NOT NULL, last_scheduled_utc timestamptz NULL,
                next_due_utc timestamptz NULL, last_scan_utc timestamptz NOT NULL,
                last_scheduled_text text COLLATE "C" NULL CHECK(octet_length(last_scheduled_text)=28),
                next_due_text text COLLATE "C" NULL CHECK(octet_length(next_due_text)=28),
                paused boolean NOT NULL, resumed boolean NOT NULL DEFAULT false,
                pause_reason text COLLATE "C" NULL CHECK(octet_length(pause_reason)<=128),
                designated_application_id uuid NULL, designated_task_id uuid NULL,
                predecessor_run_id uuid NULL REFERENCES {T("scheduler_run")}(run_id),
                predecessor_handled boolean NOT NULL DEFAULT false,
                superseded_count bigint NULL CHECK(superseded_count>=0),
                logical_bytes bigint NOT NULL CHECK(logical_bytes>0),
                PRIMARY KEY(application_id,trigger_id),
                CHECK((designated_application_id IS NULL)=(designated_task_id IS NULL)),
                CHECK((last_scheduled_utc IS NULL)=(last_scheduled_text IS NULL)),
                CHECK((next_due_utc IS NULL)=(next_due_text IS NULL)),
                FOREIGN KEY(application_id,trigger_id,active_revision)
                    REFERENCES {T("scheduler_trigger_revision")}(application_id,trigger_id,revision),
                FOREIGN KEY(designated_application_id,designated_task_id)
                    REFERENCES {T("scheduler_task")}(application_id,task_id));
            CREATE INDEX scheduler_calendar_due ON {T("scheduler_calendar")}(next_due_utc,application_id,trigger_id)
                WHERE NOT paused;
            """);
        await command.ExecuteNonQueryAsync(token);
    }
}
