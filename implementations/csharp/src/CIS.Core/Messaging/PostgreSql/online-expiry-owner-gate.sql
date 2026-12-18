-- This policy protects the stored application/environment, regardless of publisher route or alias.
CREATE TABLE __CIS_MESSAGING_SCHEMA__.delivery_expiry_activation
(
    application text COLLATE "C" NOT NULL,
    environment text COLLATE "C" NOT NULL,
    runtime_role oid NOT NULL,
    PRIMARY KEY (application, environment)
);
ALTER TABLE __CIS_MESSAGING_SCHEMA__.delivery_expiry_activation ENABLE ROW LEVEL SECURITY;

CREATE FUNCTION __CIS_MESSAGING_SCHEMA__.expiry_owner_matches_role(owner_application text, owner_environment text, expected_role text)
RETURNS boolean LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $owner_role$
    SELECT EXISTS (
        SELECT 1 FROM __CIS_MESSAGING_SCHEMA__.delivery_expiry_activation
        WHERE application = owner_application AND environment = owner_environment
            AND runtime_role = (SELECT oid FROM pg_roles WHERE rolname = expected_role)
    )
$owner_role$;

CREATE FUNCTION __CIS_MESSAGING_SCHEMA__.permits_expiry_owner(owner_application text, owner_environment text, finite boolean)
RETURNS boolean LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $owner_access$
    SELECT CASE WHEN activation.runtime_role IS NULL THEN
        NOT finite OR (
            (SELECT version FROM __CIS_MESSAGING_SCHEMA__.schema_version WHERE singleton) = 3
            AND current_setting('cis.messaging_ordinary_only', true) IS DISTINCT FROM 'yes'
        )
        ELSE activation.runtime_role = (SELECT oid FROM pg_roles WHERE rolname = session_user)
            AND pg_current_xact_id_if_assigned()::text = current_setting('cis.messaging_expiry_xid', true)
        END
    FROM (VALUES (true)) AS witness(singleton)
    LEFT JOIN __CIS_MESSAGING_SCHEMA__.delivery_expiry_activation AS activation
        ON activation.application = owner_application AND activation.environment = owner_environment
$owner_access$;

-- Keep anchor validation independent of the invoker's row visibility. PostgreSQL's native
-- foreign-key check can see the target even when an outbox policy hides it from the caller.
ALTER FUNCTION __CIS_MESSAGING_SCHEMA__.guard_finite_source_anchor() SECURITY DEFINER;
ALTER FUNCTION __CIS_MESSAGING_SCHEMA__.guard_finite_source_anchor() SET search_path TO pg_catalog, pg_temp;

ALTER TABLE __CIS_MESSAGING_SCHEMA__.outbox ENABLE ROW LEVEL SECURITY;
CREATE POLICY delivery_expiry_base_access ON __CIS_MESSAGING_SCHEMA__.outbox USING (true);
CREATE POLICY delivery_expiry_owner_access ON __CIS_MESSAGING_SCHEMA__.outbox
    AS RESTRICTIVE USING (__CIS_MESSAGING_SCHEMA__.permits_expiry_owner(application, environment, expiry_policy_id IS NOT NULL));

-- Runtime roles need only EXECUTE on these read-only policy functions.
GRANT EXECUTE ON FUNCTION __CIS_MESSAGING_SCHEMA__.expiry_owner_matches_role(text,text,text) TO PUBLIC;
GRANT EXECUTE ON FUNCTION __CIS_MESSAGING_SCHEMA__.permits_expiry_owner(text,text,boolean) TO PUBLIC;
