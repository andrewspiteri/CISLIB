-- Coordinate the first storage witness with owner activation, without fencing unrelated owners.
CREATE FUNCTION __CIS_MESSAGING_SCHEMA__.expiry_owner_lock_key(owner_application text, owner_environment text)
RETURNS bigint LANGUAGE sql IMMUTABLE SET search_path = pg_catalog, pg_temp AS $owner_lock_key$
    SELECT hashtextextended(jsonb_build_array('cis.messaging.expiry.activation', '__CIS_MESSAGING_SCHEMA__', owner_application, owner_environment)::text, 0)
$owner_lock_key$;

CREATE FUNCTION __CIS_MESSAGING_SCHEMA__.guard_expiry_owner_first_write()
RETURNS trigger LANGUAGE plpgsql VOLATILE SET search_path = pg_catalog, pg_temp AS $owner_first_write$
BEGIN
    PERFORM pg_advisory_xact_lock_shared(__CIS_MESSAGING_SCHEMA__.expiry_owner_lock_key(NEW.application, NEW.environment));
    IF __CIS_MESSAGING_SCHEMA__.permits_expiry_owner(NEW.application, NEW.environment, false) IS NOT TRUE THEN
        RAISE EXCEPTION 'This PostgreSQL participant cannot write the activated Messaging owner' USING ERRCODE = '42501';
    END IF;
    RETURN NEW;
END
$owner_first_write$;

CREATE TRIGGER expiry_owner_first_write BEFORE INSERT ON __CIS_MESSAGING_SCHEMA__.storage_budget
    FOR EACH ROW EXECUTE FUNCTION __CIS_MESSAGING_SCHEMA__.guard_expiry_owner_first_write();
GRANT EXECUTE ON FUNCTION __CIS_MESSAGING_SCHEMA__.expiry_owner_lock_key(text,text) TO PUBLIC;
