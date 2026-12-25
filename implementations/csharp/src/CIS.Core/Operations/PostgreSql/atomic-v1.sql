-- CIS.Operations atomic submission template (v1 and opt-in v2). Install in a deployment transaction in the application-owned schema.
-- No data conversion, table grants, elevated execution, transaction control or dynamically supplied SQL.
DO $verify$
BEGIN
    IF current_database() <> '__DATABASE__'
        OR has_schema_privilege('__LOGIN__', '__PARTICIPANT__', 'CREATE')
        OR NOT EXISTS (
            SELECT FROM pg_proc WHERE oid=to_regprocedure(
                '__DOMAIN__(text,text,text,text,text,text,text,uuid,bytea,smallint,bytea,text,uuid,uuid,bytea)')
                AND prokind='f' AND NOT proretset AND prorettype='boolean'::regtype AND provolatile='v'
                AND NOT proisstrict AND NOT prosecdef AND has_function_privilege('__LOGIN__',oid,'EXECUTE')
        ) THEN
        RAISE EXCEPTION 'Install the qualified v1 conditional participant and runtime grants first';
    END IF;
    __CHECKPHASES__
END
$verify$;

CREATE OR REPLACE FUNCTION __ROUTINE__(
    p_deployment uuid, p_prepared boolean,
    p_application text, p_environment text, p_scope text, p_operation text, p_key text, p_alias text,
    p_resource_type text, p_resource text, p_fp_contract text, p_fp_version integer, p_fp bytea,
    p_result_contract text, p_result_version integer, p_decision smallint, p_payload bytea, p_code text, p_error text,
    p_policy text, p_version integer, p_result_us bigint, p_duplicate_us bigint, p_mutation bytea, p_changes jsonb,
    p_enforcing boolean, p_compatible boolean, p_maximum bigint, p_outgoing jsonb, p_envelope bytea, p_digest bytea, p_expiry_fp bytea)
RETURNS TABLE(observed timestamptz, recorded timestamptz, result_until timestamptz, duplicate_until timestamptz,
    incarnation uuid, staged_id uuid, staged_message uuid, staged_digest bytea, created timestamptz,
    deadline timestamptz, metadata_until timestamptz)
LANGUAGE plpgsql VOLATILE SECURITY INVOKER SET search_path = pg_catalog, pg_temp AS $atomic$
DECLARE
    physical integer;
    guarded boolean;
    permission boolean;
    accepted boolean;
    charge integer;
    matched boolean;
    debit_status integer;
    longest_tail bigint := 0;
    change record;
    header __OPS__.operation_protection%ROWTYPE;
    locked boolean;
    members uuid[] := '{}';
    generations uuid[] := '{}';
    closures uuid[] := '{}';
    affected integer;
BEGIN
    IF session_user <> '__LOGIN__' OR current_user <> session_user OR current_database() <> '__DATABASE__'
        OR current_setting('transaction_isolation') <> 'read committed'
        OR p_deployment IS DISTINCT FROM '__GENERATION__'::uuid OR p_alias COLLATE "C" IS DISTINCT FROM '__ALIAS__'
        OR p_operation COLLATE "C" IS DISTINCT FROM '__OPERATION__'
        OR p_mutation IS NULL OR octet_length(p_mutation) > __LIMIT__ OR jsonb_array_length(p_changes) > 16 THEN
        RAISE EXCEPTION 'Incompatible atomic operation deployment' USING ERRCODE = 'CA004';
    END IF;

    __LOCKOWNER__

    -- The stable permission function must get a snapshot AFTER waiting for the scope activation lock.
    IF p_prepared THEN
        PERFORM pg_advisory_xact_lock_shared(hashtextextended(
            jsonb_build_array('cis.operations.lifecycle','__SCHEMA__',p_application,p_environment,p_scope)::text,0));
    END IF;
    SELECT version, to_regclass('__OPS__.operation_lifecycle_scope') IS NOT NULL INTO physical, guarded
        FROM __OPS__.schema_version WHERE singleton;
    IF physical IS NULL OR physical NOT IN (1,2) OR (physical = 1 AND NOT p_prepared) THEN
        RAISE EXCEPTION 'Unsupported journal contract' USING ERRCODE = 'CA004';
    END IF;
    IF guarded THEN
        IF NOT p_prepared THEN
            RAISE EXCEPTION 'Select the prepared journal contract' USING ERRCODE = 'CA004';
        END IF;
        permission := __OPS__.operation_lifecycle_scope_permission(p_application,p_environment,p_scope);
        IF permission IS FALSE THEN
            RAISE EXCEPTION 'Lifecycle login mismatch' USING ERRCODE = '42501';
        END IF;
        IF permission IS TRUE THEN
            PERFORM set_config('cis.operations_lifecycle_xid',pg_current_xact_id()::text,true);
        END IF;
    END IF;
    IF physical = 1 AND permission IS NOT TRUE THEN
        RAISE EXCEPTION 'Lifecycle scope is not active' USING ERRCODE = 'CA004';
    END IF;

    INSERT INTO __OPS__.operation_journal
        (application, environment, scope, operation_name, idempotency_key, fingerprint_contract, fingerprint_version,
         fingerprint, authority_database, resource_type, resource_identifier)
    VALUES (p_application,p_environment,p_scope,p_operation,p_key,p_fp_contract,p_fp_version,p_fp,p_alias,p_resource_type,p_resource)
    ON CONFLICT (application,environment,scope,operation_name,idempotency_key) DO NOTHING
    RETURNING incarnation_id INTO incarnation;
    IF NOT FOUND THEN
        -- A conflicting winner might not be in the INSERT snapshot. The adapter will lock and re-read it.
        RETURN NEXT;
        RETURN;
    END IF;

    IF p_outgoing IS NOT NULL THEN
        SELECT version, to_regclass('__MSG__.delivery_expiry_activation') IS NOT NULL INTO physical, guarded
            FROM __MSG__.schema_version WHERE singleton;
        IF physical IS NULL OR physical NOT IN (2,3) OR (physical = 2 AND p_enforcing AND NOT guarded)
            OR (physical = 3 AND NOT (p_enforcing OR p_compatible))
            OR (p_outgoing->>'route') COLLATE "C" IS DISTINCT FROM '__ROUTE__' OR '__ROUTE__' = ''
            OR p_envelope IS NULL OR p_digest IS DISTINCT FROM sha256(p_envelope)
            OR (p_expiry_fp IS NOT NULL AND NOT p_enforcing) THEN
            RAISE EXCEPTION 'Incompatible Messaging contract' USING ERRCODE = 'CA004';
        END IF;
        IF guarded THEN
            PERFORM set_config('cis.messaging_expiry_xid', CASE WHEN p_enforcing THEN pg_current_xact_id()::text ELSE '' END,true),
                set_config('cis.messaging_ordinary_only', CASE WHEN p_enforcing THEN 'no' ELSE 'yes' END,true);
        END IF;
    END IF;

    -- Application function owns the conditional proof. False means stale, including for no-change decisions.
    accepted := __DOMAIN__(p_application,p_environment,p_scope,p_operation,p_key,p_resource_type,p_resource,
        incarnation,p_mutation,p_decision,p_payload,p_code,(p_outgoing->>'id')::uuid,(p_outgoing->>'message')::uuid,p_digest);
    IF accepted IS NULL THEN
        RAISE EXCEPTION 'Missing conditional evidence' USING ERRCODE = 'CA004';
    ELSIF NOT accepted THEN
        RAISE EXCEPTION 'Stale dependency' USING ERRCODE = 'CA001';
    END IF;

    IF p_outgoing IS NOT NULL THEN
        charge := octet_length(p_envelope);
        IF p_maximum IS NULL THEN
            SELECT maximum_bytes IS NULL INTO matched FROM __MSG__.storage_budget
                WHERE application=p_application AND environment=p_environment;
        ELSE
            -- Classify a miss in the UPDATE snapshot. A concurrent first-use commit may become visible immediately after it.
            WITH charged AS (
                UPDATE __MSG__.storage_budget SET retained_bytes=retained_bytes+charge
                    WHERE application=p_application AND environment=p_environment AND maximum_bytes=p_maximum
                        AND retained_bytes<=maximum_bytes-charge RETURNING true
            )
            SELECT CASE WHEN EXISTS (SELECT FROM charged) THEN 1 ELSE
                (SELECT CASE WHEN maximum_bytes=p_maximum THEN -1 ELSE 0 END FROM __MSG__.storage_budget
                    WHERE application=p_application AND environment=p_environment) END INTO debit_status;
            IF debit_status = -1 THEN
                RAISE EXCEPTION 'Retained byte capacity' USING ERRCODE = 'CA003';
            END IF;
            matched := debit_status=1;
        END IF;
        IF matched IS NULL THEN
            IF p_maximum IS NOT NULL AND charge > p_maximum THEN
                RAISE EXCEPTION 'Retained byte capacity' USING ERRCODE = 'CA003';
            END IF;
            INSERT INTO __MSG__.storage_budget(application,environment,maximum_bytes,retained_bytes)
                VALUES(p_application,p_environment,p_maximum,CASE WHEN p_maximum IS NULL THEN 0 ELSE charge END)
                ON CONFLICT (application,environment) DO NOTHING RETURNING true INTO matched;
            IF NOT FOUND THEN
                -- New ReadCommitted statement sees a first-use winner. Do not retry the application function.
                SELECT maximum_bytes IS NOT DISTINCT FROM p_maximum INTO matched FROM __MSG__.storage_budget
                    WHERE application=p_application AND environment=p_environment;
                IF matched AND p_maximum IS NOT NULL THEN
                    UPDATE __MSG__.storage_budget SET retained_bytes=retained_bytes+charge
                        WHERE application=p_application AND environment=p_environment AND maximum_bytes=p_maximum
                            AND retained_bytes<=maximum_bytes-charge;
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Retained byte capacity' USING ERRCODE = 'CA003';
                    END IF;
                END IF;
            END IF;
        END IF;
        IF matched IS NOT TRUE THEN
            RAISE EXCEPTION 'Storage mode mismatch' USING ERRCODE = 'CA004';
        END IF;

        created := clock_timestamp();
        IF p_expiry_fp IS NULL THEN
            INSERT INTO __MSG__.outbox(record_id,application,environment,message_id,route_alias,purpose,digest,envelope,
                encoded_length,ordinal,created_at,updated_at,eligible_at,payload_retention_micros)
            VALUES ((p_outgoing->>'id')::uuid,p_application,p_environment,(p_outgoing->>'message')::uuid,
                p_outgoing->>'route',0,p_digest,p_envelope,charge,1,created,created,created,(p_outgoing->>'retention')::bigint)
            RETURNING record_id,message_id,digest,created_at INTO STRICT staged_id,staged_message,staged_digest,created;
        ELSE
            deadline := created + (p_outgoing->>'window_micros')::bigint * interval '1 microsecond';
            INSERT INTO __MSG__.outbox(record_id,application,environment,message_id,route_alias,purpose,digest,envelope,
                encoded_length,ordinal,created_at,updated_at,eligible_at,expiry_policy_id,expiry_policy_version,
                expiry_policy_fingerprint,expiry_configuration_revision,expiry_store_alias,expiry_contract_name,
                expiry_contract_version,expiry_window_micros,expiry_deadline,expiry_metadata_micros,expiry_metadata_deadline)
            VALUES ((p_outgoing->>'id')::uuid,p_application,p_environment,(p_outgoing->>'message')::uuid,
                p_outgoing->>'route',0,p_digest,p_envelope,charge,1,created,created,created,p_outgoing->>'policy',
                (p_outgoing->>'version')::integer,p_expiry_fp,p_outgoing->>'revision',p_outgoing->>'store',p_outgoing->>'contract',
                (p_outgoing->>'contract_version')::integer,(p_outgoing->>'window_micros')::bigint,deadline,
                (p_outgoing->>'metadata')::bigint,deadline+(p_outgoing->>'metadata')::bigint*interval '1 microsecond')
            RETURNING record_id,message_id,digest,created_at,expiry_deadline,expiry_metadata_deadline
            INTO STRICT staged_id,staged_message,staged_digest,created,deadline,metadata_until;
        END IF;
    END IF;

    -- One authorized resource. C collation matches the ASCII kind and lifecycle ordinal comparison.
    FOR change IN
        SELECT * FROM jsonb_to_recordset(p_changes) AS c(action integer, kind text, lifecycle text, generation uuid,
            operations text[], policy text, version integer, result_tail bigint, duplicate_tail bigint)
        ORDER BY kind COLLATE "C", lifecycle COLLATE "C", action
    LOOP
        locked := false;
        IF change.action = 0 AND change.result_tail IS NOT NULL THEN
            INSERT INTO __OPS__.operation_protection(application,environment,scope,protection_kind,lifecycle_id,generation_id,
                authority_database,resource_type,resource_identifier,allowed_operation_names,policy_id,policy_version,
                retention_format,result_tail_microseconds,duplicate_tail_microseconds)
            VALUES (p_application,p_environment,p_scope,change.kind,change.lifecycle,change.generation,p_alias,p_resource_type,
                p_resource,change.operations,change.policy,change.version,1,change.result_tail,change.duplicate_tail)
            ON CONFLICT (application,environment,scope,protection_kind,lifecycle_id) DO NOTHING RETURNING * INTO header;
            locked := FOUND;
        END IF;
        IF NOT locked THEN
            IF change.action=1 AND NOT EXISTS (
                SELECT FROM jsonb_array_elements(p_changes) AS entry WHERE entry->>'kind'=change.kind
                    AND entry->>'lifecycle'=change.lifecycle AND entry->>'action'='2') THEN
                SELECT * INTO header FROM __OPS__.operation_protection
                    WHERE application=p_application AND environment=p_environment AND scope=p_scope
                    AND protection_kind=change.kind AND lifecycle_id=change.lifecycle FOR SHARE;
            ELSE
                SELECT * INTO header FROM __OPS__.operation_protection
                    WHERE application=p_application AND environment=p_environment AND scope=p_scope
                    AND protection_kind=change.kind AND lifecycle_id=change.lifecycle FOR UPDATE;
            END IF;
            IF NOT FOUND THEN
                RAISE EXCEPTION 'Missing lifecycle header' USING ERRCODE = 'CA002';
            END IF;
        END IF;
        IF header.generation_id IS DISTINCT FROM change.generation OR header.authority_database <> p_alias
            OR header.resource_type <> p_resource_type OR header.resource_identifier <> p_resource
            OR header.retention_format <> 1 OR header.duplicate_tail_microseconds > 922337203685477580
            OR cardinality(header.allowed_operation_names) <> cardinality(change.operations)
            OR NOT header.allowed_operation_names @> change.operations THEN
            RAISE EXCEPTION 'Lifecycle binding mismatch' USING ERRCODE = 'CA002';
        END IF;
        IF change.action=2 THEN
            IF header.closed_recorded_at IS NULL THEN
                closures := array_append(closures,header.protection_id);
            END IF;
        ELSE
            IF header.closed_recorded_at IS NOT NULL OR header.policy_id IS DISTINCT FROM change.policy
                OR header.policy_version IS DISTINCT FROM change.version OR NOT p_operation=ANY(header.allowed_operation_names)
                OR (change.result_tail IS NOT NULL AND (header.result_tail_microseconds<>change.result_tail
                    OR header.duplicate_tail_microseconds<>change.duplicate_tail)) THEN
                RAISE EXCEPTION 'Lifecycle attachment refused' USING ERRCODE = 'CA002';
            END IF;
            longest_tail := greatest(longest_tail,header.duplicate_tail_microseconds);
            members := array_append(members,header.protection_id);
            generations := array_append(generations,header.generation_id);
        END IF;
    END LOOP;

    -- Sample only after native waits. Only the newly inserted incarnation can be finalized.
    recorded := clock_timestamp();
    IF longest_tail > extract(epoch FROM (timestamptz '9999-12-31 23:59:59.999999+00' - recorded))*1000000 THEN
        RAISE EXCEPTION 'Lifecycle tail outside supported range' USING ERRCODE = 'CA002';
    END IF;
    result_until := recorded + (p_result_us / 1000000) * interval '1 second' + (p_result_us % 1000000) * interval '1 microsecond';
    duplicate_until := recorded + (p_duplicate_us / 1000000) * interval '1 second' + (p_duplicate_us % 1000000) * interval '1 microsecond';
    UPDATE __OPS__.operation_journal SET finalized=true,result_contract=p_result_contract,result_version=p_result_version,
        business_decision=p_decision,result_payload=p_payload,error_code=p_code,error_message=p_error,recorded_at=recorded,
        result_expires_at=result_until,protection_expires_at=duplicate_until,base_retention_format=1,
        base_policy_id=p_policy,base_policy_version=p_version,base_result_microseconds=p_result_us,
        base_duplicate_microseconds=p_duplicate_us,membership_count=cardinality(members)
    WHERE incarnation_id=incarnation AND claim_xid=pg_current_xact_id() AND NOT finalized AND membership_count=0
        AND application=p_application AND environment=p_environment AND scope=p_scope AND operation_name=p_operation
        AND idempotency_key=p_key AND fingerprint_contract=p_fp_contract AND fingerprint_version=p_fp_version AND fingerprint=p_fp
        AND authority_database=p_alias AND resource_type=p_resource_type AND resource_identifier=p_resource
    RETURNING recorded_at,result_expires_at,protection_expires_at INTO STRICT recorded,result_until,duplicate_until;
    IF cardinality(members)>0 THEN
        INSERT INTO __OPS__.operation_protection_membership(incarnation_id,protection_id,generation_id,attached_at)
            SELECT incarnation,m.id,m.generation,recorded FROM unnest(members,generations) AS m(id,generation);
        GET DIAGNOSTICS affected = ROW_COUNT;
        IF affected<>cardinality(members) THEN
            RAISE EXCEPTION 'Incomplete membership' USING ERRCODE = 'CA002';
        END IF;
    END IF;
    IF cardinality(closures)>0 THEN
        UPDATE __OPS__.operation_protection SET closed_recorded_at=clock_timestamp()
            WHERE protection_id=ANY(closures) AND closed_recorded_at IS NULL;
        GET DIAGNOSTICS affected = ROW_COUNT;
        IF affected<>cardinality(closures) THEN
            RAISE EXCEPTION 'Missing terminal closure' USING ERRCODE = 'CA002';
        END IF;
    END IF;
    __FINALPROOF__
    observed := clock_timestamp();
    RETURN NEXT;
END
$atomic$;
REVOKE ALL ON FUNCTION __ROUTINE__ FROM PUBLIC;
GRANT EXECUTE ON FUNCTION __ROUTINE__ TO "__LOGIN__";
