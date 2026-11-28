using System.Data.Common;

namespace CIS.Management.Service.Persistence;

public static partial class ManagementSchema
{
    private static async Task InstallSchedulerAdmissionAsync(DbConnection connection, DbTransaction transaction,
        string schema, CancellationToken cancellationToken)
    {
        string T(string name) => ManagementSql.Table(schema, name);
        await using DbCommand command = ManagementSql.Command(connection, transaction, $"""
            CREATE TABLE {T("scheduler_event")} (
                application_id uuid NOT NULL, trigger_id uuid NOT NULL, event_id uuid NOT NULL,
                event_scope text COLLATE "C" NOT NULL DEFAULT '' CHECK(octet_length(event_scope)<=73),
                trigger_revision bigint NOT NULL CHECK(trigger_revision>0),
                semantic_digest bytea NOT NULL CHECK(octet_length(semantic_digest)=32),
                body bytea NOT NULL CHECK(octet_length(body)<=1048576),
                receipt_body bytea NOT NULL CHECK(octet_length(receipt_body)<=65536),
                receipt_targets bytea NOT NULL CHECK(octet_length(receipt_targets)<=16384),
                manual_task_id uuid NULL, accepted_at timestamptz NOT NULL,
                logical_bytes bigint NOT NULL CHECK(logical_bytes>0),
                PRIMARY KEY(application_id,trigger_id,event_id,event_scope),
                FOREIGN KEY(application_id,trigger_id,trigger_revision)
                    REFERENCES {T("scheduler_trigger_revision")}(application_id,trigger_id,revision));
            CREATE TABLE {T("scheduler_run")} (
                run_id uuid PRIMARY KEY REFERENCES {T("scheduler_run_capsule")}(run_id),
                application_id uuid NOT NULL, task_id uuid NOT NULL, task_revision bigint NOT NULL CHECK(task_revision>0),
                trigger_application_id uuid NOT NULL, trigger_id uuid NOT NULL, event_id uuid NOT NULL,
                event_scope text COLLATE "C" NOT NULL DEFAULT '' CHECK(octet_length(event_scope)<=73),
                state text COLLATE "C" NOT NULL CHECK(state IN ('pending','admitted','running','retryPending','succeeded','failed','cancelled','outcomeUnknown')),
                body bytea NOT NULL CHECK(octet_length(body)<=1048576),
                cancellation_requested boolean NOT NULL DEFAULT false, control_revision bigint NOT NULL DEFAULT 1 CHECK(control_revision>0),
                control_reserved_bytes bigint NOT NULL CHECK(control_reserved_bytes>=0),
                ordinary_record_limit integer NOT NULL DEFAULT 64 CHECK(ordinary_record_limit=64),
                ordinary_records_used integer NOT NULL DEFAULT 0 CHECK(ordinary_records_used BETWEEN 0 AND 64),
                ordinary_reserved_bytes bigint NOT NULL CHECK(ordinary_reserved_bytes>=0),
                terminal_record_limit integer NOT NULL DEFAULT 1 CHECK(terminal_record_limit=1),
                terminal_records_used integer NOT NULL DEFAULT 0 CHECK(terminal_records_used BETWEEN 0 AND 1),
                terminal_reserved_bytes bigint NOT NULL CHECK(terminal_reserved_bytes>=0),
                record_byte_limit integer NOT NULL CHECK(record_byte_limit BETWEEN 1 AND 1048576),
                CHECK(octet_length(body)+control_reserved_bytes=record_byte_limit),
                logical_bytes bigint NOT NULL CHECK(logical_bytes>0),
                UNIQUE(application_id,task_id,run_id),
                UNIQUE(trigger_application_id,trigger_id,event_id,event_scope,application_id,task_id),
                FOREIGN KEY(application_id,task_id,task_revision)
                    REFERENCES {T("scheduler_task_revision")}(application_id,task_id,revision),
                FOREIGN KEY(trigger_application_id,trigger_id,event_id,event_scope)
                    REFERENCES {T("scheduler_event")}(application_id,trigger_id,event_id,event_scope));
            CREATE INDEX scheduler_run_task ON {T("scheduler_run")}(application_id,task_id,run_id);
            CREATE INDEX scheduler_run_source ON {T("scheduler_run")}(trigger_application_id,trigger_id,event_id,run_id);
            CREATE INDEX scheduler_run_unsettled ON {T("scheduler_run")}(run_id)
                WHERE state NOT IN ('succeeded','failed','cancelled');
            CREATE TABLE {T("scheduler_manual_event")} (
                application_id uuid NOT NULL, task_id uuid NOT NULL, event_id uuid NOT NULL,
                semantic_digest bytea NOT NULL CHECK(octet_length(semantic_digest)=32),
                trigger_application_id uuid NOT NULL, trigger_id uuid NOT NULL,
                event_scope text COLLATE "C" NOT NULL CHECK(octet_length(event_scope)<=73),
                logical_bytes bigint NOT NULL CHECK(logical_bytes>0),
                PRIMARY KEY(application_id,task_id,event_id),
                FOREIGN KEY(application_id,task_id) REFERENCES {T("scheduler_task")}(application_id,task_id),
                FOREIGN KEY(trigger_application_id,trigger_id,event_id,event_scope)
                    REFERENCES {T("scheduler_event")}(application_id,trigger_id,event_id,event_scope));
            """);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
