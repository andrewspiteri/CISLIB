-- CIS.Operations PostgreSQL lifecycle migration. Drain all v1 journal users before running.
-- __CIS_OPERATIONS_SCHEMA__ is a validated and quoted identifier substituted by Core.
-- A single atomic statement, with no session mutation or transaction control.
DO $cis_operations_lifecycle$
BEGIN
    LOCK TABLE __CIS_OPERATIONS_SCHEMA__.schema_version IN ACCESS EXCLUSIVE MODE;
    IF (SELECT version FROM __CIS_OPERATIONS_SCHEMA__.schema_version WHERE singleton) IS DISTINCT FROM 1 THEN
        RAISE EXCEPTION 'CIS.Operations lifecycle migration requires installed schema version 1';
    END IF;

    LOCK TABLE __CIS_OPERATIONS_SCHEMA__.operation_journal IN ACCESS EXCLUSIVE MODE;
    ALTER TABLE __CIS_OPERATIONS_SCHEMA__.operation_journal
        ADD COLUMN incarnation_id uuid NOT NULL DEFAULT gen_random_uuid(),
        ADD COLUMN membership_count smallint NOT NULL DEFAULT 0 CHECK (membership_count BETWEEN 0 AND 16),
        ADD COLUMN authority_database text COLLATE "C" NULL CHECK (octet_length(authority_database) BETWEEN 1 AND 256),
        ADD COLUMN resource_type text COLLATE "C" NULL CHECK (octet_length(resource_type) BETWEEN 1 AND 4096),
        ADD COLUMN resource_identifier text COLLATE "C" NULL CHECK (octet_length(resource_identifier) BETWEEN 1 AND 4096),
        ADD COLUMN base_retention_format integer NULL CHECK (base_retention_format > 0),
        ADD COLUMN base_policy_id text COLLATE "C" NULL CHECK (base_policy_id ~ '^[A-Za-z0-9][A-Za-z0-9_.:/-]{0,127}$'),
        ADD COLUMN base_policy_version integer NULL CHECK (base_policy_version > 0),
        ADD COLUMN base_result_microseconds bigint NULL CHECK (base_result_microseconds > 0),
        ADD COLUMN base_duplicate_microseconds bigint NULL CHECK (base_duplicate_microseconds > 0),
        ADD CONSTRAINT operation_journal_incarnation_nonempty
            CHECK (incarnation_id <> '00000000-0000-0000-0000-000000000000'),
        ADD CONSTRAINT operation_journal_incarnation_unique UNIQUE (incarnation_id),
        ADD CONSTRAINT operation_journal_resource_shape CHECK
        (
            (authority_database IS NULL AND resource_type IS NULL AND resource_identifier IS NULL AND membership_count = 0)
            OR (authority_database IS NOT NULL AND resource_type IS NOT NULL AND resource_identifier IS NOT NULL)
        ),
        ADD CONSTRAINT operation_journal_base_policy_shape CHECK
        (
            (base_policy_id IS NULL) = (base_policy_version IS NULL)
            AND (base_retention_format IS NOT NULL OR
                (base_policy_id IS NULL AND base_result_microseconds IS NULL AND base_duplicate_microseconds IS NULL))
            AND (base_duplicate_microseconds IS NULL OR
                (base_result_microseconds IS NOT NULL AND base_duplicate_microseconds >= base_result_microseconds))
        );

    CREATE TABLE __CIS_OPERATIONS_SCHEMA__.operation_protection
    (
        protection_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
        application text COLLATE "C" NOT NULL CHECK (char_length(application) BETWEEN 1 AND 255 AND octet_length(application) <= 1020),
        environment text COLLATE "C" NOT NULL CHECK (char_length(environment) BETWEEN 1 AND 255 AND octet_length(environment) <= 1020),
        scope text COLLATE "C" NOT NULL CHECK (octet_length(scope) BETWEEN 1 AND 256),
        protection_kind text COLLATE "C" NOT NULL CHECK (protection_kind ~ '^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$'),
        lifecycle_id text COLLATE "C" NOT NULL CHECK (lifecycle_id ~ '^[!-~]{1,128}$'),
        generation_id uuid NOT NULL CHECK (generation_id <> '00000000-0000-0000-0000-000000000000'),
        authority_database text COLLATE "C" NOT NULL CHECK (octet_length(authority_database) BETWEEN 1 AND 256),
        resource_type text COLLATE "C" NOT NULL CHECK (octet_length(resource_type) BETWEEN 1 AND 4096),
        resource_identifier text COLLATE "C" NOT NULL CHECK (octet_length(resource_identifier) BETWEEN 1 AND 4096),
        allowed_operation_names text[] NOT NULL CHECK
            (array_ndims(allowed_operation_names) = 1 AND cardinality(allowed_operation_names) BETWEEN 1 AND 16
                AND array_position(allowed_operation_names, NULL) IS NULL),
        policy_id text COLLATE "C" NOT NULL CHECK (policy_id ~ '^[A-Za-z0-9][A-Za-z0-9_.:/-]{0,127}$'),
        policy_version integer NOT NULL CHECK (policy_version > 0),
        retention_format integer NOT NULL CHECK (retention_format > 0),
        result_tail_microseconds bigint NOT NULL CHECK (result_tail_microseconds > 0),
        duplicate_tail_microseconds bigint NOT NULL CHECK (duplicate_tail_microseconds >= result_tail_microseconds),
        closed_recorded_at timestamptz NULL CHECK (isfinite(closed_recorded_at)),
        release_observed_at timestamptz NULL CHECK (isfinite(release_observed_at)),
        CHECK (release_observed_at IS NULL OR closed_recorded_at IS NOT NULL),
        UNIQUE (application, environment, scope, protection_kind, lifecycle_id),
        UNIQUE (protection_id, generation_id)
    );

    CREATE FUNCTION __CIS_OPERATIONS_SCHEMA__.guard_operation_protection() RETURNS trigger
    LANGUAGE plpgsql AS $cis_operations_guard$
    BEGIN
        IF TG_OP = 'DELETE' THEN
            RAISE EXCEPTION 'CIS.Operations protection headers are permanent identity fences'
                USING ERRCODE = 'check_violation';
        END IF;
        IF (pg_catalog.to_jsonb(NEW) - 'closed_recorded_at' - 'release_observed_at')
                IS DISTINCT FROM (pg_catalog.to_jsonb(OLD) - 'closed_recorded_at' - 'release_observed_at')
            OR (OLD.closed_recorded_at IS NOT NULL AND NEW.closed_recorded_at IS DISTINCT FROM OLD.closed_recorded_at)
            OR (OLD.release_observed_at IS NOT NULL AND NEW.release_observed_at IS DISTINCT FROM OLD.release_observed_at) THEN
            RAISE EXCEPTION 'CIS.Operations protection identity, policy and committed clocks are immutable'
                USING ERRCODE = 'check_violation';
        END IF;
        RETURN NEW;
    END;
    $cis_operations_guard$;

    CREATE TRIGGER operation_protection_terminal_guard
        BEFORE UPDATE OR DELETE ON __CIS_OPERATIONS_SCHEMA__.operation_protection
        FOR EACH ROW EXECUTE FUNCTION __CIS_OPERATIONS_SCHEMA__.guard_operation_protection();

    CREATE TABLE __CIS_OPERATIONS_SCHEMA__.operation_protection_membership
    (
        incarnation_id uuid NOT NULL REFERENCES __CIS_OPERATIONS_SCHEMA__.operation_journal (incarnation_id) ON DELETE CASCADE,
        protection_id uuid NOT NULL,
        generation_id uuid NOT NULL,
        attached_at timestamptz NOT NULL CHECK (isfinite(attached_at)),
        PRIMARY KEY (incarnation_id, protection_id),
        FOREIGN KEY (protection_id, generation_id)
            REFERENCES __CIS_OPERATIONS_SCHEMA__.operation_protection (protection_id, generation_id) ON DELETE RESTRICT
    );

    CREATE INDEX operation_protection_member_page
        ON __CIS_OPERATIONS_SCHEMA__.operation_protection_membership (protection_id, generation_id, incarnation_id);
    CREATE INDEX operation_protection_pending_page
        ON __CIS_OPERATIONS_SCHEMA__.operation_protection (application, environment, scope, protection_kind, lifecycle_id)
        WHERE closed_recorded_at IS NOT NULL AND release_observed_at IS NULL;
    CREATE INDEX operation_journal_result_deadline
        ON __CIS_OPERATIONS_SCHEMA__.operation_journal (application, environment, scope, operation_name, result_expires_at, idempotency_key)
        WHERE finalized AND result_expires_at IS NOT NULL;
    CREATE INDEX operation_journal_duplicate_deadline
        ON __CIS_OPERATIONS_SCHEMA__.operation_journal (application, environment, scope, operation_name, protection_expires_at, idempotency_key)
        WHERE finalized AND protection_expires_at IS NOT NULL;

    UPDATE __CIS_OPERATIONS_SCHEMA__.schema_version SET version = 2 WHERE singleton;
END;
$cis_operations_lifecycle$;
