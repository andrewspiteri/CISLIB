using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CIS.Persistence.PostgreSql;

namespace CIS.Operations.PostgreSql;

/// <summary>One resolved scope whose operation execution, recovery and maintenance logins are retiring.</summary>
public sealed record PostgreSqlOperationLifecycleActivation(string Application, string Environment, string Scope,
    string CompatibleLogin, IReadOnlyList<string> RetiredLogins);

public static partial class PostgreSqlOperationSchema
{
    private const string LegacyV1 = "operations-v1";
    private const string OfflineV2 = "operations-offline-v2";
    private const string SchemaToken = "__CIS_OPERATIONS_SCHEMA__";
    private const string ModuleName = "operations";
    private const string ScopeFenceStep = "operations-lifecycle-scope-fence";

    /// <summary>Declares the packaged operation journal and optional lifecycle infrastructure for a selected schema.</summary>
    /// <remarks>Without an activation request, preparation leaves every previously unactivated scope in ordinary mode.</remarks>
    public static PostgreSqlMigrationModule GetMigrationModule(string schema = "cis_operations", bool requireFeature = false,
        PostgreSqlOperationLifecycleActivation? activation = null)
    {
        schema = PostgreSqlOperationSettings.SchemaName(schema);
        string installation = ReadResource("install-v1.sql");
        string historicalLifecycle = ReadResource("migrate-v2.sql");
        string extensions = historicalLifecycle[historicalLifecycle.IndexOf("    CREATE TABLE", StringComparison.Ordinal)..historicalLifecycle.IndexOf("    CREATE INDEX operation_journal_result_deadline", StringComparison.Ordinal)];
        PostgreSqlMigrationStep[] indexes =
        [
            Index("operations-lifecycle-incarnation-index", "operation_journal_incarnation_unique",
                " (incarnation_id)", unique: true, adoptOffline: true),
            Index("operations-lifecycle-result-index", "operation_journal_result_deadline",
                " (application, environment, scope, operation_name, result_expires_at, idempotency_key)"
                + " WHERE (finalized AND (result_expires_at IS NOT NULL))", unique: false, adoptOffline: true),
            Index("operations-lifecycle-duplicate-index", "operation_journal_duplicate_deadline",
                " (application, environment, scope, operation_name, protection_expires_at, idempotency_key)"
                + " WHERE (finalized AND (protection_expires_at IS NOT NULL))", unique: false, adoptOffline: true),
            Index("operations-lifecycle-pending-index", "operation_journal_incarnation_pending",
                " (application, environment, scope, operation_name, idempotency_key) WHERE (incarnation_id IS NULL)",
                unique: false, adoptOffline: false)
        ];

        var steps = new List<PostgreSqlMigrationStep>();
        if (requireFeature || activation is not null)
        {
            steps.Add(SqlStep("operations-lifecycle-expand", ExpandSql, VerifyExpansionAsync, adoptOffline: true));
            steps.AddRange(indexes);
            steps.Add(SqlStep("operations-lifecycle-extensions", extensions, VerifyExtensionsAsync, adoptOffline: true));
            steps.Add(SqlStep("operations-lifecycle-validate", ValidateChecksSql, VerifyChecksAsync, adoptOffline: true));
            steps.Add(SqlStep(ScopeFenceStep, ScopeFenceSql, VerifyFenceAsync));
        }

        if (activation is not null)
        {
            activation = CopyActivation(activation);
            string encodedOwner = JsonSerializer.Serialize(new[] { activation.Application, activation.Environment, activation.Scope });
            string ownerHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(encodedOwner)));
            PostgreSqlOperationLifecycleActivation selected = activation;
            steps.Add(new("operations-incarnations-" + ownerHash, BackfillSql, (_, _) => Task.CompletedTask)
            {
                Batch = (context, token) => BackfillAsync(context, selected, token),
                Verify = (context, token) => VerifyBackfillAsync(context, selected, token)
            });
        }

        bool lifecycle = requireFeature || activation is not null;
        return new(ModuleName, schema, "operation-journal.1", SqlStep("operations-install-v1", installation, VerifyBaseAsync) with
        {
            AdoptFrom = [LegacyV1, OfflineV2]
        }, (context, token) => RecognizeAsync(context, indexes, token),
            lifecycle ? VerifyBaseAsync : (context, token) => VerifyCompatibleAsync(context, indexes, token), steps.AsReadOnly())
        {
            GrantRuntime = (context, role, token) => GrantRuntimeAsync(context, role, lifecycle, token),
            VerifyRuntime = (context, token) => VerifyRuntimeAsync(context, lifecycle, activation?.CompatibleLogin, token),
            Activate = activation is null ? null : (context, token) => ActivateAsync(context, activation, token),
            VerifyActivation = activation is null ? null : (context, token) => VerifyActivationAsync(context, activation, token)
        };
    }

    private static PostgreSqlOperationLifecycleActivation CopyActivation(PostgreSqlOperationLifecycleActivation activation)
    {
        ValidateScopePart(activation.Application, 255, 1020);
        ValidateScopePart(activation.Environment, 255, 1020);
        ValidateScopePart(activation.Scope, 256, 256);
        ArgumentException.ThrowIfNullOrWhiteSpace(activation.CompatibleLogin);
        ArgumentNullException.ThrowIfNull(activation.RetiredLogins);
        string[] retired = activation.RetiredLogins.ToArray();
        if (retired.Length > 16 || retired.Any(string.IsNullOrWhiteSpace)
            || retired.Distinct(StringComparer.Ordinal).Count() != retired.Length
            || retired.Contains(activation.CompatibleLogin, StringComparer.Ordinal))
        {
            throw new ArgumentException("Supply distinct dedicated old logins, separate from the compatible login.", nameof(activation));
        }
        return activation with
        {
            RetiredLogins = Array.AsReadOnly(retired)
        };
    }

    private static void ValidateScopePart(string value, int characters, int bytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Contains('\0') || value.EnumerateRunes().Count() > characters || Encoding.UTF8.GetByteCount(value) > bytes)
        {
            throw new ArgumentException("Supply the exact registered application, environment and resolved operation scope.");
        }
    }

    private static PostgreSqlMigrationStep SqlStep(string id, string content,
        Func<PostgreSqlMigrationContext, CancellationToken, Task>? verify = null, bool adoptOffline = false) =>
        new(id, content, async (context, token) =>
        {
            await using DbCommand command = context.Command(InSchema(content, context.Schema));
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        })
        {
            Verify = verify,
            AdoptFrom = adoptOffline ? [OfflineV2] : []
        };

    private static PostgreSqlMigrationStep Index(string id, string name, string suffix, bool unique, bool adoptOffline)
    {
        string prefix = unique ? "CREATE UNIQUE INDEX " : "CREATE INDEX ";
        string content = prefix + "CONCURRENTLY " + name + " ON " + SchemaToken + ".operation_journal USING btree" + suffix;
        return new(id, content, async (context, token) =>
        {
            string schema = await IndexSchemaAsync(context, token).ConfigureAwait(false);
            await PostgreSqlMigrationIndex.ApplyAsync(context, name,
                prefix + name + " ON " + schema + ".operation_journal USING btree" + suffix,
                InSchema(content, context.Schema), token).ConfigureAwait(false);
        })
        {
            Transactional = false,
            AdoptFrom = adoptOffline ? [OfflineV2] : [],
            Verify = async (context, token) =>
            {
                string schema = await IndexSchemaAsync(context, token).ConfigureAwait(false);
                await PostgreSqlMigrationIndex.VerifyAsync(context, name,
                    prefix + name + " ON " + schema + ".operation_journal USING btree" + suffix, token).ConfigureAwait(false);
            }
        };
    }

    private static async Task<string> IndexSchemaAsync(PostgreSqlMigrationContext context, CancellationToken token)
    {
        await using DbCommand command = context.Command("SELECT quote_ident(@schema)", ("schema", context.Schema));
        return (string)(await command.ExecuteScalarAsync(token).ConfigureAwait(false))!;
    }

    private static string InSchema(string sql, string schema) =>
        sql.Replace(SchemaToken, $"\"{schema}\"", StringComparison.Ordinal);

    private static async Task<string?> RecognizeAsync(PostgreSqlMigrationContext context,
        IReadOnlyList<PostgreSqlMigrationStep> indexes, CancellationToken token)
    {
        await using DbCommand command = context.Command(InSchema("""
            SELECT to_regclass('__CIS_OPERATIONS_SCHEMA__.schema_version') IS NOT NULL,
                to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_journal') IS NOT NULL,
                to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_protection') IS NOT NULL,
                to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_protection_membership') IS NOT NULL,
                to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope') IS NOT NULL,
                EXISTS (
                    SELECT 1 FROM pg_attribute
                    WHERE attrelid = to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_journal')
                        AND attname = 'incarnation_id' AND NOT attisdropped
                )
            """, context.Schema));
        bool[] found = new bool[6];
        await using (DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(token).ConfigureAwait(false))
            {
                throw new PostgreSqlMigrationException("The Operations schema inventory could not be read.");
            }
            for (int ordinal = 0; ordinal < found.Length; ordinal++)
            {
                found[ordinal] = reader.GetBoolean(ordinal);
            }
        }

        if (!found.Any(static value => value))
        {
            return null;
        }
        await VerifyBaseAsync(context, token).ConfigureAwait(false);
        if (found[4])
        {
            throw new PostgreSqlMigrationException("Operations has online objects without matching preparation history.");
        }

        int physical = await ReadPhysicalVersionAsync(context, token).ConfigureAwait(false);
        if (physical == Version && !found.Skip(2).Any(static value => value))
        {
            return LegacyV1;
        }
        if (physical != LifecycleVersion || !found[2] || !found[3] || !found[5])
        {
            throw new PostgreSqlMigrationException("Operations has an incomplete or unsupported legacy lifecycle layout.");
        }

        await VerifyLifecycleLayoutAsync(context, indexes, token).ConfigureAwait(false);
        return OfflineV2;
    }

    private static async Task VerifyCompatibleAsync(PostgreSqlMigrationContext context,
        IReadOnlyList<PostgreSqlMigrationStep> indexes, CancellationToken token)
    {
        await VerifyBaseAsync(context, token).ConfigureAwait(false);
        bool installedGate = await context.HasRecordedStepAsync(ModuleName, ScopeFenceStep, token).ConfigureAwait(false);
        if (installedGate || await HasScopeTableAsync(context, token).ConfigureAwait(false))
        {
            // Verify the gate before calling its activation discovery functions or accepting a rollback.
            await VerifyFenceAsync(context, token).ConfigureAwait(false);
            await VerifyLifecycleLayoutAsync(context, indexes, token).ConfigureAwait(false);
        }
        else if (await ReadPhysicalVersionAsync(context, token).ConfigureAwait(false) == LifecycleVersion)
        {
            await VerifyLifecycleLayoutAsync(context, indexes, token).ConfigureAwait(false);
        }
    }

    private static async Task VerifyLifecycleLayoutAsync(PostgreSqlMigrationContext context,
        IReadOnlyList<PostgreSqlMigrationStep> indexes, CancellationToken token)
    {
        await VerifyExpansionAsync(context, token).ConfigureAwait(false);
        await VerifyExtensionsAsync(context, token).ConfigureAwait(false);
        await VerifyChecksAsync(context, token).ConfigureAwait(false);
        foreach (PostgreSqlMigrationStep index in indexes.Where(step => step.AdoptFrom.Count != 0))
        {
            await index.Verify!(context, token).ConfigureAwait(false);
        }
    }

    private static async Task<int> ReadPhysicalVersionAsync(PostgreSqlMigrationContext context, CancellationToken token)
    {
        await using DbCommand command = context.Command(InSchema("""
            SELECT CASE WHEN count(*) = 1 AND bool_and(singleton) THEN min(version) END
            FROM __CIS_OPERATIONS_SCHEMA__.schema_version
            """, context.Schema));
        return await command.ExecuteScalarAsync(token).ConfigureAwait(false) is int version && version is Version or LifecycleVersion
            ? version : throw new PostgreSqlMigrationException("Operations has an unsupported legacy schema marker.");
    }

    private static async Task VerifyBaseAsync(PostgreSqlMigrationContext context, CancellationToken token)
    {
        await RequireAsync(context, """
            SELECT NOT EXISTS (
                SELECT 1 FROM (VALUES
                    ('schema_version', 'singleton boolean', true), ('schema_version', 'version integer', true),
                    ('operation_journal', 'application text', true), ('operation_journal', 'environment text', true),
                    ('operation_journal', 'scope text', true), ('operation_journal', 'operation_name text', true),
                    ('operation_journal', 'idempotency_key text', true), ('operation_journal', 'fingerprint_contract text', true),
                    ('operation_journal', 'fingerprint_version integer', true), ('operation_journal', 'fingerprint bytea', true),
                    ('operation_journal', 'claim_xid xid8', true), ('operation_journal', 'finalized boolean', true),
                    ('operation_journal', 'result_contract text', false), ('operation_journal', 'result_version integer', false),
                    ('operation_journal', 'business_decision smallint', false), ('operation_journal', 'result_payload bytea', false),
                    ('operation_journal', 'error_code text', false), ('operation_journal', 'error_message text', false),
                    ('operation_journal', 'recorded_at timestamp with time zone', false),
                    ('operation_journal', 'result_expires_at timestamp with time zone', false),
                    ('operation_journal', 'protection_expires_at timestamp with time zone', false)
                ) AS expected(relation, definition, required)
                WHERE NOT EXISTS (
                    SELECT 1 FROM pg_class AS relation
                    JOIN pg_namespace AS schema ON schema.oid = relation.relnamespace
                    JOIN pg_attribute AS attr ON attr.attrelid = relation.oid AND attr.attnum > 0 AND NOT attr.attisdropped
                    WHERE schema.nspname = @schema AND relation.relname = expected.relation
                        AND relation.relkind = 'r' AND relation.relpersistence = 'p'
                        AND attr.attname || ' ' || format_type(attr.atttypid, attr.atttypmod) = expected.definition
                        AND (NOT expected.required OR attr.attnotnull)
                )
            )
            AND EXISTS (
                SELECT 1 FROM pg_constraint AS key
                JOIN pg_index AS idx ON idx.indexrelid = key.conindid
                WHERE key.conrelid = to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_journal')
                    AND key.contype = 'p' AND key.convalidated AND key.conenforced AND NOT key.condeferrable
                    AND idx.indisprimary AND idx.indisunique AND idx.indisvalid AND idx.indisready AND idx.indislive
                    AND idx.indnkeyatts = 5
                    AND ARRAY(
                        SELECT attr.attname::text FROM unnest(key.conkey) WITH ORDINALITY AS item(number, position)
                        JOIN pg_attribute AS attr ON attr.attrelid = key.conrelid AND attr.attnum = item.number
                        ORDER BY item.position
                    ) = ARRAY['application','environment','scope','operation_name','idempotency_key']
                    AND NOT EXISTS (
                        SELECT 1 FROM unnest(key.conkey) AS item(number)
                        JOIN pg_attribute AS attr ON attr.attrelid = key.conrelid AND attr.attnum = item.number
                        WHERE attr.attcollation <> '"C"'::regcollation
                    )
                    AND NOT EXISTS (
                        SELECT 1 FROM unnest(idx.indcollation) AS item(collation_oid)
                        WHERE item.collation_oid <> '"C"'::regcollation
                    )
            )
            AND EXISTS (
                SELECT 1 FROM pg_constraint
                WHERE conrelid = to_regclass('__CIS_OPERATIONS_SCHEMA__.schema_version')
                    AND contype = 'p' AND conkey = ARRAY[1]::smallint[] AND NOT condeferrable
            )
            """, "Operations is missing required logged tables, columns or the exact ordinal idempotency key.", token)
            .ConfigureAwait(false);
        await RequireAsync(context, """
            SELECT NOT EXISTS (
                SELECT 1 FROM (VALUES ('claim_xid', 'pg_current_xact_id()'), ('finalized', 'false')) AS expected(column_name, value)
                WHERE NOT EXISTS (
                    SELECT 1 FROM pg_attribute AS attr
                    JOIN pg_attrdef AS defaults ON defaults.adrelid = attr.attrelid AND defaults.adnum = attr.attnum
                    WHERE attr.attrelid = to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_journal')
                        AND attr.attname = expected.column_name AND NOT attr.attisdropped
                        AND pg_get_expr(defaults.adbin, defaults.adrelid) = expected.value
                )
            )
            """, "Operations is missing the required claim defaults for claim_xid or finalized.", token).ConfigureAwait(false);

        await using DbCommand rowSecurity = context.Command(InSchema("""
            SELECT relrowsecurity FROM pg_class WHERE oid = to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_journal')
            """, context.Schema));
        if (await rowSecurity.ExecuteScalarAsync(token).ConfigureAwait(false) is true
            && !await context.HasRecordedStepAsync(ModuleName, ScopeFenceStep, token).ConfigureAwait(false))
        {
            throw new PostgreSqlMigrationException("The Operations journal has row-level security without a recorded lifecycle fence.");
        }
        _ = await ReadPhysicalVersionAsync(context, token).ConfigureAwait(false);
    }

    private static Task VerifyExpansionAsync(PostgreSqlMigrationContext context, CancellationToken token) =>
        RequireAsync(context, """
            SELECT NOT EXISTS (
                SELECT 1 FROM (VALUES ('incarnation_id uuid'), ('membership_count smallint'),
                    ('authority_database text'), ('resource_type text'), ('resource_identifier text'),
                    ('base_retention_format integer'), ('base_policy_id text'), ('base_policy_version integer'),
                    ('base_result_microseconds bigint'), ('base_duplicate_microseconds bigint')
                ) AS wanted(definition)
                WHERE NOT EXISTS (
                    SELECT 1 FROM pg_attribute AS attr
                    WHERE attr.attrelid = to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_journal')
                        AND attr.attnum > 0 AND NOT attr.attisdropped
                        AND attr.attname || ' ' || format_type(attr.atttypid, attr.atttypmod) = wanted.definition
                )
            )
            AND EXISTS (
                SELECT 1 FROM pg_attribute AS attr
                JOIN pg_attrdef AS defaults ON defaults.adrelid = attr.attrelid AND defaults.adnum = attr.attnum
                WHERE attr.attrelid = to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_journal')
                    AND attr.attname = 'incarnation_id' AND NOT attr.attisdropped
                    AND pg_get_expr(defaults.adbin, defaults.adrelid) = 'gen_random_uuid()'
            )
            AND EXISTS (
                SELECT 1 FROM pg_attribute AS attr
                JOIN pg_attrdef AS defaults ON defaults.adrelid = attr.attrelid AND defaults.adnum = attr.attnum
                WHERE attr.attrelid = to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_journal')
                    AND attr.attname = 'membership_count' AND NOT attr.attisdropped AND attr.attnotnull
                    AND pg_get_expr(defaults.adbin, defaults.adrelid) IN ('0', '0::smallint', '''0''::smallint', '(0)::smallint')
            )
            """, "Operations lifecycle metadata or its required insert defaults are missing.", token);

    private static Task VerifyChecksAsync(PostgreSqlMigrationContext context, CancellationToken token) =>
        RequireAsync(context, """
            SELECT count(*) = 12 AND bool_and(contype = 'c' AND convalidated)
            FROM pg_constraint
            WHERE conrelid = to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_journal') AND conname IN (
                'operation_journal_incarnation_nonempty', 'operation_journal_resource_shape', 'operation_journal_base_policy_shape',
                'operation_journal_membership_count_check', 'operation_journal_authority_database_check',
                'operation_journal_resource_type_check', 'operation_journal_resource_identifier_check',
                'operation_journal_base_retention_format_check', 'operation_journal_base_policy_id_check',
                'operation_journal_base_policy_version_check', 'operation_journal_base_result_microseconds_check',
                'operation_journal_base_duplicate_microseconds_check')
            """, "Operations is missing required validated lifecycle constraints.", token);

    private static Task VerifyExtensionsAsync(PostgreSqlMigrationContext context, CancellationToken token) =>
        RequireAsync(context, """
            SELECT (SELECT count(*) FROM pg_class
                WHERE oid IN (to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_protection'),
                             to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_protection_membership'))
                    AND relkind = 'r' AND relpersistence = 'p') = 2
                AND (SELECT count(*) FROM (VALUES
                    (to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_journal'), 'c', ARRAY['incarnation_id']),
                    (to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_protection'), 'r', ARRAY['protection_id','generation_id'])
                ) AS required(target, delete_action, columns)
                WHERE EXISTS (SELECT 1 FROM pg_constraint AS key
                    WHERE key.conrelid = to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_protection_membership')
                        AND key.contype = 'f' AND key.convalidated AND key.conenforced AND NOT key.condeferrable
                        AND key.confrelid = required.target AND key.confdeltype::text = required.delete_action
                        AND ARRAY(SELECT attr.attname::text FROM unnest(key.conkey) WITH ORDINALITY AS item(number, position)
                            JOIN pg_attribute AS attr ON attr.attrelid = key.conrelid AND attr.attnum = item.number
                            ORDER BY item.position) = required.columns
                        AND ARRAY(SELECT attr.attname::text FROM unnest(key.confkey) WITH ORDINALITY AS item(number, position)
                            JOIN pg_attribute AS attr ON attr.attrelid = key.confrelid AND attr.attnum = item.number
                            ORDER BY item.position) = required.columns)) = 2
                AND EXISTS (SELECT 1 FROM pg_constraint
                    WHERE conrelid = to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_protection_membership')
                        AND contype = 'p' AND convalidated AND NOT condeferrable
                        AND pg_get_constraintdef(oid) = 'PRIMARY KEY (incarnation_id, protection_id)')
                AND EXISTS (SELECT 1 FROM pg_trigger
                    WHERE tgrelid = to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_protection')
                        AND tgname = 'operation_protection_terminal_guard' AND tgenabled IN ('O', 'A')
                        AND tgtype = 27 AND tgfoid = to_regprocedure('__CIS_OPERATIONS_SCHEMA__.guard_operation_protection()'))
                AND (SELECT count(*) FROM pg_index
                    WHERE indexrelid IN (to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_protection_member_page'),
                                         to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_protection_pending_page'))
                        AND indisvalid AND indisready) = 2
            """, "Operations is missing protection extensions, their durable identities or maintenance indexes.", token);

    private static Task VerifyFenceAsync(PostgreSqlMigrationContext context, CancellationToken token) =>
        RequireAsync(context, """
            SELECT EXISTS (SELECT 1 FROM pg_class
                WHERE oid = to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope')
                    AND relkind = 'r' AND relpersistence = 'p')
                AND EXISTS (SELECT 1 FROM pg_policy AS policy JOIN pg_class AS relation ON relation.oid = policy.polrelid
                    WHERE relation.oid = to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_journal')
                        AND relation.relrowsecurity AND policy.polname = 'operation_lifecycle_owner'
                        AND policy.polcmd = '*' AND policy.polpermissive AND policy.polroles = ARRAY[0]::oid[]
                        AND pg_get_expr(policy.polqual, policy.polrelid) =
                            format('%I.can_use_operation_lifecycle_scope(application, environment, scope)', @schema)
                        AND pg_get_expr(policy.polqual, policy.polrelid) = pg_get_expr(policy.polwithcheck, policy.polrelid))
                AND NOT EXISTS (SELECT 1 FROM pg_policy
                    WHERE polrelid = to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_journal')
                        AND polpermissive AND polname <> 'operation_lifecycle_owner')
                AND EXISTS (SELECT 1 FROM pg_trigger AS trigger
                    JOIN pg_attribute AS attr ON attr.attrelid = trigger.tgrelid AND attr.attname = 'incarnation_id'
                    WHERE trigger.tgrelid = to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_journal')
                        AND trigger.tgname = 'operation_incarnation_guard' AND trigger.tgenabled IN ('O', 'A')
                        AND trigger.tgfoid = to_regprocedure('__CIS_OPERATIONS_SCHEMA__.guard_operation_incarnation()')
                        AND trigger.tgtype = 23 AND trigger.tgattr::text = attr.attnum::text)
                AND NOT EXISTS (SELECT 1 FROM (VALUES
                    ('__CIS_OPERATIONS_SCHEMA__.can_use_operation_lifecycle_scope(text,text,text)', @access, true),
                    ('__CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope_permission(text,text,text)', @permission, true),
                    ('__CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope_active()', @active, true),
                    ('__CIS_OPERATIONS_SCHEMA__.guard_operation_incarnation()', @guard, false)
                ) AS required(identity, body, security_definer)
                WHERE NOT EXISTS (SELECT 1 FROM pg_proc AS routine
                    WHERE routine.oid = to_regprocedure(required.identity)
                        AND routine.prosecdef = required.security_definer
                        AND routine.provolatile = CASE WHEN required.security_definer THEN 's' ELSE 'v' END::"char"
                        AND routine.proconfig = ARRAY['search_path=pg_catalog, pg_temp']
                        AND btrim(routine.prosrc, E' \n\r\t') = btrim(required.body, E' \n\r\t')))
            """, "Operations is missing its packaged scoped lifecycle fence or incarnation guard.", token,
            ("access", InSchema(FenceFunctionBody("$scope_access$"), context.Schema)),
            ("permission", InSchema(FenceFunctionBody("$scope_permission$"), context.Schema)),
            ("active", InSchema(FenceFunctionBody("$scope_active$"), context.Schema)),
            ("guard", InSchema(FenceFunctionBody("$incarnation_guard$"), context.Schema)));

    private static string FenceFunctionBody(string delimiter)
    {
        int body = ScopeFenceSql.IndexOf(delimiter, StringComparison.Ordinal) + delimiter.Length;
        return ScopeFenceSql[body..ScopeFenceSql.IndexOf(delimiter, body, StringComparison.Ordinal)];
    }

    private static async Task GrantRuntimeAsync(PostgreSqlMigrationContext context, string role, bool lifecycle,
        CancellationToken token)
    {
        string login = PostgreSqlMigrationContext.QuoteIdentifier(role);
        bool scopeGrant = lifecycle || await HasActivatedScopeAsync(context, role, token).ConfigureAwait(false);
        bool protectionTables = scopeGrant || await ReadPhysicalVersionAsync(context, token).ConfigureAwait(false) == LifecycleVersion;
        await using DbCommand command = context.Command(InSchema($"""
            GRANT USAGE ON SCHEMA __CIS_OPERATIONS_SCHEMA__ TO {login};
            GRANT SELECT ON __CIS_OPERATIONS_SCHEMA__.schema_version TO {login};
            GRANT SELECT, INSERT, UPDATE, DELETE ON __CIS_OPERATIONS_SCHEMA__.operation_journal TO {login};
            """ + (scopeGrant ? $"""
            GRANT SELECT ON __CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope TO {login};
            """ : "") + (protectionTables ? $"""
            GRANT SELECT, INSERT, UPDATE ON __CIS_OPERATIONS_SCHEMA__.operation_protection TO {login};
            GRANT SELECT, INSERT ON __CIS_OPERATIONS_SCHEMA__.operation_protection_membership TO {login};
            """ : ""), context.Schema));
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }

    private static async Task VerifyRuntimeAsync(PostgreSqlMigrationContext context, bool lifecycle, string? compatibleLogin,
        CancellationToken token)
    {
        await RequireAsync(context, """
            SELECT has_schema_privilege(@schema, 'USAGE') AND NOT has_schema_privilege(@schema, 'CREATE')
                AND has_table_privilege('__CIS_OPERATIONS_SCHEMA__.schema_version', 'SELECT')
                AND (SELECT bool_and(has_table_privilege('__CIS_OPERATIONS_SCHEMA__.operation_journal', privilege))
                    FROM unnest(ARRAY['SELECT', 'INSERT', 'UPDATE', 'DELETE']) AS grant_option(privilege))
            """, "Operations runtime needs schema usage and its journal grants without schema CREATE.", token).ConfigureAwait(false);
        bool activated = await HasActivatedScopeAsync(context, null, token).ConfigureAwait(false);
        if (lifecycle || activated || await ReadPhysicalVersionAsync(context, token).ConfigureAwait(false) == LifecycleVersion)
        {
            await RequireAsync(context, """
                SELECT (SELECT bool_and(has_table_privilege('__CIS_OPERATIONS_SCHEMA__.operation_protection', privilege))
                         FROM unnest(ARRAY['SELECT', 'INSERT', 'UPDATE']) AS grant_option(privilege))
                    AND (SELECT bool_and(has_table_privilege('__CIS_OPERATIONS_SCHEMA__.operation_protection_membership', privilege))
                         FROM unnest(ARRAY['SELECT', 'INSERT']) AS grant_option(privilege))
                """, "Operations lifecycle runtime lacks grants for activation or protection evidence.", token).ConfigureAwait(false);
        }
        if (lifecycle || activated)
        {
            await RequireAsync(context, """
                SELECT has_table_privilege('__CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope', 'SELECT')
                    AND NOT has_table_privilege('__CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope', 'INSERT,UPDATE,DELETE,TRUNCATE,TRIGGER')
                    AND NOT has_any_column_privilege('__CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope', 'INSERT,UPDATE')
                """, "Operations runtime requires read-only access to the lifecycle scope registry.", token).ConfigureAwait(false);
        }
        if (activated || compatibleLogin is not null)
        {
            await using DbCommand identity = context.Command("SELECT SESSION_USER::text");
            if (await identity.ExecuteScalarAsync(token).ConfigureAwait(false) is not string login
                || (compatibleLogin is not null && !string.Equals(login, compatibleLogin, StringComparison.Ordinal)))
            {
                throw new PostgreSqlMigrationException("Operations activation requires its declared runtime login.");
            }
            await PostgreSqlMigrationRoleFence.RequireCompatibleAsync(context, login, token).ConfigureAwait(false);
        }
    }

    private static async Task<bool> HasScopeTableAsync(PostgreSqlMigrationContext context, CancellationToken token)
    {
        await using DbCommand inventory = context.Command(InSchema("""
            SELECT to_regclass('__CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope') IS NOT NULL
            """, context.Schema));
        return await inventory.ExecuteScalarAsync(token).ConfigureAwait(false) is true;
    }

    private static async Task<bool> HasActivatedScopeAsync(PostgreSqlMigrationContext context, string? login, CancellationToken token)
    {
        if (!await HasScopeTableAsync(context, token).ConfigureAwait(false))
        {
            return false;
        }

        await using DbCommand command = login is null
            ? context.Command(InSchema("SELECT __CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope_active()", context.Schema))
            : context.Command(InSchema("""
                SELECT EXISTS (SELECT 1 FROM __CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope WHERE compatible_login = @login)
                """, context.Schema), ("login", login));
        return await command.ExecuteScalarAsync(token).ConfigureAwait(false) is true;
    }

    private static async Task RequireAsync(PostgreSqlMigrationContext context, string sql, string problem,
        CancellationToken token, params (string Name, object Value)[] parameters)
    {
        await using DbCommand command = context.Command(InSchema(sql, context.Schema), [("schema", context.Schema), .. parameters]);
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is not true)
        {
            throw new PostgreSqlMigrationException(problem);
        }
    }

    private static async Task<bool> BackfillAsync(PostgreSqlMigrationContext context,
        PostgreSqlOperationLifecycleActivation activation, CancellationToken token)
    {
        await using DbCommand command = context.Command(InSchema(BackfillSql, context.Schema),
            [.. OwnerParameters(activation), ("batch", context.BatchSize)]);
        return await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
    }

    private static Task VerifyBackfillAsync(PostgreSqlMigrationContext context,
        PostgreSqlOperationLifecycleActivation activation, CancellationToken token) =>
        RequireAsync(context, """
            SELECT NOT EXISTS (
                SELECT 1 FROM __CIS_OPERATIONS_SCHEMA__.operation_journal
                WHERE application = @application AND environment = @environment AND scope = @scope AND incarnation_id IS NULL
            )
            """, "Operations is waiting for incarnation backfill in the selected scope.", token, OwnerParameters(activation));

    private static async Task ActivateAsync(PostgreSqlMigrationContext context,
        PostgreSqlOperationLifecycleActivation activation, CancellationToken token)
    {
        if (!string.Equals(context.RuntimeRole, activation.CompatibleLogin, StringComparison.Ordinal))
        {
            throw new PostgreSqlMigrationException("The selected runtime role differs from the Operations activation login.");
        }
        bool? existing = await ReadActivationAsync(context, activation, token).ConfigureAwait(false);
        if (existing is false)
        {
            throw new PostgreSqlMigrationException("The operation lifecycle scope is already bound to another runtime login.");
        }

        bool fresh = existing is null && activation.RetiredLogins.Count == 0;
        if (fresh)
        {
            // Hold no scope lock while waiting for old writes. Once we have the table barrier,
            // skip activation if a compatible transaction already holds this scope and needs the table.
            await AcquireFreshJournalBarrierAsync(context, token).ConfigureAwait(false);
        }
        await using (DbCommand ownership = context.Command(OwnerLockSql(shared: false, tryOnly: fresh),
            [("schema", context.Schema), .. OwnerParameters(activation)]))
        {
            object? acquired = await ownership.ExecuteScalarAsync(token).ConfigureAwait(false);
            if (fresh && acquired is not true)
            {
                throw new PostgreSqlMigrationException("The operation lifecycle scope has active compatible work. Retry activation after it settles.");
            }
        }
        await VerifyBackfillAsync(context, activation, token).ConfigureAwait(false);
        if (existing is true)
        {
            if (activation.RetiredLogins.Count == 0)
            {
                await PostgreSqlMigrationRoleFence.RequireCompatibleAsync(context, activation.CompatibleLogin, token).ConfigureAwait(false);
            }
            else
            {
                await PostgreSqlMigrationRoleFence.RequireRetiredOrRemovedAsync(context, activation.CompatibleLogin,
                    activation.RetiredLogins, token).ConfigureAwait(false);
            }
            return;
        }

        if (fresh)
        {
            await PostgreSqlMigrationRoleFence.RequireCompatibleAsync(context, activation.CompatibleLogin, token).ConfigureAwait(false);
            await VerifyFreshScopeAsync(context, activation, token).ConfigureAwait(false);
        }
        else
        {
            await PostgreSqlMigrationRoleFence.RequireRetiredAsync(context, activation.CompatibleLogin,
                activation.RetiredLogins, token).ConfigureAwait(false);
        }

        await using DbCommand command = context.Command(InSchema("""
            INSERT INTO __CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope
                (application, environment, scope, compatible_login)
            VALUES (@application, @environment, @scope, @login)
            ON CONFLICT (application, environment, scope) DO NOTHING
            """, context.Schema), [.. OwnerParameters(activation), ("login", activation.CompatibleLogin)]);
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        await VerifyActivationAsync(context, activation, token).ConfigureAwait(false);
    }

    private static async Task AcquireFreshJournalBarrierAsync(PostgreSqlMigrationContext context, CancellationToken token)
    {
        // Wait within the migration lock budget for in-flight legacy writes to become visible. Old writers
        // do not take the owner advisory lock, but their admitted journal work holds a table write lock.
        await using DbCommand barrier = context.Command(InSchema("""
            SET LOCAL row_security = off;
            LOCK TABLE __CIS_OPERATIONS_SCHEMA__.operation_journal IN SHARE MODE
            """, context.Schema));
        await barrier.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }

    private static Task VerifyFreshScopeAsync(PostgreSqlMigrationContext context,
        PostgreSqlOperationLifecycleActivation activation, CancellationToken token) =>
        RequireAsync(context, """
            SELECT NOT EXISTS (SELECT 1 FROM __CIS_OPERATIONS_SCHEMA__.operation_journal
                WHERE application = @application AND environment = @environment AND scope = @scope)
            AND NOT EXISTS (SELECT 1 FROM __CIS_OPERATIONS_SCHEMA__.operation_protection
                WHERE application = @application AND environment = @environment AND scope = @scope)
            """, "This Operations scope has retained evidence. Declare and retire its old logins before activation.", token,
            OwnerParameters(activation));

    private static async Task<bool?> ReadActivationAsync(PostgreSqlMigrationContext context,
        PostgreSqlOperationLifecycleActivation activation, CancellationToken token)
    {
        await using DbCommand command = context.Command(InSchema("""
            SELECT compatible_login = @login FROM __CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope
            WHERE application = @application AND environment = @environment AND scope = @scope
            """, context.Schema), [.. OwnerParameters(activation), ("login", activation.CompatibleLogin)]);
        return await command.ExecuteScalarAsync(token).ConfigureAwait(false) as bool?;
    }

    private static async Task VerifyActivationAsync(PostgreSqlMigrationContext context,
        PostgreSqlOperationLifecycleActivation activation, CancellationToken token)
    {
        if (await ReadActivationAsync(context, activation, token).ConfigureAwait(false) is not true)
        {
            throw new PostgreSqlMigrationException("The operation lifecycle scope is inactive or is bound to another runtime login.");
        }
    }

    internal static string OwnerLockSql(bool shared, bool tryOnly = false) => $"""
        SELECT pg_catalog.pg_{(tryOnly ? "try_" : "")}advisory_xact_lock{(shared ? "_shared" : "")}(
            pg_catalog.hashtextextended(
                pg_catalog.jsonb_build_array('cis.operations.lifecycle', @schema::text, @application::text, @environment::text, @scope::text)::text, 0))
        """;

    private static (string Name, object Value)[] OwnerParameters(PostgreSqlOperationLifecycleActivation activation) =>
        [("application", activation.Application), ("environment", activation.Environment), ("scope", activation.Scope)];
}
