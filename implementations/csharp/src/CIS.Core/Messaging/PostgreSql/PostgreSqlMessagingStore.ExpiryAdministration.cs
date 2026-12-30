using System.Data;
using System.Data.Common;
using System.Text.Json;

namespace CIS.Messaging.PostgreSql;

public sealed partial class PostgreSqlMessagingStore
{
    private const string ExpiryInspectionProjection = """
        CASE WHEN expiry_policy_id IS NULL THEN NULL ELSE jsonb_build_object(
            'PolicyId',expiry_policy_id,'PolicyVersion',expiry_policy_version,
            'PolicyFingerprint',encode(expiry_policy_fingerprint,'hex'),'ConfigurationRevision',expiry_configuration_revision,
            'StoreAlias',expiry_store_alias,'ContractName',expiry_contract_name,'ContractVersion',expiry_contract_version,
            'WireDigest',encode(digest,'hex'),'EncodedLength',encoded_length,'DatabaseRecordedAtUtc',created_at,
            'WindowMicroseconds',expiry_window_micros,'DeadlineUtc',expiry_deadline,
            'MetadataRetentionMicroseconds',expiry_metadata_micros,'MetadataDeadlineUtc',expiry_metadata_deadline,
            'DeadlineElapsed',expiry_recorded_at IS NOT NULL OR expiry_deadline<=observation.at,
            'ExpiryRecordedAtUtc',expiry_recorded_at,'PayloadRemovedAtUtc',expiry_payload_removed_at,
            'HasPayload',envelope IS NOT NULL,'MetadataCleanupDue',coalesce(expiry_metadata_deadline<=observation.at,false),
            'ReservationVersion',reservation_version,'AdmissionSequence',expiry_admission_sequence,
            'AdmittedVersion',expiry_admitted_version,'LastAdmittedAtUtc',expiry_admitted_at,
            'LastPublication',expiry_last_disposition,'LastOutcomeRecordedAtUtc',expiry_last_outcome_at,
            'LastNotInvokedReason',CASE expiry_last_not_invoked_reason
                WHEN 0 THEN 'expired' WHEN 1 THEN 'stale_fence' WHEN 2 THEN 'cancelled' END,
            'LastOutcomeCode',expiry_last_safe_code,'ConfirmationObserved',expiry_confirmation_observed,
            'UncertaintyOrIncompleteObserved',expiry_uncertainty_observed
                OR (expiry_admission_sequence>0 AND expiry_last_outcome_at IS NULL))::text END
        """;

    private async Task<(MessageExpiryMaintenanceCounts Counts, long RemovedBytes)> MaintainExpiryAsync(
        DbConnection connection, DbTransaction transaction, MessageMaintenanceRequest request, CancellationToken token)
    {
        List<Guid> locked = await LockExpiryCandidatesAsync(connection, transaction, request, token).ConfigureAwait(false);
        if (locked.Count == 0)
        {
            return (new(0, 0, 0, 0), 0);
        }

        // Sample time in a separate statement after locking the finite candidate rows.
        await using DbCommand command = Command(connection, transaction, $"""
            WITH observation AS MATERIALIZED (SELECT clock_timestamp() AS at),
            selected AS MATERIALIZED
            (
                SELECT o.record_id,observation.at,o.state NOT IN (2,4) AS retire,
                    octet_length(o.envelope) AS bytes,coalesce(o.expiry_metadata_deadline<=observation.at,false) AS delete_metadata,
                    EXISTS(SELECT 1 FROM {Processing} AS p WHERE p.handoff_id=o.record_id OR p.reply_id=o.record_id)
                    OR EXISTS(SELECT 1 FROM {Rejections} AS r WHERE r.handoff_id=o.record_id OR r.reply_id=o.record_id) AS has_dependencies
                FROM {Outbox} AS o CROSS JOIN observation
                WHERE o.application=@application AND o.environment=@environment AND o.expiry_policy_id IS NOT NULL
                    AND (@expiry_store::text IS NULL OR o.expiry_store_alias=@expiry_store)
                    AND o.record_id IN (SELECT value::uuid FROM jsonb_array_elements_text(CAST(@ids AS jsonb)))
                    AND (coalesce(o.expiry_metadata_deadline<=observation.at,false)
                        OR ((o.expiry_recorded_at IS NOT NULL OR o.expiry_deadline<=observation.at)
                            AND (o.expiry_recorded_at IS NULL OR o.envelope IS NOT NULL)))
            ), cleared AS
            (
                UPDATE {Outbox} AS o
                SET state=CASE WHEN selected.retire THEN 4 ELSE o.state END,
                    expiry_recorded_at=coalesce(o.expiry_recorded_at,selected.at),
                    expiry_payload_removed_at=CASE WHEN selected.bytes IS NOT NULL THEN selected.at ELSE o.expiry_payload_removed_at END,
                    expiry_uncertainty_observed=o.expiry_uncertainty_observed
                        OR (selected.retire AND o.expiry_admission_sequence>0 AND o.expiry_last_outcome_at IS NULL),
                    reservation_owner=NULL,reserved_until=NULL,envelope=NULL,updated_at=selected.at
                FROM selected WHERE o.record_id=selected.record_id AND NOT selected.delete_metadata AND NOT selected.has_dependencies
                RETURNING selected.retire,selected.bytes,false AS deleted
            ), removed AS
            (
                DELETE FROM {Outbox} AS o USING selected
                WHERE o.record_id=selected.record_id AND selected.delete_metadata AND NOT selected.has_dependencies
                RETURNING selected.retire,selected.bytes,true AS deleted
            ), changed AS
            (
                SELECT * FROM cleared UNION ALL SELECT * FROM removed
            )
            SELECT count(*)::integer,count(*) FILTER(WHERE retire)::integer,count(bytes)::integer,
                count(*) FILTER(WHERE deleted)::integer,
                (SELECT count(*)::integer FROM selected WHERE has_dependencies),coalesce(sum(bytes),0)::bigint
            FROM changed
            """);
        AddOwner(command, request.Application, request.Environment);
        AddExpiryStore(command, request.StoreAlias);
        Parameter(command, "ids", DbType.String, JsonSerializer.Serialize(locked));
        await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
        {
            throw new InvalidOperationException("The bounded delivery expiry batch returned no facts.");
        }

        var counts = new MessageExpiryMaintenanceCounts(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2),
            reader.GetInt32(3), reader.GetInt32(4));
        return (counts, reader.GetInt64(5));
    }

    private async Task<List<Guid>> LockExpiryCandidatesAsync(DbConnection connection, DbTransaction transaction,
        MessageMaintenanceRequest request, CancellationToken token)
    {
        // A backward clock can put recorded expiries beyond the observed instant. Spend
        // the remaining source slots on these later deadlines, then on metadata. The
        // exclusion array holds at most 256 non-null primary keys already locked here.
        await using DbCommand command = Command(connection, transaction, $"""
            WITH observation AS MATERIALIZED (SELECT clock_timestamp() AS at),
            elapsed AS MATERIALIZED
            (
                SELECT o.record_id FROM {Outbox} AS o
                WHERE o.application=@application AND o.environment=@environment AND o.expiry_policy_id IS NOT NULL
                    AND (@expiry_store::text IS NULL OR o.expiry_store_alias=@expiry_store)
                    AND (o.expiry_recorded_at IS NULL OR o.envelope IS NOT NULL)
                    AND o.expiry_deadline<=(SELECT at FROM observation)
                ORDER BY o.expiry_deadline,o.record_id
                FOR UPDATE OF o SKIP LOCKED LIMIT @maximum
            ), recorded AS MATERIALIZED
            (
                SELECT o.record_id FROM {Outbox} AS o
                WHERE o.application=@application AND o.environment=@environment AND o.expiry_policy_id IS NOT NULL
                    AND (@expiry_store::text IS NULL OR o.expiry_store_alias=@expiry_store)
                    AND o.expiry_recorded_at IS NOT NULL AND o.envelope IS NOT NULL
                    AND o.expiry_deadline>(SELECT at FROM observation)
                ORDER BY o.expiry_deadline,o.record_id
                FOR UPDATE OF o SKIP LOCKED LIMIT (@maximum-(SELECT count(*)::integer FROM elapsed))
            ), source_due AS MATERIALIZED
            (
                SELECT record_id FROM elapsed UNION ALL SELECT record_id FROM recorded
            ), metadata_due AS MATERIALIZED
            (
                SELECT o.record_id FROM {Outbox} AS o
                WHERE o.application=@application AND o.environment=@environment AND o.expiry_policy_id IS NOT NULL
                    AND (@expiry_store::text IS NULL OR o.expiry_store_alias=@expiry_store)
                    AND o.expiry_metadata_deadline<=(SELECT at FROM observation)
                    AND o.record_id <> ALL(ARRAY(SELECT record_id FROM source_due))
                ORDER BY o.expiry_metadata_deadline,o.record_id
                FOR UPDATE OF o SKIP LOCKED LIMIT (@maximum-(SELECT count(*)::integer FROM source_due))
            )
            SELECT record_id FROM source_due UNION ALL SELECT record_id FROM metadata_due
            """);
        AddAdmin(command, request.Application, request.Environment, request.MaximumRecords);
        AddExpiryStore(command, request.StoreAlias);
        var locked = new List<Guid>(request.MaximumRecords);
        await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        while (await reader.ReadAsync(token).ConfigureAwait(false))
        {
            locked.Add(reader.GetGuid(0));
        }

        return locked;
    }

    private async Task MarkExpiryMaintenanceAsync(DbConnection connection, DbTransaction transaction,
        MessageMaintenanceRequest request, CancellationToken token)
    {
        await using DbCommand command = Command(connection, transaction, $"""
            UPDATE {Budget} SET last_expiry_maintenance_at=clock_timestamp()
            WHERE application=@application AND environment=@environment
            """);
        AddOwner(command, request.Application, request.Environment);
        if (await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) != 1)
        {
            throw new InvalidOperationException("The selected messaging owner has no retained maintenance record.");
        }
    }

    private async Task<MessageExpiryBacklogObservation> ObserveExpiryAsync(DbConnection connection, DbTransaction transaction,
        MessageObservationRequest request, CancellationToken token)
    {
        // Scalar bounds let PostgreSQL stop at the first future deadline on ordered index scans.
        // Split the payload queue at the same instant, sharing one overflow witness.
        // Previously recorded expiry still counts if the clock has moved back.
        await using DbCommand command = Command(connection, transaction, $"""
            WITH observation AS MATERIALIZED (SELECT clock_timestamp() AS at),
            retirement AS MATERIALIZED
            (
                SELECT expiry_deadline AS due FROM {Outbox}
                WHERE application=@application AND environment=@environment AND expiry_policy_id IS NOT NULL
                    AND (@expiry_store::text IS NULL OR expiry_store_alias=@expiry_store)
                    AND state NOT IN (2,4) AND expiry_recorded_at IS NULL AND expiry_deadline<=(SELECT at FROM observation)
                ORDER BY expiry_deadline,record_id LIMIT @witness
            ), elapsed_payloads AS MATERIALIZED
            (
                SELECT expiry_deadline AS due FROM {Outbox}
                WHERE application=@application AND environment=@environment AND expiry_policy_id IS NOT NULL
                    AND (@expiry_store::text IS NULL OR expiry_store_alias=@expiry_store) AND envelope IS NOT NULL
                    AND expiry_deadline<=(SELECT at FROM observation)
                ORDER BY expiry_deadline,record_id LIMIT @witness
            ), recorded_payloads AS MATERIALIZED
            (
                SELECT expiry_deadline AS due FROM {Outbox}
                WHERE application=@application AND environment=@environment AND expiry_policy_id IS NOT NULL
                    AND (@expiry_store::text IS NULL OR expiry_store_alias=@expiry_store) AND envelope IS NOT NULL
                    AND expiry_recorded_at IS NOT NULL AND expiry_deadline>(SELECT at FROM observation)
                ORDER BY expiry_deadline,record_id LIMIT (@witness-(SELECT count(*)::integer FROM elapsed_payloads))
            ), payloads AS MATERIALIZED
            (
                SELECT due FROM elapsed_payloads UNION ALL SELECT due FROM recorded_payloads
            ), metadata AS MATERIALIZED
            (
                SELECT expiry_metadata_deadline AS due FROM {Outbox}
                WHERE application=@application AND environment=@environment AND expiry_policy_id IS NOT NULL
                    AND (@expiry_store::text IS NULL OR expiry_store_alias=@expiry_store)
                    AND expiry_metadata_deadline<=(SELECT at FROM observation)
                ORDER BY expiry_metadata_deadline,record_id LIMIT @witness
            )
            SELECT observation.at,budget.last_expiry_maintenance_at,
                (SELECT count(*)::integer FROM retirement),
                (SELECT greatest(0,extract(epoch FROM observation.at-min(due)))::double precision FROM retirement HAVING count(*)>0),
                (SELECT count(*)::integer FROM payloads),
                (SELECT greatest(0,extract(epoch FROM observation.at-min(due)))::double precision FROM payloads HAVING count(*)>0),
                (SELECT count(*)::integer FROM metadata),
                (SELECT greatest(0,extract(epoch FROM observation.at-min(due)))::double precision FROM metadata HAVING count(*)>0)
            FROM observation LEFT JOIN {Budget} AS budget
                ON budget.application=@application AND budget.environment=@environment
            """);
        AddOwner(command, request.Application, request.Environment);
        AddExpiryStore(command, request.StoreAlias);
        Parameter(command, "witness", DbType.Int32, request.MaximumRecords + 1);
        await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
        {
            throw new InvalidOperationException("The selected messaging store returned no expiry observation.");
        }

        return new(Time(reader, 0), ReadExpiryQueue(reader, 2, request.MaximumRecords),
            ReadExpiryQueue(reader, 4, request.MaximumRecords), ReadExpiryQueue(reader, 6, request.MaximumRecords),
            reader.IsDBNull(1) ? null : Time(reader, 1));
    }

    private void AddExpiryStore(DbCommand command, string? alias)
    {
        string? selected = alias ?? DeliveryExpiryBindings.FirstOrDefault()?.StoreAlias;
        Parameter(command, "expiry_store", DbType.String, selected is null ? null : MessageText.Alias(selected, nameof(alias)));
    }

    private static MessageExpiryQueueObservation ReadExpiryQueue(DbDataReader reader, int index, int maximum)
    {
        int count = reader.GetInt32(index);
        return new(count <= maximum ? count : null, reader.IsDBNull(index + 1) ? null : reader.GetDouble(index + 1));
    }
}
