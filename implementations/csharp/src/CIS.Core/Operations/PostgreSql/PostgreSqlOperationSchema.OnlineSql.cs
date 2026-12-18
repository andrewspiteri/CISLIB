namespace CIS.Operations.PostgreSql;

public static partial class PostgreSqlOperationSchema
{
    private const string ExpandSql = """
        ALTER TABLE __CIS_OPERATIONS_SCHEMA__.operation_journal
            ADD COLUMN incarnation_id uuid,
            ADD COLUMN membership_count smallint NOT NULL DEFAULT 0,
            ADD COLUMN authority_database text COLLATE "C",
            ADD COLUMN resource_type text COLLATE "C",
            ADD COLUMN resource_identifier text COLLATE "C",
            ADD COLUMN base_retention_format integer,
            ADD COLUMN base_policy_id text COLLATE "C",
            ADD COLUMN base_policy_version integer,
            ADD COLUMN base_result_microseconds bigint,
            ADD COLUMN base_duplicate_microseconds bigint;
        ALTER TABLE __CIS_OPERATIONS_SCHEMA__.operation_journal
            ALTER COLUMN incarnation_id SET DEFAULT gen_random_uuid(),
            ADD CONSTRAINT operation_journal_membership_count_check CHECK (membership_count BETWEEN 0 AND 16) NOT VALID,
            ADD CONSTRAINT operation_journal_authority_database_check CHECK (octet_length(authority_database) BETWEEN 1 AND 256) NOT VALID,
            ADD CONSTRAINT operation_journal_resource_type_check CHECK (octet_length(resource_type) BETWEEN 1 AND 4096) NOT VALID,
            ADD CONSTRAINT operation_journal_resource_identifier_check
                CHECK (octet_length(resource_identifier) BETWEEN 1 AND 4096) NOT VALID,
            ADD CONSTRAINT operation_journal_base_retention_format_check CHECK (base_retention_format > 0) NOT VALID,
            ADD CONSTRAINT operation_journal_base_policy_id_check
                CHECK (base_policy_id ~ '^[A-Za-z0-9][A-Za-z0-9_.:/-]{0,127}$') NOT VALID,
            ADD CONSTRAINT operation_journal_base_policy_version_check CHECK (base_policy_version > 0) NOT VALID,
            ADD CONSTRAINT operation_journal_base_result_microseconds_check CHECK (base_result_microseconds > 0) NOT VALID,
            ADD CONSTRAINT operation_journal_base_duplicate_microseconds_check CHECK (base_duplicate_microseconds > 0) NOT VALID,
            ADD CONSTRAINT operation_journal_incarnation_nonempty
                CHECK (incarnation_id <> '00000000-0000-0000-0000-000000000000') NOT VALID,
            ADD CONSTRAINT operation_journal_resource_shape CHECK (
                (authority_database IS NULL AND resource_type IS NULL AND resource_identifier IS NULL AND membership_count = 0)
                OR (authority_database IS NOT NULL AND resource_type IS NOT NULL AND resource_identifier IS NOT NULL)
            ) NOT VALID,
            ADD CONSTRAINT operation_journal_base_policy_shape CHECK (
                (base_policy_id IS NULL) = (base_policy_version IS NULL)
                AND (base_retention_format IS NOT NULL OR
                    (base_policy_id IS NULL AND base_result_microseconds IS NULL AND base_duplicate_microseconds IS NULL))
                AND (base_duplicate_microseconds IS NULL OR
                    (base_result_microseconds IS NOT NULL AND base_duplicate_microseconds >= base_result_microseconds))
            ) NOT VALID
        """;

    private const string ValidateChecksSql = """
        ALTER TABLE __CIS_OPERATIONS_SCHEMA__.operation_journal
            VALIDATE CONSTRAINT operation_journal_membership_count_check,
            VALIDATE CONSTRAINT operation_journal_authority_database_check,
            VALIDATE CONSTRAINT operation_journal_resource_type_check,
            VALIDATE CONSTRAINT operation_journal_resource_identifier_check,
            VALIDATE CONSTRAINT operation_journal_base_retention_format_check,
            VALIDATE CONSTRAINT operation_journal_base_policy_id_check,
            VALIDATE CONSTRAINT operation_journal_base_policy_version_check,
            VALIDATE CONSTRAINT operation_journal_base_result_microseconds_check,
            VALIDATE CONSTRAINT operation_journal_base_duplicate_microseconds_check,
            VALIDATE CONSTRAINT operation_journal_incarnation_nonempty,
            VALIDATE CONSTRAINT operation_journal_resource_shape,
            VALIDATE CONSTRAINT operation_journal_base_policy_shape
        """;

    private const string BackfillSql = """
        WITH selected AS MATERIALIZED (
            SELECT ctid FROM __CIS_OPERATIONS_SCHEMA__.operation_journal
            WHERE application = @application AND environment = @environment AND scope = @scope AND incarnation_id IS NULL
            ORDER BY operation_name, idempotency_key
            LIMIT @batch FOR UPDATE
        )
        UPDATE __CIS_OPERATIONS_SCHEMA__.operation_journal AS journal
        SET incarnation_id = gen_random_uuid()
        FROM selected
        WHERE journal.ctid = selected.ctid AND journal.incarnation_id IS NULL
        """;

    private const string ScopeFenceSql = """
        CREATE TABLE __CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope (
            application text COLLATE "C" NOT NULL,
            environment text COLLATE "C" NOT NULL,
            scope text COLLATE "C" NOT NULL,
            compatible_login name NOT NULL,
            PRIMARY KEY (application, environment, scope)
        );

        CREATE FUNCTION __CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope_permission(text, text, text)
        RETURNS boolean
        LANGUAGE sql STABLE SECURITY DEFINER
        SET search_path = pg_catalog, pg_temp
        AS $scope_permission$
            SELECT compatible_login = SESSION_USER
            FROM __CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope
            WHERE application = $1 COLLATE "C" AND environment = $2 COLLATE "C" AND scope = $3 COLLATE "C"
        $scope_permission$;
        GRANT EXECUTE ON FUNCTION __CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope_permission(text, text, text) TO PUBLIC;

        CREATE FUNCTION __CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope_active()
        RETURNS boolean
        LANGUAGE sql STABLE SECURITY DEFINER
        SET search_path = pg_catalog, pg_temp
        AS $scope_active$
            SELECT EXISTS (SELECT 1 FROM __CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope WHERE compatible_login = SESSION_USER)
        $scope_active$;
        GRANT EXECUTE ON FUNCTION __CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope_active() TO PUBLIC;

        CREATE FUNCTION __CIS_OPERATIONS_SCHEMA__.can_use_operation_lifecycle_scope(text, text, text)
        RETURNS boolean
        LANGUAGE sql STABLE SECURITY DEFINER
        SET search_path = pg_catalog, pg_temp
        AS $scope_access$
            SELECT COALESCE((
                SELECT COALESCE(compatible_login = SESSION_USER
                    AND current_setting('cis.operations_lifecycle_xid', true) = pg_current_xact_id_if_assigned()::text
                    , false)
                FROM __CIS_OPERATIONS_SCHEMA__.operation_lifecycle_scope
                WHERE application = $1 COLLATE "C" AND environment = $2 COLLATE "C" AND scope = $3 COLLATE "C"
            ), true)
        $scope_access$;
        GRANT EXECUTE ON FUNCTION __CIS_OPERATIONS_SCHEMA__.can_use_operation_lifecycle_scope(text, text, text) TO PUBLIC;

        CREATE POLICY operation_lifecycle_owner ON __CIS_OPERATIONS_SCHEMA__.operation_journal
            USING (__CIS_OPERATIONS_SCHEMA__.can_use_operation_lifecycle_scope(application, environment, scope))
            WITH CHECK (__CIS_OPERATIONS_SCHEMA__.can_use_operation_lifecycle_scope(application, environment, scope));
        ALTER TABLE __CIS_OPERATIONS_SCHEMA__.operation_journal ENABLE ROW LEVEL SECURITY;

        CREATE FUNCTION __CIS_OPERATIONS_SCHEMA__.guard_operation_incarnation() RETURNS trigger
        LANGUAGE plpgsql
        SET search_path = pg_catalog, pg_temp
        AS $incarnation_guard$
        BEGIN
            IF TG_OP = 'INSERT' THEN
                NEW.incarnation_id := COALESCE(NEW.incarnation_id, gen_random_uuid());
            ELSIF OLD.incarnation_id IS NOT NULL AND NEW.incarnation_id IS DISTINCT FROM OLD.incarnation_id THEN
                RAISE EXCEPTION 'A retained operation incarnation is immutable' USING ERRCODE = 'check_violation';
            END IF;
            RETURN NEW;
        END;
        $incarnation_guard$;
        CREATE TRIGGER operation_incarnation_guard
            BEFORE INSERT OR UPDATE OF incarnation_id ON __CIS_OPERATIONS_SCHEMA__.operation_journal
            FOR EACH ROW EXECUTE FUNCTION __CIS_OPERATIONS_SCHEMA__.guard_operation_incarnation()
        """;
}
