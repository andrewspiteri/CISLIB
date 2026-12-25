using System.Data;
using System.Data.Common;

namespace CIS.Operations.PostgreSql;

public sealed partial class PostgreSqlOperationJournal
{
    // The coordinator spent the initial binding once. There cannot be inherited headers on this owner’s new row.
    // Validate the actual journal and original bytes in the required membership write, after the header lock.
    private async Task<OperationProtectionChangeResult> AttachFreshAsync(DbConnection connection, DbTransaction transaction,
        BoundProtectionChange change, ProtectionOperationBinding operation, CancellationToken token)
    {
        var locked = await LockHeaderSetAsync(connection, transaction, [change], null, false, token).ConfigureAwait(false);
        HeaderLookup lookup = locked[HeaderKey.From(change.Reference)];
        if (ValidateHeader(lookup, change) is { } refused)
        {
            return RefuseBatch(1, refused);
        }

        StoredHeader target = lookup.Header!;
        if (target.Header.State != OperationProtectionState.Active)
        {
            return RefuseBatch(1, OperationProtectionChangeDisposition.Closed);
        }

        OperationReference reference = operation.Reference;
        await using DbCommand command = Command(connection, transaction, $"""
            WITH bound AS (
                UPDATE {settings.Journal} AS original SET membership_count = 1
                WHERE incarnation_id = @incarnation AND claim_xid = pg_current_xact_id() AND finalized
                    AND membership_count = 0 AND {FinalizationContract(lifecycle: true)}
                    AND NOT EXISTS (SELECT FROM {settings.Membership} WHERE incarnation_id = @incarnation)
                RETURNING original.*
            ), attached AS (
                INSERT INTO {settings.Membership} (incarnation_id, protection_id, generation_id, attached_at)
                SELECT incarnation_id, @protection, @generation, clock_timestamp() FROM bound
                RETURNING attached_at
            )
            SELECT attached.attached_at,
                journal.recorded_at, journal.result_expires_at, journal.protection_expires_at,
                journal.application, journal.environment, journal.scope, journal.operation_name, journal.idempotency_key,
                journal.fingerprint_contract, journal.fingerprint_version, journal.fingerprint, journal.finalized,
                journal.result_contract, journal.result_version, journal.business_decision, journal.result_payload,
                journal.error_code, journal.error_message, journal.incarnation_id, journal.authority_database,
                journal.resource_type, journal.resource_identifier, 0::smallint, journal.base_retention_format,
                journal.base_policy_id, journal.base_policy_version, journal.base_result_microseconds, journal.base_duplicate_microseconds,
                COALESCE(journal.claim_xid = pg_current_xact_id_if_assigned(), false),
                '[]'::text
            FROM bound AS journal CROSS JOIN attached
            """);
        AddHeaderIdentity(command, target);
        Parameter(command, "incarnation", DbType.Guid, reference.IncarnationId);
        await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
        {
            return RefuseBatch(1, OperationProtectionChangeDisposition.InvalidBinding);
        }

        ProtectedOperation row = ReadProtectedOperation(reader, reference.Identity, operation.DatabaseName);
        if (CheckOperationBinding(row, operation) is { } invalid)
        {
            return RefuseBatch(1, invalid);
        }

        if (row.Record.Result is not { } result || !operation.ReadableResultContracts.Contains(result.Contract)
            || result.PayloadBytes > operation.MaximumResultBytes || !operation.CanReadResult(result)
            || !FitsTail(row.Record.Times.ObservedAtUtc, target.Header.Policy))
        {
            return RefuseBatch(1, OperationProtectionChangeDisposition.Incompatible);
        }

        return new([new(OperationProtectionChangeDisposition.Staged, true, target.Header)]);
    }
}
