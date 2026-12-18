using CIS.Persistence.PostgreSql;

namespace CIS.Messaging.PostgreSql;

public static partial class PostgreSqlMessagingSchema
{
    private const string BaseDefaults = """
        ('storage_budget','retained_bytes','0'),
        ('processing','generation','0'), ('processing','state','0'), ('processing','version','1'),
        ('processing','claim_xid','pg_current_xact_id()'),
        ('processing','created_at','clock_timestamp()'), ('processing','updated_at','clock_timestamp()'),
        ('outbox','staged_xid','pg_current_xact_id()'), ('outbox','generation','0'), ('outbox','state','0'),
        ('outbox','eligible_at','clock_timestamp()'), ('outbox','reply_expired','false'),
        ('outbox','created_at','clock_timestamp()'), ('outbox','updated_at','clock_timestamp()'),
        ('outbox','attempts','0'), ('outbox','reservation_version','0'),
        ('rejections','created_xid','pg_current_xact_id()'), ('rejections','created_at','clock_timestamp()')
        """;

    private const string ExpiryDefaults = """
        ('outbox','expiry_admission_sequence','0'), ('outbox','expiry_confirmation_observed','false'),
        ('outbox','expiry_uncertainty_observed','false')
        """;

    private static async Task VerifyBaseAsync(PostgreSqlMigrationContext context, CancellationToken token)
    {
        await VerifyColumnsAsync(context, BaseColumns, "Messaging base tables do not match the installed contract.", token).ConfigureAwait(false);
        int version = await ReadLegacyVersionAsync(context, token).ConfigureAwait(false);

        await VerifyDefaultsAsync(context, BaseDefaults, token).ConfigureAwait(false);
        await VerifyBaseKeysAsync(context, token).ConfigureAwait(false);
        await VerifyBaseIndexesAsync(context, token).ConfigureAwait(false);
        if (version == DeliveryExpiryVersion)
        {
            await VerifyExpiryAsync(context, validated: true, token).ConfigureAwait(false);
        }
        await VerifyRecordedOwnerBoundaryAsync(context, token).ConfigureAwait(false);
    }

    private static Task VerifyBaseKeysAsync(PostgreSqlMigrationContext context, CancellationToken token)
        => RequireAsync(context, """
            WITH keys AS
            (
                SELECT member_relation.relname::text AS relation, constraint_row.contype::text AS kind,
                    ARRAY(SELECT attribute.attname::text
                        FROM unnest(constraint_row.conkey) WITH ORDINALITY AS ordered_key(number, ordinal)
                        JOIN pg_attribute AS attribute ON attribute.attrelid=constraint_row.conrelid AND attribute.attnum=ordered_key.number
                        ORDER BY ordered_key.ordinal) AS columns,
                    referenced.relname::text AS referenced_relation, referenced.relnamespace AS referenced_namespace,
                    ARRAY(SELECT attribute.attname::text
                        FROM unnest(constraint_row.confkey) WITH ORDINALITY AS ordered_key(number, ordinal)
                        JOIN pg_attribute AS attribute ON attribute.attrelid=constraint_row.confrelid AND attribute.attnum=ordered_key.number
                        ORDER BY ordered_key.ordinal) AS referenced_columns,
                    constraint_row.confdeltype::text AS delete_action
                FROM pg_constraint AS constraint_row
                JOIN pg_class AS member_relation ON member_relation.oid=constraint_row.conrelid
                LEFT JOIN pg_class AS referenced ON referenced.oid=constraint_row.confrelid
                LEFT JOIN pg_index AS backing ON backing.indexrelid=constraint_row.conindid
                WHERE member_relation.relnamespace=to_regnamespace(quote_ident(@schema))
                    AND constraint_row.conenforced AND constraint_row.convalidated AND NOT constraint_row.condeferrable
                    AND backing.indisunique AND backing.indisvalid AND backing.indisready AND backing.indislive
                    AND (constraint_row.contype IN ('p','u') OR (constraint_row.contype='f'
                        AND constraint_row.confupdtype='a' AND constraint_row.confmatchtype='s' AND constraint_row.confdelsetcols IS NULL))
            ), required_keys(relation, kind, columns) AS
            (
                VALUES ('schema_version','p',ARRAY['singleton']), ('storage_budget','p',ARRAY['application','environment']),
                    ('processing','p',ARRAY['application','environment','subscription','message_id']),
                    ('processing','u',ARRAY['record_id']), ('outbox','p',ARRAY['record_id']), ('rejections','p',ARRAY['record_id'])
            ), required_references(relation, columns, referenced_relation, referenced_columns, delete_action) AS
            (
                VALUES ('outbox',ARRAY['processing_application','processing_environment','subscription','original_message_id'],
                        'processing',ARRAY['application','environment','subscription','message_id'],'n'),
                    ('outbox',ARRAY['rejection_id'],'rejections',ARRAY['record_id'],'n'),
                    ('processing',ARRAY['handoff_id'],'outbox',ARRAY['record_id'],'a'),
                    ('processing',ARRAY['reply_id'],'outbox',ARRAY['record_id'],'a'),
                    ('rejections',ARRAY['handoff_id'],'outbox',ARRAY['record_id'],'a'),
                    ('rejections',ARRAY['reply_id'],'outbox',ARRAY['record_id'],'a')
            )
            SELECT NOT EXISTS (SELECT relation,kind,columns FROM required_keys EXCEPT SELECT relation,kind,columns FROM keys)
                AND NOT EXISTS (SELECT * FROM required_references EXCEPT
                    SELECT relation,columns,referenced_relation,referenced_columns,delete_action FROM keys
                    WHERE kind='f' AND referenced_namespace=to_regnamespace(quote_ident(@schema)))
                AND NOT EXISTS (
                    SELECT 1 FROM pg_attribute AS column_info
                    JOIN pg_class AS relation ON relation.oid=column_info.attrelid
                    WHERE relation.relnamespace=to_regnamespace(quote_ident(@schema)) AND NOT column_info.attisdropped
                        AND ((relation.relname IN ('storage_budget','processing','outbox','rejections') AND column_info.attname IN ('application','environment'))
                            OR (relation.relname IN ('processing','outbox','rejections') AND column_info.attname='subscription')
                            OR (relation.relname='outbox' AND column_info.attname IN ('route_alias','target_subscription',
                                'reply_application','reply_environment','processing_application','processing_environment')))
                        AND column_info.attcollation IS DISTINCT FROM 'pg_catalog."C"'::regcollation)
            """, "Messaging base keys, foreign-key actions, or ownership collations do not match the supported contract.", token,
            ("schema", context.Schema));

    private static async Task VerifyBaseIndexesAsync(PostgreSqlMigrationContext context, CancellationToken token)
    {
        (string Name, string Columns, string Predicate, bool Unique)[] expected =
        [
            ("outbox_handoff_identity", "processing_application, processing_environment, subscription, original_message_id, purpose, generation, ordinal",
                "(processing_application IS NOT NULL)", true),
            ("outbox_admission", "application, environment, eligible_at, record_id", "(state = ANY (ARRAY[0, 1]))", false),
            ("outbox_backlog", "application, environment, created_at, record_id", "((state <> 2) AND (NOT reply_expired))", false),
            ("outbox_rejection_reply", "rejection_id", "(rejection_id IS NOT NULL)", true)
        ];
        foreach ((string name, string columns, string predicate, bool unique) in expected)
        {
            string definition = $"CREATE {(unique ? "UNIQUE " : string.Empty)}INDEX {name} ON __CIS_MESSAGING_SCHEMA__.outbox USING btree ({columns}) WHERE {predicate}";
            string qualified = await IndexDefinitionAsync(context, definition, token).ConfigureAwait(false);
            await PostgreSqlMigrationIndex.VerifyAsync(context, name, qualified, token).ConfigureAwait(false);
        }
    }

    private static Task VerifyDefaultsAsync(PostgreSqlMigrationContext context, string defaults, CancellationToken token)
        => RequireAsync(context, $"""
            SELECT NOT EXISTS (
                SELECT 1 FROM (VALUES {defaults}) AS required(table_name,column_name,expected)
                JOIN pg_class AS relation ON relation.relnamespace=to_regnamespace(quote_ident(@schema)) AND relation.relname=required.table_name
                JOIN pg_attribute AS column_info ON column_info.attrelid=relation.oid AND column_info.attname=required.column_name AND NOT column_info.attisdropped
                LEFT JOIN pg_attrdef AS definition ON definition.adrelid=relation.oid AND definition.adnum=column_info.attnum
                WHERE pg_get_expr(definition.adbin,definition.adrelid) IS DISTINCT FROM required.expected
                    AND NOT coalesce(required.expected IN ('0','1') AND pg_get_expr(definition.adbin,definition.adrelid) IN
                        (format('%L::%s',required.expected,format_type(column_info.atttypid,NULL)),
                         format('%s::%s',required.expected,format_type(column_info.atttypid,NULL))), false)
            )
            """, "Messaging required column defaults do not match the supported contract.", token, ("schema", context.Schema));
}
