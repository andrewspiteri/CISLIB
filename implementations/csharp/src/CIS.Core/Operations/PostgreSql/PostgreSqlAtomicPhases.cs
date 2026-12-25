namespace CIS.Operations.PostgreSql;

/// <summary>Trusted version-two functions in the conditional participant's deployment schema.</summary>
/// <remarks>The owner function may only lock the group within the resolved resource and check admission. The final function
/// verifies the persisted original and any actual event and writes the domain seal before returning true.</remarks>
public sealed class PostgreSqlAtomicPhases
{
    /// <summary>Names deployment functions. Neither function is selected from request data.</summary>
    public PostgreSqlAtomicPhases(string ownerFunction, string finalFunction)
    {
        OwnerFunction = PostgreSqlOperationSettings.SchemaName(ownerFunction);
        FinalFunction = PostgreSqlOperationSettings.SchemaName(finalFunction);
    }

    /// <summary>Gets the lock-only function called before journal arbitration.</summary>
    public string OwnerFunction
    {
        get;
    }

    /// <summary>Gets the mandatory final proof function called only for a newly finalized original.</summary>
    public string FinalFunction
    {
        get;
    }

    internal string Verify(string schema, string login) => $"""
        IF (SELECT count(*) FROM pg_catalog.pg_proc WHERE oid IN (
                to_regprocedure('"{schema}"."{OwnerFunction}"(text,text,text,text,text,text,text,bytea)'),
                to_regprocedure('"{schema}"."{FinalFunction}"(text,text,text,text,text,text,text,uuid,bytea,smallint,bytea,text,uuid,uuid,bytea,timestamptz,timestamptz,timestamptz,timestamptz,timestamptz,timestamptz,uuid[],uuid[],uuid[])'))
                AND prokind='f' AND NOT proretset AND prorettype='boolean'::regtype AND provolatile='v'
                AND NOT proisstrict AND NOT prosecdef AND has_function_privilege('{login}',oid,'EXECUTE')) <> 2 THEN
            RAISE EXCEPTION 'Install the qualified v2 domain owner and final proof functions first';
        END IF;
        """;

    internal string LockOwner(string schema) => $"""
        -- Group ownership precedes the lifecycle fence and original on every overlapping writer.
        accepted := "{schema}"."{OwnerFunction}"(p_application,p_environment,p_scope,p_operation,p_key,p_resource_type,p_resource,p_mutation);
        IF accepted IS NULL THEN
            RAISE EXCEPTION 'Missing group admission' USING ERRCODE = 'CA004';
        ELSIF NOT accepted THEN
            RAISE EXCEPTION 'Stale group admission' USING ERRCODE = 'CA001';
        END IF;
        """;

    internal string FinalizeOriginal(string schema) => $"""
        -- These are the native RETURNING values, after membership and terminal updates.
        IF staged_id IS DISTINCT FROM (p_outgoing->>'id')::uuid
            OR staged_message IS DISTINCT FROM (p_outgoing->>'message')::uuid
            OR staged_digest IS DISTINCT FROM p_digest THEN
            RAISE EXCEPTION 'Inconsistent staged evidence' USING ERRCODE = 'CA004';
        END IF;
        accepted := "{schema}"."{FinalFunction}"(p_application,p_environment,p_scope,p_operation,p_key,p_resource_type,
            p_resource,incarnation,p_mutation,p_decision,p_payload,p_code,staged_id,staged_message,staged_digest,
            recorded,result_until,duplicate_until,created,deadline,metadata_until,members,generations,closures);
        IF accepted IS NULL THEN
            RAISE EXCEPTION 'Missing final proof' USING ERRCODE = 'CA004';
        ELSIF NOT accepted THEN
            RAISE EXCEPTION 'Stale final proof' USING ERRCODE = 'CA001';
        END IF;
        """;
}
