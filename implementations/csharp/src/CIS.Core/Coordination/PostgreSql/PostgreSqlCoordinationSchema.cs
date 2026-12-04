using System.Data.Common;
using CIS.Persistence.PostgreSql;

namespace CIS.Coordination.PostgreSql;

/// <summary>Explicit, atomic, one-time installation. Registration and construction perform no migration or I/O.</summary>
public static class PostgreSqlCoordinationSchema
{
    internal const string DurableAllocatorSql = """
        EXISTS (
            SELECT 1 FROM pg_class c JOIN pg_sequence s ON s.seqrelid=c.oid
            WHERE c.oid=to_regclass(@sequence) AND c.relkind='S' AND c.relpersistence='p'
                AND s.seqtypid='bigint'::regtype AND s.seqstart=1 AND s.seqincrement=1
                AND s.seqmin=1 AND s.seqmax=9223372036854775807 AND s.seqcache=1 AND NOT s.seqcycle
                AND NOT EXISTS (SELECT 1 FROM pg_depend d WHERE d.classid='pg_class'::regclass
                                AND d.objid=c.oid AND d.deptype IN ('a','i')))
        """;

    internal const string DurableTablesSql = """
        (SELECT count(*)=2 FROM pg_class c
            WHERE c.oid IN (to_regclass(@metadata),to_regclass(@grants))
                AND c.relkind='r' AND c.relpersistence='p' AND NOT c.relrowsecurity)
        """;

    /// <summary>Gets the only authority schema version interpreted by this adapter.</summary>
    public const int Version = 1;

    /// <summary>Returns the packaged SQL for a new authority; existing metadata or allocator is never reset or repaired.</summary>
    /// <remarks>Supply one deployment-generated authority identity and retain it in configuration. Run deliberately
    /// using deployment credentials. Reinstallation of an existing authority is refused, including a damaged installation.</remarks>
    public static string GetInstallationSql(Guid authorityId, string schema = "cis_coordination")
    {
        CoordinationText.Id(authorityId, nameof(authorityId));
        string selected = PostgreSqlCoordinationSettings.SchemaName(schema);
        return ReadInstallationSql()
            .Replace("__CIS_COORDINATION_SCHEMA__", $"\"{selected}\"", StringComparison.Ordinal)
            .Replace("__CIS_COORDINATION_AUTHORITY__", authorityId.ToString("D"), StringComparison.Ordinal);
    }

    /// <summary>Registers the existing PostgreSQL fencing protocol for verified installation or adoption.</summary>
    public static PostgreSqlMigrationModule GetMigrationModule(Guid authorityId, string schema = "cis_coordination")
    {
        string install = GetInstallationSql(authorityId, schema);
        Task Verify(PostgreSqlMigrationContext context, CancellationToken token) => VerifyAuthorityAsync(context, authorityId, token);
        return new("coordination", schema, "coordination.fencing-v1", new("install-v1", ReadInstallationSql(), async (context, token) =>
        {
            await using DbCommand command = context.Command(install);
            _ = await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        })
        {
            Verify = Verify
        }, async (context, token) =>
        {
            string owner = PostgreSqlMigrationContext.QuoteIdentifier(context.Schema);
            await using DbCommand command = context.Command("""
                SELECT count(*)::integer FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                WHERE n.nspname=@schema AND c.relname IN ('authority_metadata','ownership_grant','grant_generation')
                """, ("schema", context.Schema));
            int present = (int)(await command.ExecuteScalarAsync(token).ConfigureAwait(false) ?? 0);
            if (present == 0)
            {
                return null;
            }
            if (present != 3)
            {
                throw new PostgreSqlMigrationException($"Incomplete Coordination authority in {owner}.");
            }
            await Verify(context, token).ConfigureAwait(false);
            return "legacy-v1";
        }, Verify, [])
        {
            GrantRuntime = GrantRuntimeAsync,
            VerifyRuntime = VerifyRuntimeAsync
        };
    }

    private static async Task VerifyAuthorityAsync(PostgreSqlMigrationContext context, Guid authorityId, CancellationToken token)
    {
        string schema = PostgreSqlMigrationContext.QuoteIdentifier(context.Schema);
        await using DbCommand command = context.Command($"""
            WITH expected(column_name,data_type,required) AS (VALUES
                ('environment','text',true),('execution_scope','text',true),('duty_id','text',true),
                ('resource_id','text',true),('owner_application','text',false),('instance_id','text',false),
                ('acquisition_id','uuid',false),('generation','bigint',false),
                ('expires_at','timestamp with time zone',false),('released','boolean',true)
            )
            SELECT current_setting('server_version_num')::integer >= 180000 AND current_setting('server_encoding')='UTF8'
                AND current_setting('block_size')::integer >= 8192 AND NOT pg_is_in_recovery()
                AND (SELECT count(*)=1 AND bool_and(singleton AND version=1 AND authority_id=@authority)
                     FROM {schema}.authority_metadata)
                AND {DurableAllocatorSql}
                AND {DurableTablesSql}
                AND EXISTS (
                    SELECT 1 FROM pg_constraint c JOIN pg_index i ON i.indexrelid=c.conindid
                    WHERE c.conrelid=to_regclass(@grants) AND c.contype='p' AND NOT c.condeferrable
                        AND i.indisvalid AND i.indisready AND i.indislive
                        AND pg_get_constraintdef(c.oid)='PRIMARY KEY (environment, execution_scope, duty_id, resource_id)')
                AND EXISTS (
                    SELECT 1 FROM pg_attribute a JOIN pg_attrdef d ON d.adrelid=a.attrelid AND d.adnum=a.attnum
                    WHERE a.attrelid=to_regclass(@grants) AND a.attname='released' AND NOT a.attisdropped
                        AND pg_get_expr(d.adbin,d.adrelid)='true')
                AND NOT EXISTS (
                    SELECT 1 FROM expected
                    WHERE NOT EXISTS (
                        SELECT 1 FROM pg_attribute a LEFT JOIN pg_attrdef d ON d.adrelid=a.attrelid AND d.adnum=a.attnum
                        WHERE a.attrelid=to_regclass(@grants)
                            AND NOT a.attisdropped AND a.attname=expected.column_name
                            AND format_type(a.atttypid,a.atttypmod)=expected.data_type AND a.attnotnull=expected.required
                            AND a.attidentity='' AND a.attgenerated=''
                            AND (expected.required OR coalesce(pg_get_expr(d.adbin,d.adrelid),'NULL') ~ '^NULL($|::)')
                            AND (expected.data_type<>'text' OR a.attcollation='pg_catalog."C"'::regcollation)))
                AND NOT EXISTS (
                    SELECT 1 FROM pg_attribute a JOIN pg_type t ON t.oid=a.atttypid
                    LEFT JOIN pg_attrdef d ON d.adrelid=a.attrelid AND d.adnum=a.attnum
                    WHERE a.attrelid=to_regclass(@grants) AND a.attnum>0 AND NOT a.attisdropped
                        AND (a.attnotnull OR t.typnotnull) AND a.attidentity='' AND a.attgenerated=''
                        AND coalesce(pg_get_expr(d.adbin,d.adrelid),pg_get_expr(t.typdefaultbin,0),'NULL') ~ '^NULL($|::)'
                        AND NOT EXISTS (SELECT 1 FROM expected WHERE column_name=a.attname))
            """, ("authority", authorityId), ("metadata", schema + ".authority_metadata"),
            ("sequence", schema + ".grant_generation"), ("grants", schema + ".ownership_grant"));
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is not true)
        {
            throw new PostgreSqlMigrationException("Coordination authority, grant shape or generation allocator is incompatible.");
        }
    }

    private static async Task VerifyRuntimeAsync(PostgreSqlMigrationContext context, CancellationToken token)
    {
        string schema = PostgreSqlMigrationContext.QuoteIdentifier(context.Schema);
        await using DbCommand command = context.Command("""
            SELECT has_table_privilege(@grant,'SELECT') AND has_table_privilege(@grant,'INSERT')
               AND has_table_privilege(@grant,'UPDATE') AND has_table_privilege(@grant,'DELETE')
               AND has_table_privilege(@metadata,'SELECT')
               AND has_sequence_privilege(@sequence,'USAGE')
               AND NOT has_sequence_privilege(@sequence,'UPDATE')
            """, ("grant", schema + ".ownership_grant"), ("metadata", schema + ".authority_metadata"),
            ("sequence", schema + ".grant_generation"));
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is not true)
        {
            throw new PostgreSqlMigrationException("The selected runtime role cannot read Coordination authority metadata or use the grant and generation allocator.");
        }
    }

    private static async Task GrantRuntimeAsync(PostgreSqlMigrationContext context, string login, CancellationToken token)
    {
        string schema = PostgreSqlMigrationContext.QuoteIdentifier(context.Schema);
        string role = "\"" + login.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        await using DbCommand command = context.Command($"""
            GRANT USAGE ON SCHEMA {schema} TO {role};
            GRANT SELECT ON {schema}.authority_metadata TO {role};
            GRANT SELECT, INSERT, UPDATE, DELETE ON {schema}.ownership_grant TO {role};
            GRANT USAGE ON SEQUENCE {schema}.grant_generation TO {role}
            """);
        _ = await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }

    private static string ReadInstallationSql()
    {
        using Stream source = typeof(PostgreSqlCoordinationSchema).Assembly.GetManifestResourceStream(
            "CIS.Coordination.PostgreSql.install-v1.sql")
            ?? throw new InvalidOperationException("The Core package is missing the coordination installation SQL.");
        using var reader = new StreamReader(source);
        return reader.ReadToEnd();
    }
}
