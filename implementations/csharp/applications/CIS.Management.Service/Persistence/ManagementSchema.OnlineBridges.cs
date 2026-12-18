using System.Data.Common;
using CIS.Persistence.PostgreSql;

namespace CIS.Management.Service.Persistence;

public static partial class ManagementSchema
{
    private static string ReleaseHistoryStructureSql(string schema)
    {
        string T(string name) => ManagementSql.Table(schema, name);
        return $"""
            CREATE TABLE {T("rule_engine_release_history")} (
                release_id uuid PRIMARY KEY,
                ruleset_key uuid NOT NULL,
                version_id uuid NOT NULL,
                FOREIGN KEY (ruleset_key,version_id) REFERENCES {T("rule_engine_deployed_version")}(ruleset_key,version_id));
            """;
    }

    private static string ReleaseHistoryBridgeSql(string schema)
    {
        string T(string name) => ManagementSql.Table(schema, name);
        return $"""
            ALTER TABLE {T("rule_engine_release_history")}
                ADD COLUMN pending_cleanup_credit boolean NOT NULL DEFAULT false;

            CREATE FUNCTION {T("management_preserve_legacy_release_link")}() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $bridge$
            BEGIN
                INSERT INTO {T("rule_engine_release_history")}(release_id,ruleset_key,version_id)
                VALUES(NEW.release_id,NEW.ruleset_key,NEW.version_id) ON CONFLICT(release_id) DO NOTHING;
                IF FOUND THEN
                    UPDATE {T("configuration_release")} SET logical_bytes=logical_bytes-{RuleEngineReleaseHistoryBytes}
                        WHERE release_id=NEW.release_id;
                END IF;
                RETURN NULL;
            END;
            $bridge$;
            CREATE CONSTRAINT TRIGGER management_preserve_legacy_release_link
                AFTER INSERT ON {T("rule_engine_deployment_release")} DEFERRABLE INITIALLY DEFERRED
                FOR EACH ROW EXECUTE FUNCTION {T("management_preserve_legacy_release_link")}();

            CREATE FUNCTION {T("management_capture_pending_release_cleanup")}() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $bridge$
            BEGIN
                INSERT INTO {T("rule_engine_release_history")}(release_id,ruleset_key,version_id,pending_cleanup_credit)
                SELECT release_id,ruleset_key,version_id,true FROM {T("rule_engine_deployment_release")}
                    WHERE release_id=OLD.release_id ON CONFLICT(release_id) DO NOTHING;
                IF FOUND AND OLD.logical_bytes<={RuleEngineReleaseHistoryBytes} THEN
                    RAISE EXCEPTION 'Invalid legacy Management release charge';
                END IF;
                RETURN OLD;
            END;
            $bridge$;
            CREATE TRIGGER management_capture_pending_release_cleanup
                BEFORE DELETE ON {T("configuration_release")}
                FOR EACH ROW EXECUTE FUNCTION {T("management_capture_pending_release_cleanup")}();

            CREATE FUNCTION {T("management_settle_release_cleanup_credit")}() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $bridge$
            BEGIN
                UPDATE {T("configuration_catalog")} SET used_bytes=used_bytes+{RuleEngineReleaseHistoryBytes} WHERE singleton;
                UPDATE {T("rule_engine_release_history")} SET pending_cleanup_credit=false WHERE release_id=NEW.release_id;
                RETURN NULL;
            END;
            $bridge$;
            CREATE CONSTRAINT TRIGGER management_settle_release_cleanup_credit
                AFTER INSERT ON {T("rule_engine_release_history")} DEFERRABLE INITIALLY DEFERRED
                FOR EACH ROW WHEN (NEW.pending_cleanup_credit)
                EXECUTE FUNCTION {T("management_settle_release_cleanup_credit")}();
            """;
    }

    private static string ReleaseHistoryBatchSql(string schema)
    {
        string T(string name) => ManagementSql.Table(schema, name);
        return $"""
            WITH pending AS (
                SELECT l.release_id,l.ruleset_key,l.version_id FROM {T("rule_engine_deployment_release")} l
                WHERE NOT EXISTS (SELECT 1 FROM {T("rule_engine_release_history")} h WHERE h.release_id=l.release_id)
                ORDER BY l.release_id LIMIT @batch_size
            ), transferred AS (
                INSERT INTO {T("rule_engine_release_history")}(release_id,ruleset_key,version_id)
                SELECT release_id,ruleset_key,version_id FROM pending ON CONFLICT(release_id) DO NOTHING
                RETURNING release_id
            ), accounted AS (
                UPDATE {T("configuration_release")} r SET logical_bytes=r.logical_bytes-{RuleEngineReleaseHistoryBytes}
                    FROM transferred t WHERE r.release_id=t.release_id RETURNING r.release_id
            )
            SELECT (SELECT count(*)::integer FROM transferred),(SELECT count(*)::integer FROM accounted);
            """;
    }

    private static async Task<bool> BackfillReleaseHistoryAsync(PostgreSqlMigrationContext context, CancellationToken cancellationToken)
    {
        // Match the native publication/cleanup owner. A committed history row is the checkpoint.
        await using (DbCommand catalog = context.Command(CatalogBatchLockSql(context.Schema)))
        {
            if (await catalog.ExecuteScalarAsync(cancellationToken) is not true)
            {
                throw new PostgreSqlMigrationException("The Management catalog authority is missing.");
            }
        }
        await using DbCommand batch = context.Command(ReleaseHistoryBatchSql(context.Schema), ("batch_size", context.BatchSize));
        await using DbDataReader progress = await batch.ExecuteReaderAsync(cancellationToken);
        if (!await progress.ReadAsync(cancellationToken) || progress.GetInt32(0) != progress.GetInt32(1))
        {
            throw new PostgreSqlMigrationException("The Management batch could not transfer each retained release charge.");
        }
        return progress.GetInt32(1) == context.BatchSize;
    }

    private static string CounterVisibilityBridgeSql(string schema)
    {
        string T(string name) => ManagementSql.Table(schema, name);
        return $"""
            CREATE FUNCTION {T("management_assign_counter_visibility")}() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $bridge$
            BEGIN
                SELECT edit_revision+1 INTO STRICT NEW.counter_visible_from_revision
                    FROM {T("rule_engine_ruleset")} WHERE ruleset_key=NEW.ruleset_key FOR UPDATE;
                RETURN NEW;
            END;
            $bridge$;
            CREATE TRIGGER management_assign_counter_visibility
                BEFORE INSERT ON {T("rule_engine_identity")} FOR EACH ROW
                WHEN (NEW.counter_visible_from_revision=1) EXECUTE FUNCTION {T("management_assign_counter_visibility")}();
            """;
    }
}
