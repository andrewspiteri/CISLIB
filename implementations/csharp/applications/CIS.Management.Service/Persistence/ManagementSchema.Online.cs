using System.Data.Common;
using CIS.Management.Service.Backends;
using CIS.Management.Wire;
using CIS.Persistence.PostgreSql;

namespace CIS.Management.Service.Persistence;

public static partial class ManagementSchema
{
    private const string CanonicalSchema = "cis_management_migration";
    private const string RuntimeContract = "management-authority-v1";

    private static readonly (int Introduced, string[] Tables)[] TableGroups =
    [
        (1, ["management_schema_version", "management_capacity", "management_application", "management_registration"]),
        (2, ["management_authority"]),
        (3, ["configuration_catalog", "configuration_definition", "configuration_binding", "configuration_source",
            "configuration_publication", "configuration_release", "configuration_assignment", "configuration_override",
            "configuration_cohort", "configuration_session", "configuration_adoption"]),
        (6, ["rule_engine_ruleset", "rule_engine_schema", "rule_engine_version", "rule_engine_identity"]),
        (7, ["rule_engine_deployed_version", "rule_engine_deployment_release"]),
        (8, ["rule_engine_release_history"]),
        (10, ["rule_engine_execution", "rule_engine_execution_rejection", "rule_engine_execution_event"]),
        (11, ["rule_engine_counter_scope", "rule_engine_counter", "rule_engine_counter_execution", "rule_engine_counter_reset"])
    ];

    private static readonly (int Introduced, string Table, string Column, string Type, bool Required)[] ContractColumns =
    [
        (1, "management_schema_version", "version", "integer", true),
        (1, "management_application", "metadata_revision", "bigint", true),
        (1, "management_registration", "registration_body", "bytea", true),
        (2, "management_authority", "authority_id", "uuid", true),
        (2, "management_authority", "recovery_epoch", "bigint", true),
        (2, "management_authority", "recovery_hold", "boolean", true),
        (3, "configuration_catalog", "used_bytes", "bigint", true),
        (3, "configuration_release", "logical_bytes", "bigint", true),
        (3, "configuration_publication", "payload", "bytea", true),
        (4, "configuration_definition", "manifest_managed", "boolean", true),
        (4, "configuration_binding", "manifest_managed", "boolean", true),
        (4, "configuration_binding", "predeployment_created", "boolean", true),
        (7, "rule_engine_ruleset", "configuration_binding_id", "uuid", false),
        (8, "rule_engine_release_history", "release_id", "uuid", true),
        (8, "rule_engine_release_history", "ruleset_key", "uuid", true),
        (8, "rule_engine_release_history", "version_id", "uuid", true),
        (9, "rule_engine_version", "version_note", "text", false),
        (9, "rule_engine_ruleset", "deployment_requested_at", "timestamp with time zone", false),
        (9, "rule_engine_ruleset", "deployment_requested_generation", "bigint", false),
        (10, "rule_engine_execution_event", "execution_id", "uuid", true),
        (11, "rule_engine_identity", "counter_visible_from_revision", "bigint", true),
        (11, "rule_engine_counter_reset", "basis_revision", "bigint", true)
    ];

    internal static PostgreSqlMigrationModule GetMigrationModule(string schema, ManagementBackendOptions backend,
        string operationsModule, string messagingModule)
    {
        _ = new ManagementPersistenceOptions(schema);
        return new("management", schema, RuntimeContract, SqlStep("management.baseline.1", BaselineInstallationSql, 1),
            (context, token) => RecognizeAsync(context, backend, token),
            (context, token) => VerifyOnlineAsync(context, backend, token),
            [
                new PostgreSqlMigrationStep("management.authority.1", AuthorityInstallationSql(CanonicalSchema), async (context, token) =>
                {
                    await using DbCommand command = context.Command(AuthorityInstallationSql(context.Schema));
                    AddAuthorityParameters(command, backend);
                    await command.ExecuteNonQueryAsync(token);
                })
                {
                    AdoptFrom = BaselinesFrom(2),
                    Verify = (context, token) => VerifyIdentitiesAsync(context, 2, backend, token)
                },
                new PostgreSqlMigrationStep("management.configuration.1", ManagementConfigurationSchemaSql.Installation(CanonicalSchema),
                    (context, token) => ExecuteAsync(context, ManagementConfigurationSchemaSql.Installation(context.Schema), token, ("catalog_id", Guid.NewGuid())))
                {
                    AdoptFrom = BaselinesFrom(3),
                    Verify = (context, token) => VerifyStructureAsync(context, 3, legacy: false, token, changedOnly: true)
                },
                SqlStep("management.configuration-provenance.1", ProvenanceSql, 4),
                SqlStep("management.rule-engine.1", RuleEngineSql, 6),
                SqlStep("management.rule-engine-deployment.1", RuleEngineDeploymentSql, 7),
                SqlStep("management.release-history-structure.1", ReleaseHistoryStructureSql, 8),
                SqlStep("management.release-history-bridge.1", ReleaseHistoryBridgeSql) with { Verify = VerifyReleaseHistoryBridgesAsync },
                new PostgreSqlMigrationStep("management.release-history-backfill.1",
                    CatalogBatchLockSql(CanonicalSchema) + "\n" + ReleaseHistoryBatchSql(CanonicalSchema), static (_, _) => Task.CompletedTask)
                {
                    Batch = BackfillReleaseHistoryAsync,
                    Verify = VerifyReleaseHistoryAsync
                },
                SqlStep("management.rule-engine-version-metadata.1", RuleEngineVersionMetadataSql, 9),
                SqlStep("management.rule-engine-executions.1", RuleEngineExecutionsSql, 10),
                SqlStep("management.rule-engine-counters.1", RuleEngineCountersOnlineSql, 11),
                SqlStep("management.counter-visibility-constraint.1", CounterVisibilityValidationSql, 11) with
                {
                    Verify = VerifyCounterVisibilityConstraintAsync
                },
                SqlStep("management.counter-visibility-bridge.1", CounterVisibilityBridgeSql) with
                {
                    Verify = (context, token) => VerifyBridgeAsync(context, "rule_engine_identity", "management_assign_counter_visibility", 7, false, token)
                }
            ])
        {
            DependsOn = [operationsModule, messagingModule],
            VerifyRuntime = VerifyRuntimeAsync
        };
    }

    private static string BaselineInstallationSql(string schema)
    {
        string table = ManagementSql.Table(schema, "management_schema_version");
        return $"""
            CREATE SCHEMA IF NOT EXISTS "{schema}";
            CREATE TABLE {table} (version integer PRIMARY KEY CHECK (version=1));
            INSERT INTO {table}(version) VALUES (1);
            {BaseTablesSql(schema)}
            """;
    }

    private static PostgreSqlMigrationStep SqlStep(string id, Func<string, string> sql, int adoptFrom = 0)
        => new(id, sql(CanonicalSchema), (context, token) => ExecuteAsync(context, sql(context.Schema), token))
        {
            AdoptFrom = adoptFrom == 0 ? [] : BaselinesFrom(adoptFrom),
            Verify = adoptFrom == 0 ? null : (context, token) => VerifyStructureAsync(context, adoptFrom, legacy: false, token, changedOnly: true)
        };

    private static string[] BaselinesFrom(int minimum)
        => Enumerable.Range(minimum, Version - minimum + 1).Select(LegacyBaseline).ToArray();

    private static string LegacyBaseline(int version) => $"legacy-{version}";

    private static string CatalogBatchLockSql(string schema)
        => $"SELECT singleton FROM {ManagementSql.Table(schema, "configuration_catalog")} WHERE singleton FOR UPDATE";

    private static async Task ExecuteAsync(PostgreSqlMigrationContext context, string sql, CancellationToken cancellationToken,
        params (string Name, object Value)[] parameters)
    {
        await using DbCommand command = context.Command(sql, parameters);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<string?> RecognizeAsync(PostgreSqlMigrationContext context, ManagementBackendOptions backend,
        CancellationToken cancellationToken)
    {
        await VerifyPrimaryAsync(context, cancellationToken);
        string versionTable = ManagementSql.Table(context.Schema, "management_schema_version");
        await using (DbCommand exists = context.Command("SELECT to_regclass(@name) IS NOT NULL", ("name", versionTable)))
        {
            if (await exists.ExecuteScalarAsync(cancellationToken) is false)
            {
                await using DbCommand partial = context.Command("""
                    SELECT EXISTS(SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname=@schema
                        AND c.relname ~ '^(management_|configuration_|rule_engine_)')
                    """, ("schema", context.Schema));
                if (await partial.ExecuteScalarAsync(cancellationToken) is true)
                {
                    throw new PostgreSqlMigrationException("Management objects exist without a recognized schema marker.");
                }
                return null;
            }
        }
        int version = await ReadLegacyVersionAsync(context, cancellationToken);
        await VerifyStructureAsync(context, version, legacy: true, cancellationToken);
        await VerifyIdentitiesAsync(context, version, backend, cancellationToken);
        if (version >= 7)
        {
            await VerifyReleaseLinksAsync(context, version >= 8, cancellationToken);
        }
        if (version >= 8)
        {
            await VerifyReleaseHistoryAsync(context, cancellationToken);
        }
        if (version >= 11)
        {
            await VerifyCounterVisibilityConstraintAsync(context, cancellationToken);
        }
        return LegacyBaseline(version);
    }

    private static async Task<int> ReadLegacyVersionAsync(PostgreSqlMigrationContext context, CancellationToken cancellationToken)
    {
        await using DbCommand marker = context.Command($"SELECT CASE WHEN count(*)=1 THEN min(version) END FROM {ManagementSql.Table(context.Schema, "management_schema_version")}");
        if (await marker.ExecuteScalarAsync(cancellationToken) is int version && version is 1 or 2 or 3 or 4 or 5 or 6 or 7 or 8 or 9 or 10 or 11)
        {
            return version;
        }
        throw new PostgreSqlMigrationException("The Management schema marker is malformed or has an unsupported legacy value.");
    }

    private static async Task VerifyOnlineAsync(PostgreSqlMigrationContext context, ManagementBackendOptions backend, CancellationToken cancellationToken)
    {
        _ = await ReadLegacyVersionAsync(context, cancellationToken);
        await VerifyStructureAsync(context, Version, legacy: false, cancellationToken);
        await VerifyIdentitiesAsync(context, Version, backend, cancellationToken);
        await VerifyReleaseLinksAsync(context, hasHistory: true, cancellationToken);
        await VerifyReleaseHistoryBridgesAsync(context, cancellationToken);
        await VerifyBridgeAsync(context, "rule_engine_identity", "management_assign_counter_visibility", 7, false, cancellationToken);
    }

    private static async Task VerifyStructureAsync(PostgreSqlMigrationContext context, int version, bool legacy,
        CancellationToken cancellationToken, bool changedOnly = false)
    {
        const string tableSql = """
            SELECT count(*)::integer,count(*) FILTER (WHERE c.relkind='r' AND c.relpersistence='p'
                AND EXISTS(SELECT 1 FROM pg_index i WHERE i.indrelid=c.oid AND i.indisprimary AND i.indisvalid AND i.indisready))::integer
            FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
            WHERE n.nspname=@schema AND c.relname=ANY(@names)
            """;
        foreach ((int introduced, string[] tables) in TableGroups)
        {
            if ((introduced > version && !legacy) || (changedOnly && introduced != version))
            {
                continue;
            }
            await using DbCommand command = context.Command(tableSql, ("schema", context.Schema), ("names", tables));
            int expected = introduced <= version ? tables.Length : 0;
            await using DbDataReader row = await command.ExecuteReaderAsync(cancellationToken);
            if (!await row.ReadAsync(cancellationToken) || row.GetInt32(0) != expected || row.GetInt32(1) != expected)
            {
                throw new PostgreSqlMigrationException($"The Management table group introduced at legacy version {introduced} is inconsistent.");
            }
        }
        const string columnSql = """
            SELECT format_type(a.atttypid,a.atttypmod)=@type AND a.attnotnull=@required
            FROM pg_attribute a JOIN pg_class c ON c.oid=a.attrelid JOIN pg_namespace n ON n.oid=c.relnamespace
            WHERE n.nspname=@schema AND c.relname=@table AND a.attname=@column AND a.attnum>0 AND NOT a.attisdropped
            """;
        foreach ((int introduced, string table, string column, string type, bool required) in ContractColumns)
        {
            if ((introduced > version && !legacy) || (changedOnly && introduced != version))
            {
                continue;
            }
            await using DbCommand command = context.Command(columnSql, ("schema", context.Schema), ("table", table),
                ("column", column), ("type", type), ("required", required));
            object? actual = await command.ExecuteScalarAsync(cancellationToken);
            if (introduced <= version ? actual is not true : actual is not null)
            {
                throw new PostgreSqlMigrationException($"The Management column {table}.{column} is inconsistent with its recognized layout.");
            }
        }
    }

    private static async Task VerifyIdentitiesAsync(PostgreSqlMigrationContext context, int version, ManagementBackendOptions backend,
        CancellationToken cancellationToken)
    {
        await VerifyPrimaryAsync(context, cancellationToken);
        string T(string name) => ManagementSql.Table(context.Schema, name);
        await using (DbCommand capacity = context.Command($"SELECT count(*)=1 AND bool_and(singleton) FROM {T("management_capacity")}"))
        {
            if (await capacity.ExecuteScalarAsync(cancellationToken) is not true)
            {
                throw new PostgreSqlMigrationException("The Management capacity singleton is invalid.");
            }
        }
        if (version >= 2)
        {
            await using DbCommand authority = context.Command($"""
                SELECT namespace_name,recovery_epoch,authority_id,control_revision
                FROM {T("management_authority")} WHERE singleton
                """);
            await using DbDataReader row = await authority.ExecuteReaderAsync(cancellationToken);
            if (!await row.ReadAsync(cancellationToken) || row.GetString(0) != backend.NamespaceName
                || row.GetInt64(1) != backend.ExpectedRecoveryEpoch || row.GetGuid(2) == Guid.Empty
                || !ManagementWire.IsScalarText(row.GetString(3), 256))
            {
                throw new PostgreSqlMigrationException("The qualified PostgreSQL Management authority or recovery identity is invalid.");
            }
        }
        if (version >= 3)
        {
            await using DbCommand catalog = context.Command($"SELECT catalog_id,revision FROM {T("configuration_catalog")} WHERE singleton");
            await using DbDataReader row = await catalog.ExecuteReaderAsync(cancellationToken);
            if (!await row.ReadAsync(cancellationToken) || row.GetGuid(0) == Guid.Empty || row.GetInt64(1) <= 0)
            {
                throw new PostgreSqlMigrationException("The installed Management Configuration catalog requires explicit recovery.");
            }
        }
    }

    private static async Task VerifyPrimaryAsync(PostgreSqlMigrationContext context, CancellationToken cancellationToken)
    {
        await using DbCommand primary = context.Command("""
            SELECT NOT pg_is_in_recovery() AND current_setting('transaction_read_only')='off'
                AND current_setting('fsync')='on' AND current_setting('full_page_writes')='on'
                AND current_setting('synchronous_commit')='on' AND current_setting('server_version_num')::integer>=180000
            """);
        if (await primary.ExecuteScalarAsync(cancellationToken) is not true)
        {
            throw new PostgreSqlMigrationException("Management requires its qualified read-write durable PostgreSQL primary.");
        }
    }

    private static async Task VerifyReleaseLinksAsync(PostgreSqlMigrationContext context, bool hasHistory, CancellationToken cancellationToken)
    {
        string[] versionFields = ["ruleset_key", "version_id"];
        await VerifyForeignKeyAsync("rule_engine_deployment_release", "configuration_release", ["release_id"], "c");
        await VerifyForeignKeyAsync("rule_engine_deployment_release", "rule_engine_deployed_version", versionFields, "a");
        if (hasHistory)
        {
            await VerifyForeignKeyAsync("rule_engine_release_history", "rule_engine_deployed_version", versionFields, "a");
            await using DbCommand independent = context.Command("""
                SELECT NOT EXISTS (SELECT 1 FROM pg_constraint k JOIN pg_class src ON src.oid=k.conrelid
                    JOIN pg_class dst ON dst.oid=k.confrelid JOIN pg_namespace n ON n.oid=src.relnamespace
                    WHERE n.nspname=@schema AND src.relname='rule_engine_release_history' AND dst.relname='configuration_release'
                    AND k.contype='f')
                """, ("schema", context.Schema));
            if (await independent.ExecuteScalarAsync(cancellationToken) is not true)
            {
                throw new PostgreSqlMigrationException("Management release history must survive carrier release deletion.");
            }
        }

        async Task VerifyForeignKeyAsync(string source, string target, string[] fields, string delete)
        {
            await using DbCommand check = context.Command("""
                SELECT EXISTS (SELECT 1 FROM pg_constraint k JOIN pg_class src ON src.oid=k.conrelid
                    JOIN pg_class dst ON dst.oid=k.confrelid JOIN pg_namespace n ON n.oid=src.relnamespace
                    WHERE n.nspname=@schema AND src.relname=@source AND dst.relname=@target AND dst.relnamespace=n.oid
                    AND k.contype='f' AND k.convalidated AND k.confdeltype::text=@deletion
                    AND ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY AS part(attnum,ordinal)
                        JOIN pg_attribute a ON a.attrelid=src.oid AND a.attnum=part.attnum ORDER BY part.ordinal)=@fields
                    AND ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY AS part(attnum,ordinal)
                        JOIN pg_attribute a ON a.attrelid=dst.oid AND a.attnum=part.attnum ORDER BY part.ordinal)=@fields)
                """, ("schema", context.Schema), ("source", source), ("target", target), ("fields", fields), ("deletion", delete));
            if (await check.ExecuteScalarAsync(cancellationToken) is not true)
            {
                throw new PostgreSqlMigrationException($"The Management release relationship {source} to {target} is missing or inconsistent.");
            }
        }
    }

    private static async Task VerifyReleaseHistoryAsync(PostgreSqlMigrationContext context, CancellationToken cancellationToken)
    {
        string T(string name) => ManagementSql.Table(context.Schema, name);
        await using DbCommand verify = context.Command($"""
            SELECT NOT EXISTS (
                SELECT 1 FROM {T("rule_engine_deployment_release")} l LEFT JOIN {T("rule_engine_release_history")} h USING(release_id)
                WHERE h.release_id IS NULL OR (h.ruleset_key,h.version_id) IS DISTINCT FROM (l.ruleset_key,l.version_id))
            """);
        if (await verify.ExecuteScalarAsync(cancellationToken) is not true)
        {
            throw new PostgreSqlMigrationException("Management release history is incomplete or inconsistent with a retained deployment link.");
        }
    }

    private static async Task VerifyReleaseHistoryBridgesAsync(PostgreSqlMigrationContext context, CancellationToken cancellationToken)
    {
        await VerifyBridgeAsync(context, "rule_engine_deployment_release", "management_preserve_legacy_release_link", 5, true, cancellationToken);
        await VerifyBridgeAsync(context, "configuration_release", "management_capture_pending_release_cleanup", 11, false, cancellationToken);
        await VerifyBridgeAsync(context, "rule_engine_release_history", "management_settle_release_cleanup_credit", 5, true, cancellationToken);
    }

    private static string CounterVisibilityValidationSql(string schema)
        => $"ALTER TABLE {ManagementSql.Table(schema, "rule_engine_identity")} VALIDATE CONSTRAINT {CounterVisibilityCheck}";

    private static async Task VerifyCounterVisibilityConstraintAsync(PostgreSqlMigrationContext context, CancellationToken cancellationToken)
    {
        await using DbCommand verify = context.Command("""
            SELECT EXISTS (SELECT 1 FROM pg_constraint k JOIN pg_class c ON c.oid=k.conrelid
                JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname=@schema AND c.relname='rule_engine_identity'
                AND k.conname=@constraint AND k.contype='c' AND k.convalidated
                AND pg_get_expr(k.conbin,k.conrelid)='(counter_visible_from_revision > 0)')
            """, ("schema", context.Schema), ("constraint", CounterVisibilityCheck));
        if (await verify.ExecuteScalarAsync(cancellationToken) is not true)
        {
            throw new PostgreSqlMigrationException("The Management counter visibility constraint is missing or inconsistent.");
        }
    }

    private static async Task VerifyBridgeAsync(PostgreSqlMigrationContext context, string table, string name, int events, bool deferred,
        CancellationToken cancellationToken)
    {
        await using DbCommand verify = context.Command("""
            SELECT EXISTS(SELECT 1 FROM pg_trigger t JOIN pg_class c ON c.oid=t.tgrelid
                JOIN pg_namespace n ON n.oid=c.relnamespace JOIN pg_proc f ON f.oid=t.tgfoid
                WHERE n.nspname=@schema AND c.relname=@table AND t.tgname=@name AND t.tgenabled IN ('O','A')
                AND t.tgtype=@events AND t.tgdeferrable=@deferred AND t.tginitdeferred=@deferred
                AND f.pronamespace=n.oid AND f.proname=@name AND NOT f.prosecdef)
            """, ("schema", context.Schema), ("table", table), ("name", name), ("events", events), ("deferred", deferred));
        if (await verify.ExecuteScalarAsync(cancellationToken) is not true)
        {
            throw new PostgreSqlMigrationException($"Required Management database bridge {name} is absent or disabled.");
        }
    }

    private static async Task VerifyRuntimeAsync(PostgreSqlMigrationContext context, CancellationToken cancellationToken)
    {
        await using DbCommand verify = context.Command("""
            SELECT has_schema_privilege(@schema,'USAGE') AND NOT EXISTS (
                SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                CROSS JOIN unnest(ARRAY['SELECT','INSERT','UPDATE','DELETE']) AS p(permission)
                WHERE n.nspname=@schema AND c.relname=ANY(@tables) AND NOT has_table_privilege(c.oid,p.permission))
            """, ("schema", context.Schema), ("tables", TableGroups.SelectMany(group => group.Tables)
                .Where(table => table != "management_schema_version").ToArray()));
        if (await verify.ExecuteScalarAsync(cancellationToken) is not true)
        {
            throw new PostgreSqlMigrationException("The Management runtime role lacks required schema or persistence privileges.");
        }
    }
}
