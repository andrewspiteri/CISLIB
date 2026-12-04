using System.Data.Common;
using CIS.Persistence.PostgreSql;
using CIS.Security;

namespace CIS.Messaging.PostgreSql;

/// <summary>Names the exact owner and dedicated login boundary for finite delivery activation.</summary>
public sealed class PostgreSqlMessagingExpiryActivation
{
    /// <summary>Creates a deployment declaration for a fresh owner or after the named legacy publishers' retirement.</summary>
    public PostgreSqlMessagingExpiryActivation(string application, string environment, string runtimeRole, IReadOnlyList<string> retiredRoles)
    {
        _ = new CapabilityTarget(application, environment);
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeRole);
        ArgumentNullException.ThrowIfNull(retiredRoles);
        Application = application;
        Environment = environment;
        RuntimeRole = runtimeRole;
        RetiredRoles = Array.AsReadOnly(retiredRoles.ToArray());
    }

    internal string Application
    {
        get;
    }
    internal string Environment
    {
        get;
    }
    internal string RuntimeRole
    {
        get;
    }
    internal IReadOnlyList<string> RetiredRoles
    {
        get;
    }
}

public static partial class PostgreSqlMessagingSchema
{
    private const string BaseBaseline = "messaging-v2";
    private const string OfflineExpiryBaseline = "messaging-v3-offline";
    private const string ExpandScript = "online-expiry-expand.sql";
    private const string OwnerGateScript = "online-expiry-owner-gate.sql";
    private const string ValidateChecks = """
        ALTER TABLE __CIS_MESSAGING_SCHEMA__.outbox
            VALIDATE CONSTRAINT outbox_state_v3,
            VALIDATE CONSTRAINT outbox_payload_v3,
            VALIDATE CONSTRAINT outbox_expiry_policy_v3,
            VALIDATE CONSTRAINT outbox_expiry_evidence_v3
        """;

    /// <summary>Returns the packaged ordinary Messaging contract and any explicitly selected expiry prerequisites.</summary>
    /// <remarks>Declaring the expiry structures does not start finite production. Activation is scoped to the stored application and environment.</remarks>
    public static PostgreSqlMigrationModule GetMigrationModule(string schema = "cis_messaging", bool requireFeature = false,
        PostgreSqlMessagingExpiryActivation? activation = null)
    {
        schema = PostgreSqlMessagingSettings.SchemaName(schema);
        var installation = new PostgreSqlMigrationStep("install-v2", ReadResource("install-v2.sql"),
            (context, token) => ExecuteMigrationAsync(context, GetInstallationSql(context.Schema), token));
        PostgreSqlMigrationStep[] steps = requireFeature || activation is not null
            ?
            [
                new("online-expiry-expand", ReadResource(ExpandScript),
                    (context, token) => ExecuteMigrationAsync(context, ReadSql(ExpandScript, context.Schema), token))
                {
                    AdoptFrom = [OfflineExpiryBaseline],
                    Verify = (context, token) => VerifyExpiryAsync(context, validated: false, token)
                },
                new("online-expiry-validate", ValidateChecks,
                    (context, token) => ExecuteMigrationAsync(context, InSchema(ValidateChecks, context.Schema), token))
                {
                    AdoptFrom = [OfflineExpiryBaseline],
                    Verify = (context, token) => VerifyExpiryAsync(context, validated: true, token)
                },
                ExpiryIndex("outbox_delivery_expiry_due", "expiry_deadline", "(expiry_policy_id IS NOT NULL)"),
                ExpiryIndex("outbox_delivery_expiry_open", "expiry_deadline",
                    "((expiry_policy_id IS NOT NULL) AND ((expiry_recorded_at IS NULL) OR (envelope IS NOT NULL)))"),
                ExpiryIndex("outbox_delivery_expiry_metadata", "expiry_metadata_deadline",
                    "((expiry_policy_id IS NOT NULL) AND (expiry_metadata_deadline IS NOT NULL))"),
                new("online-expiry-owner-gate", ReadResource(OwnerGateScript),
                    (context, token) => ExecuteMigrationAsync(context, ReadSql(OwnerGateScript, context.Schema), token))
                {
                    Verify = VerifyOwnerGateAsync
                }
            ]
            : [];

        return new("messaging", schema, "messaging.v2", installation, RecognizeAsync, VerifyBaseAsync, steps)
        {
            GrantRuntime = GrantRuntimeAsync,
            VerifyRuntime = (context, token) => VerifyRuntimeAsync(context, activation?.RuntimeRole, token),
            Activate = activation is null ? null : (context, token) => ActivateAsync(context, activation, token),
            VerifyActivation = activation is null ? null : (context, token) => VerifyActivationAsync(context, activation, token)
        };
    }

    private static async Task<string?> RecognizeAsync(PostgreSqlMigrationContext context, CancellationToken token)
    {
        await using DbCommand marker = context.Command("SELECT to_regclass(@name) IS NOT NULL", ("name", Relation(context.Schema, "schema_version")));
        if (await marker.ExecuteScalarAsync(token).ConfigureAwait(false) is not true)
        {
            await RequireAsync(context, """
                SELECT NOT EXISTS (
                    SELECT 1 FROM pg_class AS relation JOIN pg_namespace AS scope ON scope.oid=relation.relnamespace
                    WHERE scope.nspname=@schema AND relation.relname IN ('outbox','processing','rejections','storage_budget',
                        'delivery_expiry_activation','outbox_delivery_expiry_due','outbox_delivery_expiry_open','outbox_delivery_expiry_metadata')
                )
                """, "Messaging tables exist without a recognized schema marker.", token, ("schema", context.Schema)).ConfigureAwait(false);
            return null;
        }

        await VerifyBaseAsync(context, token).ConfigureAwait(false);
        int version = await ReadLegacyVersionAsync(context, token).ConfigureAwait(false);
        if (version == DeliveryExpiryVersion)
        {
            foreach (PostgreSqlMigrationStep step in GetMigrationModule(context.Schema, requireFeature: true).Steps.Where(step => !step.Transactional))
            {
                await step.Verify!(context, token).ConfigureAwait(false);
            }
            return OfflineExpiryBaseline;
        }

        await RequireAsync(context, """
            SELECT NOT EXISTS (
                SELECT 1 FROM pg_attribute WHERE attrelid=to_regclass(@outbox) AND attname='expiry_policy_id' AND NOT attisdropped
            ) AND to_regclass(@activation) IS NULL
                AND NOT EXISTS (SELECT 1 FROM pg_class WHERE relnamespace=to_regnamespace(quote_ident(@schema))
                    AND relname IN ('outbox_delivery_expiry_due','outbox_delivery_expiry_open','outbox_delivery_expiry_metadata'))
            """, "Messaging v2 has an unrecognized partial expiry installation.", token,
            ("outbox", Relation(context.Schema, "outbox")),
            ("activation", Relation(context.Schema, "delivery_expiry_activation")), ("schema", context.Schema)).ConfigureAwait(false);
        return BaseBaseline;
    }

    private static async Task<int> ReadLegacyVersionAsync(PostgreSqlMigrationContext context, CancellationToken token)
    {
        await using DbCommand command = context.Command($"SELECT CASE WHEN count(*)=1 AND bool_and(singleton) THEN min(version) END FROM {Relation(context.Schema, "schema_version")}");
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is int version && version is Version or DeliveryExpiryVersion)
        {
            return version;
        }

        throw new PostgreSqlMigrationException("Messaging has an unsupported or malformed version marker.");
    }

    private static async Task VerifyBaseAsync(PostgreSqlMigrationContext context, CancellationToken token)
    {
        await VerifyColumnsAsync(context, BaseColumns, "Messaging base tables do not match the installed contract.", token).ConfigureAwait(false);
        int version = await ReadLegacyVersionAsync(context, token).ConfigureAwait(false);
        await RequireAsync(context, """
            SELECT (SELECT count(*) FROM pg_constraint WHERE contype='p' AND convalidated
                       AND conrelid IN (to_regclass(@marker),to_regclass(@outbox),to_regclass(@processing),to_regclass(@rejections),to_regclass(@budget)))=5
                AND (SELECT count(*) FROM pg_constraint WHERE contype='f' AND convalidated
                       AND conrelid IN (to_regclass(@outbox),to_regclass(@processing),to_regclass(@rejections))
                       AND confrelid IN (to_regclass(@outbox),to_regclass(@processing),to_regclass(@rejections)))=6
                AND (SELECT count(*) FROM pg_index AS information JOIN pg_class AS named ON named.oid=information.indexrelid
                       WHERE indrelid=to_regclass(@outbox) AND indisvalid AND indisready
                           AND named.relname IN ('outbox_handoff_identity','outbox_admission','outbox_backlog','outbox_rejection_reply'))=4
            """, "Messaging base keys or indexes are missing or invalid.", token,
            ("marker", Relation(context.Schema, "schema_version")), ("outbox", Relation(context.Schema, "outbox")),
            ("processing", Relation(context.Schema, "processing")), ("rejections", Relation(context.Schema, "rejections")),
            ("budget", Relation(context.Schema, "storage_budget"))).ConfigureAwait(false);
        if (version == DeliveryExpiryVersion)
        {
            await VerifyExpiryAsync(context, validated: true, token).ConfigureAwait(false);
        }
    }

    private static async Task VerifyExpiryAsync(PostgreSqlMigrationContext context, bool validated, CancellationToken token)
    {
        await VerifyColumnsAsync(context, ExpiryColumns, "Messaging expiry columns do not match the supported layout.", token).ConfigureAwait(false);
        await RequireAsync(context, """
            SELECT (SELECT count(*) FROM pg_constraint WHERE conrelid=to_regclass(@outbox) AND contype='c'
                       AND conname IN ('outbox_state_v3','outbox_payload_v3','outbox_expiry_policy_v3','outbox_expiry_evidence_v3')
                       AND (NOT @validated OR convalidated))=4
                AND (SELECT count(*) FROM pg_trigger AS trigger
                       JOIN pg_proc AS routine ON routine.oid=trigger.tgfoid
                       JOIN pg_namespace AS scope ON scope.oid=routine.pronamespace
                       WHERE scope.nspname=@schema AND NOT tgisinternal AND tgenabled IN ('O','A')
                          AND ((tgrelid=to_regclass(@outbox) AND tgname='outbox_expiry_immutability' AND proname='guard_outbox_expiry')
                            OR (tgrelid=to_regclass(@processing) AND tgname='processing_finite_source_anchor' AND proname='guard_finite_source_anchor')
                            OR (tgrelid=to_regclass(@rejections) AND tgname='rejection_finite_source_anchor' AND proname='guard_finite_source_anchor')))=3
            """, "Messaging expiry checks or immutability guards are not installed as required.", token,
            ("outbox", Relation(context.Schema, "outbox")), ("processing", Relation(context.Schema, "processing")),
            ("rejections", Relation(context.Schema, "rejections")), ("schema", context.Schema), ("validated", validated)).ConfigureAwait(false);
    }

    private static async Task VerifyOwnerGateAsync(PostgreSqlMigrationContext context, CancellationToken token)
    {
        await VerifyColumnsAsync(context, "('delivery_expiry_activation','application','text',true),"
            + "('delivery_expiry_activation','environment','text',true),('delivery_expiry_activation','runtime_role','oid',true)",
            "Messaging owner activation has an incompatible shape.", token).ConfigureAwait(false);
        await RequireAsync(context, """
            SELECT (SELECT relrowsecurity FROM pg_class WHERE oid=to_regclass(@outbox))
                AND (SELECT relrowsecurity FROM pg_class WHERE oid=to_regclass(@activation))
                AND EXISTS (SELECT 1 FROM pg_policy AS policy
                    JOIN pg_depend AS dependency ON dependency.classid='pg_policy'::regclass AND dependency.objid=policy.oid
                    JOIN pg_proc AS routine ON dependency.refclassid='pg_proc'::regclass AND dependency.refobjid=routine.oid
                    JOIN pg_namespace AS scope ON scope.oid=routine.pronamespace
                    WHERE policy.polrelid=to_regclass(@outbox) AND policy.polname='delivery_expiry_owner_access'
                        AND NOT policy.polpermissive AND policy.polcmd='*' AND policy.polroles=ARRAY[0::oid]
                        AND policy.polwithcheck IS NULL AND scope.nspname=@schema AND routine.proname='permits_expiry_owner' AND routine.prosecdef)
                AND EXISTS (SELECT 1 FROM pg_policy WHERE polrelid=to_regclass(@outbox)
                    AND polname='delivery_expiry_base_access' AND polpermissive AND polcmd='*' AND polroles=ARRAY[0::oid]
                    AND pg_get_expr(polqual,polrelid)='true' AND polwithcheck IS NULL)
                AND NOT EXISTS (SELECT 1 FROM pg_policy WHERE polrelid=to_regclass(@activation))
            """, "Messaging owner activation policies are missing or incompatible.", token,
            ("outbox", Relation(context.Schema, "outbox")), ("activation", Relation(context.Schema, "delivery_expiry_activation")),
            ("schema", context.Schema)).ConfigureAwait(false);
    }

    private static Task GrantRuntimeAsync(PostgreSqlMigrationContext context, string runtimeRole, CancellationToken token)
    {
        string role = PostgreSqlMigrationContext.QuoteIdentifier(runtimeRole);
        string schema = PostgreSqlMigrationContext.QuoteIdentifier(context.Schema);
        return ExecuteMigrationAsync(context, $"""
            GRANT USAGE ON SCHEMA {schema} TO {role};
            GRANT SELECT ON {Relation(context.Schema, "schema_version")} TO {role};
            GRANT SELECT, INSERT, UPDATE, DELETE ON {Relation(context.Schema, "storage_budget")}, {Relation(context.Schema, "outbox")},
                {Relation(context.Schema, "processing")}, {Relation(context.Schema, "rejections")} TO {role};
            """, token);
    }

    private static async Task VerifyRuntimeAsync(PostgreSqlMigrationContext context, string? expectedRole, CancellationToken token)
    {
        if (expectedRole is not null)
        {
            await RequireAsync(context, "SELECT session_user::text=@role",
                "The actual runtime login differs from the declared expiry activation login.", token, ("role", expectedRole)).ConfigureAwait(false);
        }
        await VerifyRoleAccessAsync(context, expectedRole ?? string.Empty, token).ConfigureAwait(false);
    }

    private static Task VerifyRoleAccessAsync(PostgreSqlMigrationContext context, string role, CancellationToken token)
        => RequireAsync(context, """
            SELECT has_schema_privilege(coalesce(nullif(@role,''),session_user::text),@schema,'USAGE')
                AND has_table_privilege(coalesce(nullif(@role,''),session_user::text),@marker,'SELECT')
                AND NOT EXISTS (
                    SELECT 1 FROM (VALUES (@outbox),(@processing),(@rejections),(@budget)) AS required(relation)
                    CROSS JOIN (SELECT coalesce(nullif(@role,''),session_user::text) AS name) AS login
                    WHERE NOT (has_table_privilege(login.name,required.relation,'SELECT')
                        AND has_table_privilege(login.name,required.relation,'INSERT')
                        AND has_table_privilege(login.name,required.relation,'UPDATE')
                        AND has_table_privilege(login.name,required.relation,'DELETE'))
                )
            """, "The declared Messaging login lacks required runtime reads or writes.", token,
            ("role", role), ("schema", context.Schema), ("marker", Relation(context.Schema, "schema_version")),
            ("outbox", Relation(context.Schema, "outbox")), ("processing", Relation(context.Schema, "processing")),
            ("rejections", Relation(context.Schema, "rejections")), ("budget", Relation(context.Schema, "storage_budget")));

    private static async Task ActivateAsync(PostgreSqlMigrationContext context, PostgreSqlMessagingExpiryActivation activation, CancellationToken token)
    {
        if (!string.Equals(context.RuntimeRole, activation.RuntimeRole, StringComparison.Ordinal))
        {
            throw new PostgreSqlMigrationException("The deployment selected another runtime login for Messaging expiry.");
        }
        if (activation.RetiredRoles.Count == 0)
        {
            await PostgreSqlMigrationRoleFence.RequireCompatibleAsync(context, activation.RuntimeRole, token).ConfigureAwait(false);
            // Every supported writer establishes its owner's budget on its original transaction.
            // The keyed witness keeps activation independent of unrelated outbox size.
            await RequireAsync(context, $"""
                SELECT {Relation(context.Schema, "expiry_owner_matches_role")}(@application,@environment,@role)
                    OR NOT EXISTS (SELECT 1 FROM {Relation(context.Schema, "storage_budget")}
                        WHERE application=@application AND environment=@environment)
                """, "This Messaging owner has an existing footprint. Declare and retire its old logins before activation.", token,
                ("application", activation.Application), ("environment", activation.Environment), ("role", activation.RuntimeRole)).ConfigureAwait(false);
        }
        else
        {
            await PostgreSqlMigrationRoleFence.RequireRetiredAsync(context, activation.RuntimeRole, activation.RetiredRoles, token).ConfigureAwait(false);
        }
        await VerifyRoleAccessAsync(context, activation.RuntimeRole, token).ConfigureAwait(false);
        string gate = Relation(context.Schema, "delivery_expiry_activation");
        await using DbCommand command = context.Command($"""
            INSERT INTO {gate} (application, environment, runtime_role)
            SELECT @application,@environment,oid FROM pg_roles WHERE rolname=@role
            ON CONFLICT (application,environment) DO NOTHING
            """, ("application", activation.Application), ("environment", activation.Environment), ("role", activation.RuntimeRole));
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        await VerifyActivationAsync(context, activation, token).ConfigureAwait(false);
    }

    private static Task VerifyActivationAsync(PostgreSqlMigrationContext context, PostgreSqlMessagingExpiryActivation activation, CancellationToken token)
        => RequireAsync(context, $"""
            SELECT {Relation(context.Schema, "expiry_owner_matches_role")}(@application,@environment,@role)
            """, "Messaging expiry for this owner does not have the declared runtime login.", token,
            ("role", activation.RuntimeRole), ("application", activation.Application), ("environment", activation.Environment));

    private static PostgreSqlMigrationStep ExpiryIndex(string name, string deadline, string where)
    {
        string definition = $"CREATE INDEX {name} ON __CIS_MESSAGING_SCHEMA__.outbox USING btree (application, environment, {deadline}, record_id) WHERE {where}";
        string create = definition.Replace("CREATE INDEX ", "CREATE INDEX CONCURRENTLY ", StringComparison.Ordinal);
        return new(name, create, async (context, token) =>
        {
            string expected = await IndexDefinitionAsync(context, definition, token).ConfigureAwait(false);
            await PostgreSqlMigrationIndex.ApplyAsync(context, name, expected, InSchema(create, context.Schema), token).ConfigureAwait(false);
        })
        {
            Transactional = false,
            AdoptFrom = [OfflineExpiryBaseline],
            Verify = async (context, token) =>
            {
                string expected = await IndexDefinitionAsync(context, definition, token).ConfigureAwait(false);
                await PostgreSqlMigrationIndex.VerifyAsync(context, name, expected, token).ConfigureAwait(false);
            }
        };
    }

    private static async Task<string> IndexDefinitionAsync(PostgreSqlMigrationContext context, string definition, CancellationToken token)
    {
        await using DbCommand command = context.Command("SELECT quote_ident(@schema)", ("schema", context.Schema));
        string schema = (string)(await command.ExecuteScalarAsync(token).ConfigureAwait(false))!;
        return definition.Replace("__CIS_MESSAGING_SCHEMA__", schema, StringComparison.Ordinal);
    }

    private static async Task ExecuteMigrationAsync(PostgreSqlMigrationContext context, string sql, CancellationToken token)
    {
        await using DbCommand command = context.Command(sql);
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }

    private static Task VerifyColumnsAsync(PostgreSqlMigrationContext context, string columns, string failure, CancellationToken token)
        => RequireAsync(context, $"""
            SELECT NOT EXISTS (
                SELECT 1 FROM (VALUES {columns}) AS required(table_name,column_name,column_type,required_value)
                LEFT JOIN pg_class AS relation ON relation.relnamespace=to_regnamespace(quote_ident(@schema))
                    AND relation.relname=required.table_name AND relation.relkind='r'
                LEFT JOIN pg_attribute AS attribute ON attribute.attrelid=relation.oid AND attribute.attname=required.column_name
                    AND attribute.attnum>0 AND NOT attribute.attisdropped
                WHERE format_type(attribute.atttypid,attribute.atttypmod) IS DISTINCT FROM required.column_type
                    OR attribute.attnotnull IS DISTINCT FROM required.required_value
            )
            """, failure, token, ("schema", context.Schema));

    private static async Task RequireAsync(PostgreSqlMigrationContext context, string sql, string failure,
        CancellationToken token, params (string Name, object Value)[] parameters)
    {
        await using DbCommand command = context.Command(sql, parameters);
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is not true)
        {
            throw new PostgreSqlMigrationException(failure);
        }
    }

    private static string Relation(string schema, string name) => $"\"{schema}\".\"{name}\"";

    private static string InSchema(string sql, string schema)
        => sql.Replace("__CIS_MESSAGING_SCHEMA__", $"\"{schema}\"", StringComparison.Ordinal);
}
