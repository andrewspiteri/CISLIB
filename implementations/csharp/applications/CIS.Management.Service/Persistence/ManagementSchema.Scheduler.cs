using System.Data;
using System.Data.Common;
using System.Globalization;
using CIS.Management.Wire;

namespace CIS.Management.Service.Persistence;

public static partial class ManagementSchema
{
    // Installed only by the explicit deployment migration. A null quota/digest is deliberately unselected.
    private static string SchedulerInstallation(string schema)
    {
        string T(string name) => ManagementSql.Table(schema, name);
        return $"""
            CREATE TABLE {T("scheduler_catalog")} (
                singleton boolean PRIMARY KEY CHECK(singleton), catalog_id uuid NOT NULL UNIQUE,
                revision bigint NOT NULL DEFAULT 1 CHECK(revision>0), manifest_digest text COLLATE "C" NULL,
                quota_bytes bigint NULL CHECK(quota_bytes>0), used_bytes bigint NOT NULL DEFAULT 0 CHECK(used_bytes>=0),
                metadata_bytes bigint NOT NULL DEFAULT 0 CHECK(metadata_bytes>=0),
                CHECK((manifest_digest IS NULL)=(quota_bytes IS NULL)), CHECK(quota_bytes IS NULL OR used_bytes<=quota_bytes));
            INSERT INTO {T("scheduler_catalog")}(singleton,catalog_id) VALUES(true,@scheduler_catalog_id);
            CREATE TABLE {T("scheduler_definition")} (
                key_text text COLLATE "C" PRIMARY KEY, owner_application text COLLATE "C" NOT NULL,
                kind text COLLATE "C" NOT NULL, execution_scope text COLLATE "C" NOT NULL,
                definition_id text COLLATE "C" NOT NULL, definition_version bigint NOT NULL CHECK(definition_version>0),
                body bytea NOT NULL CHECK(octet_length(body)<=65536), digest bytea NOT NULL CHECK(octet_length(digest)=32),
                available boolean NOT NULL, logical_bytes bigint NOT NULL CHECK(logical_bytes>0),
                UNIQUE(owner_application,kind,execution_scope,definition_id,definition_version));
            CREATE TABLE {T("scheduler_trigger")} (
                application_id uuid NOT NULL REFERENCES {T("management_application")}(application_id), trigger_id uuid NOT NULL,
                revision bigint NOT NULL CHECK(revision>0), change_revision bigint NOT NULL CHECK(change_revision>0), state text COLLATE "C" NOT NULL,
                PRIMARY KEY(application_id,trigger_id));
            CREATE TABLE {T("scheduler_trigger_revision")} (
                application_id uuid NOT NULL, trigger_id uuid NOT NULL, revision bigint NOT NULL CHECK(revision>0),
                definition_key text COLLATE "C" NOT NULL REFERENCES {T("scheduler_definition")}(key_text),
                body bytea NOT NULL CHECK(octet_length(body)<=1048576), identity_body bytea NULL CHECK(octet_length(identity_body)<=8192),
                adoption_body bytea NOT NULL CHECK(octet_length(adoption_body)<=16384), adoption_finalized boolean NOT NULL,
                logical_bytes bigint NOT NULL CHECK(logical_bytes>0),
                PRIMARY KEY(application_id,trigger_id,revision),
                FOREIGN KEY(application_id,trigger_id) REFERENCES {T("scheduler_trigger")}(application_id,trigger_id));
            CREATE TABLE {T("scheduler_task")} (
                application_id uuid NOT NULL REFERENCES {T("management_application")}(application_id), task_id uuid NOT NULL,
                desired_revision bigint NOT NULL CHECK(desired_revision>0), active_revision bigint NULL CHECK(active_revision>0),
                change_revision bigint NOT NULL CHECK(change_revision>0), state text COLLATE "C" NOT NULL,
                trigger_application_id uuid NOT NULL, trigger_id uuid NOT NULL, revalidation_required boolean NOT NULL DEFAULT true,
                PRIMARY KEY(application_id,task_id),
                FOREIGN KEY(trigger_application_id,trigger_id) REFERENCES {T("scheduler_trigger")}(application_id,trigger_id));
            CREATE INDEX scheduler_task_source ON {T("scheduler_task")}(trigger_application_id,trigger_id);
            CREATE TABLE {T("scheduler_task_revision")} (
                application_id uuid NOT NULL, task_id uuid NOT NULL, revision bigint NOT NULL CHECK(revision>0),
                trigger_application_id uuid NOT NULL, trigger_id uuid NOT NULL,
                definition_key text COLLATE "C" NOT NULL REFERENCES {T("scheduler_definition")}(key_text),
                body bytea NOT NULL CHECK(octet_length(body)<=1048576), identity_body bytea NULL CHECK(octet_length(identity_body)<=8192),
                trigger_revision bigint NOT NULL CHECK(trigger_revision>0), validation_digest text COLLATE "C" NULL,
                adoption_body bytea NOT NULL CHECK(octet_length(adoption_body)<=16384), adoption_finalized boolean NOT NULL DEFAULT false,
                logical_bytes bigint NOT NULL CHECK(logical_bytes>0), PRIMARY KEY(application_id,task_id,revision),
                FOREIGN KEY(application_id,task_id) REFERENCES {T("scheduler_task")}(application_id,task_id),
                CONSTRAINT scheduler_task_revision_trigger_source FOREIGN KEY(trigger_application_id,trigger_id,trigger_revision)
                    REFERENCES {T("scheduler_trigger_revision")}(application_id,trigger_id,revision));
            CREATE INDEX scheduler_task_revision_source ON {T("scheduler_task_revision")}(trigger_application_id,trigger_id);
            CREATE TABLE {T("scheduler_settings_reference")} (
                owner_kind text COLLATE "C" NOT NULL, application_id uuid NOT NULL, object_id uuid NOT NULL,
                revision bigint NOT NULL CHECK(revision>0),
                binding_id uuid NOT NULL REFERENCES {T("configuration_binding")}(binding_id),
                assignment_generation bigint NOT NULL CHECK(assignment_generation>0),
                release_id uuid NOT NULL REFERENCES {T("configuration_release")}(release_id) ON DELETE RESTRICT,
                PRIMARY KEY(owner_kind,application_id,object_id,revision,release_id));
            CREATE INDEX scheduler_settings_release ON {T("scheduler_settings_reference")}(release_id);
            CREATE INDEX scheduler_settings_binding ON {T("scheduler_settings_reference")}(binding_id);
            ALTER TABLE {T("scheduler_trigger")} ADD CONSTRAINT scheduler_trigger_current_revision
                FOREIGN KEY(application_id,trigger_id,revision)
                REFERENCES {T("scheduler_trigger_revision")}(application_id,trigger_id,revision) DEFERRABLE INITIALLY DEFERRED;
            ALTER TABLE {T("scheduler_task")} ADD CONSTRAINT scheduler_task_desired_revision
                FOREIGN KEY(application_id,task_id,desired_revision)
                REFERENCES {T("scheduler_task_revision")}(application_id,task_id,revision) DEFERRABLE INITIALLY DEFERRED;
            ALTER TABLE {T("scheduler_task")} ADD CONSTRAINT scheduler_task_active_revision
                FOREIGN KEY(application_id,task_id,active_revision)
                REFERENCES {T("scheduler_task_revision")}(application_id,task_id,revision) DEFERRABLE INITIALLY DEFERRED;
            CREATE TABLE {T("scheduler_run_capsule")} (
                run_id uuid PRIMARY KEY, application_id uuid NOT NULL, task_id uuid NOT NULL,
                task_revision bigint NOT NULL CHECK(task_revision>0), body bytea NOT NULL CHECK(octet_length(body)<=262144),
                digest bytea NOT NULL CHECK(octet_length(digest)=32), logical_bytes bigint NOT NULL CHECK(logical_bytes>0),
                FOREIGN KEY(application_id,task_id,task_revision) REFERENCES {T("scheduler_task_revision")}(application_id,task_id,revision));
            CREATE TABLE {T("scheduler_registration_reference")} (
                owner_kind text COLLATE "C" NOT NULL, application_id uuid NOT NULL, object_id uuid NOT NULL,
                revision bigint NOT NULL CHECK(revision>0),
                registration_id uuid NOT NULL REFERENCES {T("management_registration")}(registration_id) ON DELETE RESTRICT,
                PRIMARY KEY(owner_kind,application_id,object_id,revision,registration_id));
            """;
    }

    private static async Task InstallSchedulerTaskSourceReferencesAsync(DbConnection connection, DbTransaction transaction,
        string schema, CancellationToken cancellationToken)
    {
        string revisions = ManagementSql.Table(schema, "scheduler_task_revision");
        string triggers = ManagementSql.Table(schema, "scheduler_trigger_revision");
        await using (DbCommand columns = ManagementSql.Command(connection, transaction, $"""
            ALTER TABLE {revisions} ADD COLUMN IF NOT EXISTS trigger_application_id uuid;
            ALTER TABLE {revisions} ADD COLUMN IF NOT EXISTS trigger_id uuid
            """))
        {
            await columns.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await using (DbCommand shape = ManagementSql.Command(connection, transaction, """
            SELECT count(*)=3 AND bool_and(atttypid=CASE WHEN attname='trigger_revision'
                THEN 'bigint'::regtype ELSE 'uuid'::regtype END)
            FROM pg_attribute WHERE attrelid=CAST(@relation AS regclass) AND NOT attisdropped
                AND attname IN ('trigger_application_id','trigger_id','trigger_revision')
            """, ("relation", revisions)))
        {
            if (await shape.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not true)
            {
                throw new ManagementSchemaException("The retained Scheduler source-reference columns have an incompatible layout.");
            }
        }

        // PostgreSQL jsonb would accept duplicate properties and incomplete snapshots.
        // Stream one bounded retained body through the same strict reader as ordinary
        // Scheduler inspection before using its source; never rewrite its original bytes.
        await using (DbCommand snapshots = ManagementSql.Command(connection, transaction,
            $"SELECT revision,octet_length(body),body FROM {revisions} ORDER BY application_id,task_id,revision"))
        await using (DbDataReader reader = await snapshots.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string revision = reader.GetInt64(0).ToString(CultureInfo.InvariantCulture);
                int length = reader.GetInt32(1);
                if (length < 1 || length > ManagementSchedulerLimits.MaximumHttpBytes)
                {
                    throw new ManagementSchemaException("The retained Scheduler task snapshot exceeds its bounded contract.");
                }
                byte[] body = reader.GetFieldValue<byte[]>(2);
                ManagementSchedulerTaskSnapshot? snapshot = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerTaskSnapshot>(body);
                if (snapshot is null || snapshot.Revision != revision)
                {
                    throw new ManagementSchemaException("The retained Scheduler task snapshot is unreadable or conflicts with its revision.");
                }
            }
        }

        // Each immutable revision owns its source. The Task's desired source can already
        // differ from its still-active revision and must never rewrite historical intent.
        await using (DbCommand validate = ManagementSql.Command(connection, transaction, $"""
            SELECT EXISTS(SELECT 1 FROM {revisions} r CROSS JOIN LATERAL (
                SELECT (convert_from(r.body,'UTF8')::jsonb -> 'definition' -> 'trigger' ->> 'applicationId')::uuid AS application_id,
                    (convert_from(r.body,'UTF8')::jsonb -> 'definition' -> 'trigger' ->> 'triggerId')::uuid AS trigger_id) source
                WHERE source.application_id IS NULL OR source.trigger_id IS NULL OR r.trigger_revision IS NULL
                    OR source.application_id='00000000-0000-0000-0000-000000000000'::uuid
                    OR source.trigger_id='00000000-0000-0000-0000-000000000000'::uuid
                    OR (r.trigger_application_id IS NOT NULL AND r.trigger_application_id<>source.application_id)
                    OR (r.trigger_id IS NOT NULL AND r.trigger_id<>source.trigger_id)
                    OR NOT EXISTS(SELECT 1 FROM {triggers} t WHERE t.application_id=source.application_id
                        AND t.trigger_id=source.trigger_id AND t.revision=r.trigger_revision))
            """))
        {
            if (await validate.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not false)
            {
                throw new ManagementSchemaException("The retained Scheduler source reference is missing or conflicts with its immutable revision.");
            }
        }
        await using (DbCommand backfill = ManagementSql.Command(connection, transaction, $"""
            UPDATE {revisions} SET
                trigger_application_id=(convert_from(body,'UTF8')::jsonb -> 'definition' -> 'trigger' ->> 'applicationId')::uuid,
                trigger_id=(convert_from(body,'UTF8')::jsonb -> 'definition' -> 'trigger' ->> 'triggerId')::uuid
            WHERE trigger_application_id IS NULL OR trigger_id IS NULL;
            ALTER TABLE {revisions} ALTER COLUMN trigger_application_id SET NOT NULL;
            ALTER TABLE {revisions} ALTER COLUMN trigger_id SET NOT NULL;
            ALTER TABLE {revisions} ALTER COLUMN trigger_revision SET NOT NULL
            """))
        {
            await backfill.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await using (DbCommand constraint = ManagementSql.Command(connection, transaction, """
            SELECT EXISTS(SELECT 1 FROM pg_constraint c
                WHERE c.conrelid=CAST(@relation AS regclass) AND c.confrelid=CAST(@target AS regclass)
                    AND c.contype='f' AND c.convalidated AND c.confdeltype='a' AND c.confupdtype='a'
                    AND c.conkey=ARRAY[
                        (SELECT attnum FROM pg_attribute WHERE attrelid=c.conrelid AND attname='trigger_application_id' AND NOT attisdropped),
                        (SELECT attnum FROM pg_attribute WHERE attrelid=c.conrelid AND attname='trigger_id' AND NOT attisdropped),
                        (SELECT attnum FROM pg_attribute WHERE attrelid=c.conrelid AND attname='trigger_revision' AND NOT attisdropped)]::smallint[]
                    AND c.confkey=ARRAY[
                        (SELECT attnum FROM pg_attribute WHERE attrelid=c.confrelid AND attname='application_id' AND NOT attisdropped),
                        (SELECT attnum FROM pg_attribute WHERE attrelid=c.confrelid AND attname='trigger_id' AND NOT attisdropped),
                        (SELECT attnum FROM pg_attribute WHERE attrelid=c.confrelid AND attname='revision' AND NOT attisdropped)]::smallint[])
            """, ("relation", revisions), ("target", triggers)))
        {
            if (await constraint.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not true)
            {
                await using DbCommand install = ManagementSql.Command(connection, transaction, $"""
                    ALTER TABLE {revisions} ADD CONSTRAINT scheduler_task_revision_trigger_source
                        FOREIGN KEY(trigger_application_id,trigger_id,trigger_revision)
                        REFERENCES {triggers}(application_id,trigger_id,revision)
                    """);
                await install.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        await using DbCommand index = ManagementSql.Command(connection, transaction,
            $"CREATE INDEX IF NOT EXISTS scheduler_task_revision_source ON {revisions}(trigger_application_id,trigger_id)");
        await index.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
