-- Replace the installed function in place, retaining its trigger bindings, owner
-- and the policy-independent lookup established by the owner gate.
CREATE OR REPLACE FUNCTION __CIS_MESSAGING_SCHEMA__.guard_finite_source_anchor() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path TO pg_catalog, pg_temp AS $guard_finite_source_anchor$
BEGIN
    -- A receipt without a handoff or reply cannot reference a finite source.
    IF NEW.handoff_id IS NULL AND NEW.reply_id IS NULL THEN
        RETURN NEW;
    END IF;

    IF EXISTS
    (
        SELECT 1 FROM __CIS_MESSAGING_SCHEMA__.outbox AS outgoing
        WHERE outgoing.record_id IN (NEW.handoff_id,NEW.reply_id) AND outgoing.expiry_policy_id IS NOT NULL
    ) THEN
        RAISE EXCEPTION 'CIS.Messaging finite source events cannot anchor receiver obligations';
    END IF;
    RETURN NEW;
END
$guard_finite_source_anchor$;
