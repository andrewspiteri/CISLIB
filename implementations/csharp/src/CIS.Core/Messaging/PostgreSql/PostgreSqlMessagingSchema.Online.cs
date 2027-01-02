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
    private const string RetentionGateScript = "online-expiry-retention-gate.sql";
    private const string WriterFenceScript = "online-expiry-writer-fence.sql";
    private const string AnchorLookupScript = "online-expiry-anchor-lookup.sql";
    private const string OwnerGateStep = "online-expiry-owner-gate";
    private const string RetentionGateStep = "online-expiry-retention-gate";
    private const string WriterFenceStep = "online-expiry-writer-fence";
    private const string AnchorLookupStep = "online-expiry-anchor-lookup";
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
                    (context, token) => ApplyRelationChangesAsync(context, ExpandScript, token))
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
                new(OwnerGateStep, ReadResource(OwnerGateScript),
                    (context, token) => ExecuteMigrationAsync(context, ReadSql(OwnerGateScript, context.Schema), token))
                {
                    Verify = VerifyOwnerGateAsync
                },
                new(RetentionGateStep, ReadResource(RetentionGateScript),
                    (context, token) => ApplyRelationChangesAsync(context, RetentionGateScript, token))
                {
                    Verify = VerifyRetentionGateAsync
                },
                new(WriterFenceStep, ReadResource(WriterFenceScript),
                    (context, token) => ExecuteMigrationAsync(context, ReadSql(WriterFenceScript, context.Schema), token))
                {
                    Verify = VerifyWriterFenceAsync
                },
                new(AnchorLookupStep, ReadResource(AnchorLookupScript), ApplyAnchorLookupAsync)
                {
                    Verify = VerifyAnchorLookupAsync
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

    private static async Task VerifyExpiryAsync(PostgreSqlMigrationContext context, bool validated, CancellationToken token)
    {
        await VerifyColumnsAsync(context, ExpiryColumns, "Messaging expiry columns do not match the supported layout.", token).ConfigureAwait(false);
        await VerifyDefaultsAsync(context, ExpiryDefaults, token).ConfigureAwait(false);
        await VerifyExpiryChecksAsync(context, validated, token).ConfigureAwait(false);
        await VerifyExpiryTriggersAsync(context, token).ConfigureAwait(false);
        // Verify a legacy function before the owner gate can grant it owner execution.
        await VerifyAnchorRoutineAsync(context, allowExpansion: true, allowLegacyInvoker: true, token).ConfigureAwait(false);
    }

    private static Task VerifyExpiryChecksAsync(PostgreSqlMigrationContext context, bool validated, CancellationToken token)
        // Fingerprints of PostgreSQL 18 pg_get_expr(conbin,conrelid) for the immutable migrate-v3.sql expressions.
        // Rendering settings are transaction-local and an expression argument depends on their result.
        => RequireAsync(context, """
            WITH formatting AS MATERIALIZED
            (
                SELECT set_config('TimeZone','UTC',true) AS zone,
                    set_config('DateStyle','ISO, MDY',true) AS date_style,
                    set_config('IntervalStyle','postgres',true) AS interval_style
            ), expected(name, fingerprint) AS
            (
                VALUES ('outbox_state_v3','1bd5d04eb02f2fd3286280a2259d238b2546eefdbc9e78828120cbf82b9a5838'),
                    ('outbox_payload_v3','b276ff7be71442d9a0c757f231f250a4598e3acbf8530e257a5ad12950870c56'),
                    ('outbox_expiry_policy_v3','f74c09f4ade892125c03b63c8d7d487b39a541cd9e46f87fcbaecebe4f627ce4'),
                    ('outbox_expiry_evidence_v3','f1b004d16bd18f1c4171f95569b5359392f40fdcde09ed6e09fb4600b6b17bc5')
            )
            SELECT NOT EXISTS (
                SELECT expected.name FROM expected CROSS JOIN formatting
                WHERE NOT EXISTS (
                    SELECT 1 FROM pg_constraint AS installed
                    WHERE installed.conrelid=to_regclass(@outbox) AND installed.contype='c' AND installed.conname=expected.name
                        AND installed.conenforced AND NOT installed.connoinherit AND (NOT @validated OR installed.convalidated)
                        AND encode(sha256(convert_to(pg_get_expr(installed.conbin,installed.conrelid,
                            formatting.zone IS NULL OR formatting.date_style IS NULL OR formatting.interval_style IS NULL),'UTF8')),'hex')=expected.fingerprint)
            )
            """, "Messaging expiry check definitions or validation state do not match the packaged contract.", token,
            ("outbox", Relation(context.Schema, "outbox")), ("validated", validated));

    private static Task VerifyExpiryTriggersAsync(PostgreSqlMigrationContext context, CancellationToken token)
        => RequireAsync(context, """
            WITH expected(name, event, relation, routine) AS
            (
                VALUES ('outbox_expiry_immutability','UPDATE','outbox','guard_outbox_expiry'),
                    ('processing_finite_source_anchor','INSERT OR UPDATE OF handoff_id, reply_id','processing','guard_finite_source_anchor'),
                    ('rejection_finite_source_anchor','INSERT OR UPDATE OF handoff_id, reply_id','rejections','guard_finite_source_anchor')
            )
            SELECT NOT EXISTS (
                SELECT expected.name FROM expected WHERE NOT EXISTS (
                    SELECT 1 FROM pg_trigger AS installed
                    WHERE installed.tgrelid=to_regclass(quote_ident(@schema) || '.' || expected.relation)
                        AND installed.tgname=expected.name AND NOT installed.tgisinternal AND installed.tgenabled IN ('O','A')
                        AND pg_get_triggerdef(installed.oid)='CREATE TRIGGER ' || expected.name || ' BEFORE ' || expected.event
                            || ' ON ' || quote_ident(@schema) || '.' || expected.relation || ' FOR EACH ROW EXECUTE FUNCTION '
                            || quote_ident(@schema) || '.' || expected.routine || '()')
            )
            """, "Messaging expiry guard trigger definitions do not match the packaged contract.", token, ("schema", context.Schema));

    private static async Task VerifyRecordedOwnerBoundaryAsync(PostgreSqlMigrationContext context, CancellationToken token)
    {
        string gate = Relation(context.Schema, "delivery_expiry_activation");
        await using DbCommand installed = context.Command("SELECT to_regclass(@name) IS NOT NULL", ("name", gate));
        bool present = await installed.ExecuteScalarAsync(token).ConfigureAwait(false) is true
            || await context.HasRecordedStepAsync("messaging", OwnerGateStep, token).ConfigureAwait(false)
            || await context.HasRecordedStepAsync("messaging", RetentionGateStep, token).ConfigureAwait(false)
            || await context.HasRecordedStepAsync("messaging", WriterFenceStep, token).ConfigureAwait(false);
        if (present)
        {
            await VerifyExpiryAsync(context, validated: true, token).ConfigureAwait(false);
            await VerifyOwnerGateAsync(context, token).ConfigureAwait(false);
            await VerifyRetentionGateAsync(context, token).ConfigureAwait(false);
            await VerifyWriterFenceAsync(context, token).ConfigureAwait(false);
            if (await context.HasRecordedStepAsync("messaging", AnchorLookupStep, token).ConfigureAwait(false))
            {
                await VerifyAnchorLookupAsync(context, token).ConfigureAwait(false);
            }
        }
    }

    private static async Task VerifyOwnerGateAsync(PostgreSqlMigrationContext context, CancellationToken token)
    {
        await VerifyColumnsAsync(context, "('delivery_expiry_activation','application','text',true),"
            + "('delivery_expiry_activation','environment','text',true),('delivery_expiry_activation','runtime_role','oid',true)",
            "Messaging owner activation has an incompatible shape.", token).ConfigureAwait(false);
        string packaged = ReadSql(OwnerGateScript, context.Schema).Replace("\r\n", "\n", StringComparison.Ordinal);
        await RequireAsync(context, """
            WITH ledger AS
            (
                SELECT relation.relowner FROM pg_class AS relation
                WHERE relation.oid=to_regclass(@activation) AND relation.relrowsecurity AND NOT relation.relforcerowsecurity
                    AND NOT EXISTS (SELECT 1 FROM pg_policy WHERE polrelid=relation.oid)
            ), expected(signature, body, arguments) AS
            (
                VALUES (@guard,@guard_body,ARRAY['owner_application','owner_environment','finite']),
                    (@binding,@binding_body,ARRAY['owner_application','owner_environment','expected_role'])
            )
            SELECT EXISTS (SELECT 1 FROM ledger)
                AND NOT EXISTS (SELECT 1 FROM expected CROSS JOIN ledger WHERE NOT EXISTS (
                    SELECT 1 FROM pg_proc AS routine JOIN pg_language AS language ON language.oid=routine.prolang
                    WHERE routine.oid=to_regprocedure(expected.signature) AND routine.proowner=ledger.relowner
                        AND language.lanname='sql' AND routine.prokind='f' AND routine.provolatile='s' AND routine.proparallel='u'
                        AND routine.prosecdef AND NOT routine.proisstrict AND NOT routine.proleakproof
                        AND routine.prorettype='boolean'::regtype AND NOT routine.proretset
                        AND routine.proargnames=expected.arguments AND routine.pronargdefaults=0 AND routine.provariadic=0
                        AND routine.proconfig=ARRAY['search_path=pg_catalog, pg_temp']
                        AND replace(routine.prosrc,E'\r\n',E'\n')=expected.body
                        AND has_function_privilege(routine.oid,'EXECUTE')
                        AND has_table_privilege(routine.proowner,to_regclass(@marker),'SELECT')))
            """, "Messaging owner activation routines or ledger security do not match the packaged contract.", token,
            ("activation", Relation(context.Schema, "delivery_expiry_activation")),
            ("marker", Relation(context.Schema, "schema_version")),
            ("guard", Relation(context.Schema, "permits_expiry_owner") + "(text,text,boolean)"),
            ("guard_body", packaged.Split("$owner_access$", StringSplitOptions.None)[1]),
            ("binding", Relation(context.Schema, "expiry_owner_matches_role") + "(text,text,text)"),
            ("binding_body", packaged.Split("$owner_role$", StringSplitOptions.None)[1])).ConfigureAwait(false);
        await VerifyOwnerPolicyAsync(context, "outbox", "(expiry_policy_id IS NOT NULL)", token).ConfigureAwait(false);
    }

    private static async Task VerifyRetentionGateAsync(PostgreSqlMigrationContext context, CancellationToken token)
    {
        await VerifyOwnerPolicyAsync(context, "processing", "false", token).ConfigureAwait(false);
        await VerifyOwnerPolicyAsync(context, "rejections", "false", token).ConfigureAwait(false);
        await VerifyOwnerPolicyAsync(context, "storage_budget", "false", token).ConfigureAwait(false);
    }

    private static Task VerifyWriterFenceAsync(PostgreSqlMigrationContext context, CancellationToken token)
    {
        string packaged = ReadSql(WriterFenceScript, context.Schema).Replace("\r", string.Empty, StringComparison.Ordinal);
        return RequireAsync(context, """
            SELECT EXISTS (SELECT 1 FROM pg_trigger AS installed JOIN pg_proc AS routine ON routine.oid=installed.tgfoid
                WHERE installed.tgrelid=to_regclass(@budget) AND installed.tgname='expiry_owner_first_write'
                    AND NOT installed.tgisinternal AND installed.tgenabled IN ('O','A')
                    AND routine.oid=to_regprocedure(@guard) AND routine.provolatile='v'
                    AND replace(routine.prosrc,chr(13),'')=@guard_body
                    AND pg_get_triggerdef(installed.oid)='CREATE TRIGGER expiry_owner_first_write BEFORE INSERT ON '
                        || quote_ident(@schema) || '.storage_budget FOR EACH ROW EXECUTE FUNCTION '
                        || quote_ident(@schema) || '.guard_expiry_owner_first_write()')
                AND EXISTS (SELECT 1 FROM pg_proc WHERE oid=to_regprocedure(@key)
                    AND replace(prosrc,chr(13),'')=@key_body)
            """, "Messaging activation writer fencing is missing, disabled, or incompatible.", token,
            ("budget", Relation(context.Schema, "storage_budget")), ("schema", context.Schema),
            ("guard", Relation(context.Schema, "guard_expiry_owner_first_write") + "()"),
            ("guard_body", packaged.Split("$owner_first_write$", StringSplitOptions.None)[1]),
            ("key", Relation(context.Schema, "expiry_owner_lock_key") + "(text,text)"),
            ("key_body", packaged.Split("$owner_lock_key$", StringSplitOptions.None)[1]));
    }

    /// <summary>Upgrade only a recognized guard under the deployment transaction, before recording the new step.</summary>
    /// <remarks>The expansion and the offline installer can supply different original bodies. By this point
    /// the owner gate must already protect both. Never repair an unknown routine by overwriting it.</remarks>
    private static async Task ApplyAnchorLookupAsync(PostgreSqlMigrationContext context, CancellationToken token)
    {
        await VerifyExpiryTriggersAsync(context, token).ConfigureAwait(false);
        await VerifyAnchorRoutineAsync(context, allowExpansion: true, allowLegacyInvoker: false, token).ConfigureAwait(false);
        await ExecuteMigrationAsync(context, ReadSql(AnchorLookupScript, context.Schema), token).ConfigureAwait(false);
    }

    /// <summary>Once the step is recorded, only the new lookup body is valid.</summary>
    private static Task VerifyAnchorLookupAsync(PostgreSqlMigrationContext context, CancellationToken token)
        => VerifyAnchorRoutineAsync(context, allowExpansion: false, allowLegacyInvoker: false, token);

    /// <summary>Require the outbox owner's exact guard and fixed search path for every populated reference.</summary>
    /// <remarks>Only the historical offline installation and initial expansion used caller rights.
    /// Recognize that state only before owner preparation and without any outbox row policy.</remarks>
    private static Task VerifyAnchorRoutineAsync(PostgreSqlMigrationContext context, bool allowExpansion,
        bool allowLegacyInvoker, CancellationToken token)
    {
        string Body(string resource) => ReadSql(resource, context.Schema).Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split("$guard_finite_source_anchor$", StringSplitOptions.None)[1];

        string current = Body(AnchorLookupScript);
        return RequireAsync(context, """
            SELECT EXISTS (
                SELECT 1 FROM pg_proc AS routine
                JOIN pg_language AS language ON language.oid=routine.prolang
                JOIN pg_class AS relation ON relation.oid=to_regclass(@outbox)
                WHERE routine.oid=to_regprocedure(@guard) AND routine.proowner=relation.relowner
                    AND NOT relation.relforcerowsecurity
                    AND ((routine.prosecdef AND routine.proconfig=ARRAY['search_path=pg_catalog, pg_temp'])
                        OR (@legacy AND NOT routine.prosecdef AND routine.proconfig IS NULL
                            AND NOT relation.relrowsecurity AND to_regclass(@activation) IS NULL))
                    AND language.lanname='plpgsql' AND routine.prokind='f' AND routine.provolatile='v'
                    AND routine.prorettype='trigger'::regtype AND NOT routine.proretset
                    AND NOT routine.proisstrict AND NOT routine.proleakproof AND routine.proparallel='u'
                    AND replace(routine.prosrc,E'\r\n',E'\n') IN (@guard_body,@accepted_body))
            """, "Messaging finite-source anchor guard does not match the packaged contract.", token,
            ("outbox", Relation(context.Schema, "outbox")),
            ("guard", Relation(context.Schema, "guard_finite_source_anchor") + "()"),
            ("legacy", allowLegacyInvoker), ("activation", Relation(context.Schema, "delivery_expiry_activation")),
            ("guard_body", current), ("accepted_body", allowExpansion ? Body(ExpandScript) : current));
    }

    private static Task VerifyOwnerPolicyAsync(PostgreSqlMigrationContext context, string relation, string finite, CancellationToken token)
        => RequireAsync(context, """
            SELECT (SELECT relrowsecurity FROM pg_class WHERE oid=to_regclass(@relation))
                AND EXISTS (SELECT 1 FROM pg_policy AS policy
                    WHERE policy.polrelid=to_regclass(@relation) AND policy.polname='delivery_expiry_owner_access'
                        AND NOT policy.polpermissive AND policy.polcmd='*' AND policy.polroles=ARRAY[0::oid]
                        AND policy.polwithcheck IS NULL AND pg_get_expr(policy.polqual,policy.polrelid)=
                            quote_ident(@schema) || '.permits_expiry_owner(application, environment, ' || @finite || ')')
                AND EXISTS (SELECT 1 FROM pg_policy WHERE polrelid=to_regclass(@relation)
                    AND polname='delivery_expiry_base_access' AND polpermissive AND polcmd='*' AND polroles=ARRAY[0::oid]
                    AND pg_get_expr(polqual,polrelid)='true' AND polwithcheck IS NULL)
            """, $"Messaging owner policy on {relation} is missing, disabled, or incompatible.", token,
            ("relation", Relation(context.Schema, relation)), ("schema", context.Schema), ("finite", finite));

    private static Task GrantRuntimeAsync(PostgreSqlMigrationContext context, string runtimeRole, CancellationToken token)
    {
        string role = "\"" + runtimeRole.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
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
        string gate = Relation(context.Schema, "delivery_expiry_activation");
        await using DbCommand existing = context.Command($"""
            SELECT runtime_role=(SELECT oid FROM pg_roles WHERE rolname=@role) FROM {gate}
            WHERE application=@application AND environment=@environment
            """, ("application", activation.Application), ("environment", activation.Environment), ("role", activation.RuntimeRole));
        object? binding = await existing.ExecuteScalarAsync(token).ConfigureAwait(false);
        if (binding is false)
        {
            throw new PostgreSqlMigrationException("Messaging expiry for this owner is already bound to another runtime login.");
        }

        if (activation.RetiredRoles.Count == 0)
        {
            await PostgreSqlMigrationRoleFence.RequireCompatibleAsync(context, activation.RuntimeRole, token).ConfigureAwait(false);
        }
        else if (binding is true)
        {
            await PostgreSqlMigrationRoleFence.RequireRetiredOrRemovedAsync(context, activation.RuntimeRole, activation.RetiredRoles, token)
                .ConfigureAwait(false);
        }
        else
        {
            await PostgreSqlMigrationRoleFence.RequireRetiredAsync(context, activation.RuntimeRole, activation.RetiredRoles, token).ConfigureAwait(false);
        }
        await VerifyRoleAccessAsync(context, activation.RuntimeRole, token).ConfigureAwait(false);
        if (binding is true)
        {
            return;
        }

        // The writer holds the shared counterpart through transaction completion. Read the witness in
        // a separate ReadCommitted statement after ownership is known, including any earlier commit.
        await using (DbCommand ownership = context.Command($"""
            SELECT pg_advisory_xact_lock({Relation(context.Schema, "expiry_owner_lock_key")}(@application,@environment))
            """, ("application", activation.Application), ("environment", activation.Environment)))
        {
            await ownership.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }
        if (activation.RetiredRoles.Count == 0)
        {
            await RequireAsync(context, $"""
                SELECT NOT EXISTS (SELECT 1 FROM {Relation(context.Schema, "storage_budget")}
                    WHERE application=@application AND environment=@environment)
                """, "This Messaging owner has an existing footprint. Declare and retire its old logins before activation.", token,
                ("application", activation.Application), ("environment", activation.Environment)).ConfigureAwait(false);
        }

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

    // Publishers and retention owners can already hold different members of this set. A contended
    // NOWAIT acquisition rolls back its entire PL/pgSQL subtransaction before yielding to a writer.
    // Success transfers the locks to the existing step transaction. No DDL or history is retried.
    private static Task ApplyRelationChangesAsync(PostgreSqlMigrationContext context, string script, CancellationToken token)
    {
        if (context.Transaction is null)
        {
            throw new InvalidOperationException("Online Messaging DDL requires the migration step transaction.");
        }

        string locks = script switch
        {
            ExpandScript => """
                LOCK TABLE __CIS_MESSAGING_SCHEMA__.storage_budget, __CIS_MESSAGING_SCHEMA__.outbox
                    IN ACCESS EXCLUSIVE MODE NOWAIT;
                LOCK TABLE __CIS_MESSAGING_SCHEMA__.processing, __CIS_MESSAGING_SCHEMA__.rejections
                    IN SHARE ROW EXCLUSIVE MODE NOWAIT;
                """,
            RetentionGateScript => """
                LOCK TABLE __CIS_MESSAGING_SCHEMA__.processing, __CIS_MESSAGING_SCHEMA__.rejections,
                    __CIS_MESSAGING_SCHEMA__.storage_budget IN ACCESS EXCLUSIVE MODE NOWAIT;
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(script))
        };

        // Preserve the installed step checksums. Only admission to the original script changes.
        string admission = $"""
            DO $cis_acquire$
            DECLARE
                deadline timestamptz := clock_timestamp() + current_setting('lock_timeout')::interval;
                remaining double precision;
            BEGIN
                LOOP
                    BEGIN
                        {locks}
                        EXIT;
                    EXCEPTION WHEN lock_not_available THEN
                        remaining := extract(epoch FROM deadline - clock_timestamp());
                        IF remaining > 0 THEN
                            PERFORM pg_sleep(least(0.005, remaining));
                        END IF;
                        IF clock_timestamp() >= deadline THEN
                            RAISE;
                        END IF;
                    END;
                END LOOP;
            END
            $cis_acquire$;
            """;
        string sql = InSchema(admission, context.Schema) + "\n" + ReadSql(script, context.Schema);
        return ExecuteMigrationAsync(context, sql, token);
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
                    AND relation.relname=required.table_name AND relation.relkind='r' AND relation.relpersistence='p'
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
