-- CIS.Messaging PostgreSQL schema v3 adds opted-in finite source delivery expiry.
-- Drain all v2 owners and publishers before this deployment-owned participant runs.
-- __CIS_MESSAGING_SCHEMA__ is substituted with one validated quoted identifier.
DO $cis_messaging_expiry$
DECLARE
    old_payload_check text;
BEGIN
    LOCK TABLE __CIS_MESSAGING_SCHEMA__.schema_version IN ACCESS EXCLUSIVE MODE;
    IF (SELECT version FROM __CIS_MESSAGING_SCHEMA__.schema_version WHERE singleton) IS DISTINCT FROM 2 THEN
        RAISE EXCEPTION 'CIS.Messaging delivery expiry migration requires schema version 2';
    END IF;

    LOCK TABLE __CIS_MESSAGING_SCHEMA__.outbox IN ACCESS EXCLUSIVE MODE;

    ALTER TABLE __CIS_MESSAGING_SCHEMA__.storage_budget
        ADD COLUMN last_expiry_maintenance_at timestamptz NULL;

    SELECT constraint_row.conname INTO STRICT old_payload_check
    FROM pg_catalog.pg_constraint AS constraint_row
    JOIN LATERAL
    (
        SELECT array_agg(attribute.attnum) AS numbers
        FROM pg_catalog.pg_attribute AS attribute
        WHERE attribute.attrelid=constraint_row.conrelid AND attribute.attname IN ('state','reply_expired','envelope')
    ) AS columns ON constraint_row.conkey @> columns.numbers AND constraint_row.conkey <@ columns.numbers
    WHERE constraint_row.conrelid='__CIS_MESSAGING_SCHEMA__.outbox'::regclass AND constraint_row.contype='c';

    EXECUTE format('ALTER TABLE __CIS_MESSAGING_SCHEMA__.outbox DROP CONSTRAINT %I', old_payload_check);

    ALTER TABLE __CIS_MESSAGING_SCHEMA__.outbox
        DROP CONSTRAINT outbox_state_check,
        ADD COLUMN expiry_policy_id text COLLATE "C" NULL,
        ADD COLUMN expiry_policy_version integer NULL,
        ADD COLUMN expiry_policy_fingerprint bytea NULL,
        ADD COLUMN expiry_configuration_revision text COLLATE "C" NULL,
        ADD COLUMN expiry_store_alias text COLLATE "C" NULL,
        ADD COLUMN expiry_contract_name text COLLATE "C" NULL,
        ADD COLUMN expiry_contract_version integer NULL,
        ADD COLUMN expiry_window_micros bigint NULL,
        ADD COLUMN expiry_deadline timestamptz NULL,
        ADD COLUMN expiry_metadata_micros bigint NULL,
        ADD COLUMN expiry_metadata_deadline timestamptz NULL,
        ADD COLUMN expiry_recorded_at timestamptz NULL,
        ADD COLUMN expiry_payload_removed_at timestamptz NULL,
        ADD COLUMN expiry_admission_sequence bigint NOT NULL DEFAULT 0,
        ADD COLUMN expiry_admitted_owner uuid NULL,
        ADD COLUMN expiry_admitted_version bigint NULL,
        ADD COLUMN expiry_admitted_at timestamptz NULL,
        ADD COLUMN expiry_last_disposition smallint NULL,
        ADD COLUMN expiry_last_not_invoked_reason smallint NULL,
        ADD COLUMN expiry_last_outcome_at timestamptz NULL,
        ADD COLUMN expiry_last_safe_code text NULL,
        ADD COLUMN expiry_confirmation_observed boolean NOT NULL DEFAULT false,
        ADD COLUMN expiry_uncertainty_observed boolean NOT NULL DEFAULT false,
        ADD CONSTRAINT outbox_state_v3 CHECK (state BETWEEN 0 AND 4 AND (state<>4 OR expiry_recorded_at IS NOT NULL)),
        ADD CONSTRAINT outbox_payload_v3 CHECK
        (
            (expiry_policy_id IS NULL AND (state=2 OR reply_expired OR envelope IS NOT NULL))
            OR (expiry_policy_id IS NOT NULL AND (envelope IS NULL)=(expiry_payload_removed_at IS NOT NULL))
        ),
        ADD CONSTRAINT outbox_expiry_policy_v3 CHECK
        (
            (expiry_policy_id IS NULL AND expiry_policy_version IS NULL AND expiry_policy_fingerprint IS NULL
                AND expiry_configuration_revision IS NULL AND expiry_store_alias IS NULL AND expiry_contract_name IS NULL
                AND expiry_contract_version IS NULL AND expiry_window_micros IS NULL AND expiry_deadline IS NULL
                AND expiry_metadata_micros IS NULL AND expiry_metadata_deadline IS NULL AND expiry_recorded_at IS NULL
                AND expiry_payload_removed_at IS NULL AND expiry_admission_sequence=0 AND NOT expiry_confirmation_observed
                AND NOT expiry_uncertainty_observed)
            OR
            (
                expiry_policy_id IS NOT NULL AND expiry_policy_id ~ '^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$'
                AND expiry_policy_version IS NOT NULL AND expiry_policy_version>0
                AND expiry_policy_fingerprint IS NOT NULL AND octet_length(expiry_policy_fingerprint)=32
                AND expiry_configuration_revision IS NOT NULL AND octet_length(expiry_configuration_revision) BETWEEN 1 AND 256
                AND expiry_store_alias IS NOT NULL AND expiry_store_alias ~ '^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$'
                AND expiry_contract_name IS NOT NULL AND octet_length(expiry_contract_name) BETWEEN 1 AND 128
                AND expiry_contract_version IS NOT NULL AND expiry_contract_version>0
                AND expiry_window_micros IS NOT NULL AND expiry_window_micros BETWEEN 1 AND 3153600000000000
                AND expiry_deadline IS NOT NULL AND expiry_deadline=created_at+expiry_window_micros*INTERVAL '1 microsecond'
                AND created_at>=TIMESTAMPTZ '0001-01-01 00:00:00+00'
                AND expiry_deadline<=TIMESTAMPTZ '9999-12-31 23:59:59.999999+00'
                AND ((expiry_metadata_micros IS NULL AND expiry_metadata_deadline IS NULL)
                    OR (expiry_metadata_micros IS NOT NULL AND expiry_metadata_micros BETWEEN 1 AND 3153600000000000
                        AND expiry_metadata_deadline IS NOT NULL
                        AND expiry_metadata_deadline=expiry_deadline+expiry_metadata_micros*INTERVAL '1 microsecond'
                        AND expiry_metadata_deadline<=TIMESTAMPTZ '9999-12-31 23:59:59.999999+00'))
                AND purpose=0 AND ordinal=1 AND generation=0
                AND target_subscription IS NULL AND processing_application IS NULL AND rejection_id IS NULL AND provenance IS NULL
                AND reply_endpoint IS NULL AND reply_to_message_id IS NULL AND NOT reply_expired
                AND payload_retention_micros IS NULL AND payload_expires IS NULL
                AND (expiry_recorded_at IS NULL OR (expiry_recorded_at>=expiry_deadline AND state IN (2,4)))
                AND (expiry_payload_removed_at IS NULL OR expiry_recorded_at IS NOT NULL)
                AND (state<>1 OR reserved_until<=expiry_deadline)
            )
        ),
        ADD CONSTRAINT outbox_expiry_evidence_v3 CHECK
        (
            (expiry_admission_sequence=0 AND expiry_admitted_owner IS NULL AND expiry_admitted_version IS NULL
                AND expiry_admitted_at IS NULL AND expiry_last_disposition IS NULL AND expiry_last_not_invoked_reason IS NULL
                AND expiry_last_outcome_at IS NULL AND expiry_last_safe_code IS NULL)
            OR (expiry_admission_sequence>0 AND expiry_policy_id IS NOT NULL AND expiry_admitted_owner IS NOT NULL
                AND expiry_admitted_owner<>'00000000-0000-0000-0000-000000000000' AND expiry_admitted_version IS NOT NULL
                AND expiry_admitted_version BETWEEN 1 AND reservation_version AND expiry_admitted_at IS NOT NULL
                AND expiry_admitted_at<expiry_deadline
                AND (expiry_last_disposition IS NULL OR expiry_last_disposition BETWEEN 0 AND 2)
                AND (expiry_last_not_invoked_reason IS NULL OR expiry_last_not_invoked_reason BETWEEN 0 AND 2)
                AND NOT (expiry_last_disposition IS NOT NULL AND expiry_last_not_invoked_reason IS NOT NULL)
                AND (expiry_last_outcome_at IS NOT NULL)=(expiry_last_disposition IS NOT NULL OR expiry_last_not_invoked_reason IS NOT NULL)
                AND (expiry_last_safe_code IS NULL OR (expiry_last_disposition IS NOT NULL AND octet_length(expiry_last_safe_code) BETWEEN 1 AND 128)))
        );

    CREATE INDEX outbox_delivery_expiry_due ON __CIS_MESSAGING_SCHEMA__.outbox(application, environment, expiry_deadline, record_id)
        WHERE expiry_policy_id IS NOT NULL;
    CREATE INDEX outbox_delivery_expiry_open ON __CIS_MESSAGING_SCHEMA__.outbox(application, environment, expiry_deadline, record_id)
        WHERE expiry_policy_id IS NOT NULL AND (expiry_recorded_at IS NULL OR envelope IS NOT NULL);
    CREATE INDEX outbox_delivery_expiry_metadata ON __CIS_MESSAGING_SCHEMA__.outbox(application, environment, expiry_metadata_deadline, record_id)
        WHERE expiry_policy_id IS NOT NULL AND expiry_metadata_deadline IS NOT NULL;

    ALTER TABLE __CIS_MESSAGING_SCHEMA__.schema_version DROP CONSTRAINT schema_version_version_check;
    UPDATE __CIS_MESSAGING_SCHEMA__.schema_version SET version=3 WHERE singleton;
    ALTER TABLE __CIS_MESSAGING_SCHEMA__.schema_version ADD CONSTRAINT schema_version_v3 CHECK (version=3);
END
$cis_messaging_expiry$;

CREATE FUNCTION __CIS_MESSAGING_SCHEMA__.guard_outbox_expiry() RETURNS trigger
LANGUAGE plpgsql AS $guard_outbox_expiry$
BEGIN
    IF OLD.expiry_policy_id IS NULL AND NEW.expiry_policy_id IS NULL THEN
        RETURN NEW;
    END IF;
    IF ROW(OLD.expiry_policy_id, OLD.expiry_policy_version, OLD.expiry_policy_fingerprint, OLD.expiry_configuration_revision,
        OLD.expiry_store_alias, OLD.expiry_contract_name, OLD.expiry_contract_version, OLD.expiry_window_micros, OLD.expiry_deadline,
        OLD.expiry_metadata_micros, OLD.expiry_metadata_deadline, OLD.created_at, OLD.record_id, OLD.application,
        OLD.environment, OLD.route_alias, OLD.message_id, OLD.digest, OLD.encoded_length)
        IS DISTINCT FROM ROW(NEW.expiry_policy_id, NEW.expiry_policy_version, NEW.expiry_policy_fingerprint, NEW.expiry_configuration_revision,
        NEW.expiry_store_alias, NEW.expiry_contract_name, NEW.expiry_contract_version, NEW.expiry_window_micros, NEW.expiry_deadline,
        NEW.expiry_metadata_micros, NEW.expiry_metadata_deadline, NEW.created_at, NEW.record_id, NEW.application,
        NEW.environment, NEW.route_alias, NEW.message_id, NEW.digest, NEW.encoded_length)
        OR (OLD.expiry_recorded_at IS NOT NULL AND OLD.expiry_recorded_at IS DISTINCT FROM NEW.expiry_recorded_at)
        OR (OLD.expiry_payload_removed_at IS NOT NULL AND OLD.expiry_payload_removed_at IS DISTINCT FROM NEW.expiry_payload_removed_at)
        OR (OLD.state IN (2,4) AND NEW.state<>OLD.state)
        OR (OLD.expiry_confirmation_observed AND NOT NEW.expiry_confirmation_observed)
        OR (OLD.expiry_uncertainty_observed AND NOT NEW.expiry_uncertainty_observed)
        OR NEW.expiry_admission_sequence<OLD.expiry_admission_sequence THEN
        RAISE EXCEPTION 'CIS.Messaging finite source identity, lifetime and durable evidence are immutable';
    END IF;
    RETURN NEW;
END
$guard_outbox_expiry$;

CREATE TRIGGER outbox_expiry_immutability BEFORE UPDATE ON __CIS_MESSAGING_SCHEMA__.outbox
    FOR EACH ROW EXECUTE FUNCTION __CIS_MESSAGING_SCHEMA__.guard_outbox_expiry();

CREATE FUNCTION __CIS_MESSAGING_SCHEMA__.guard_finite_source_anchor() RETURNS trigger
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

CREATE TRIGGER processing_finite_source_anchor BEFORE INSERT OR UPDATE OF handoff_id, reply_id ON __CIS_MESSAGING_SCHEMA__.processing
    FOR EACH ROW EXECUTE FUNCTION __CIS_MESSAGING_SCHEMA__.guard_finite_source_anchor();
CREATE TRIGGER rejection_finite_source_anchor BEFORE INSERT OR UPDATE OF handoff_id, reply_id ON __CIS_MESSAGING_SCHEMA__.rejections
    FOR EACH ROW EXECUTE FUNCTION __CIS_MESSAGING_SCHEMA__.guard_finite_source_anchor();
