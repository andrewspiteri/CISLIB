using System.Data;
using System.Data.Common;

namespace CIS.Operations.PostgreSql;

public sealed partial class PostgreSqlOperationJournal
{
    /// <summary>Attaches one authorized protection to the current owner's newly finalized operation.</summary>
    /// <remarks>A new header and its first member share a statement. A conflict must observe the winner on
    /// a subsequent ReadCommitted snapshot. No inherited, existing or closing change uses the creation shortcut.</remarks>
    /// <example>Two originals race to create the same lifecycle. Only the winner creates a header. The
    /// other transaction locks the committed generation and checks its policy before attaching.</example>
    private async Task<OperationProtectionChangeResult> AttachFreshAsync(DbConnection connection, DbTransaction transaction,
        BoundProtectionChange change, ProtectionOperationBinding operation, CancellationToken token)
    {
        bool create = change.Kind == OperationProtectionChangeKind.CreateAndAttach && change.CreationPolicy is not null;
        if (create)
        {
            var created = await TryCreateAndAttachAsync(connection, transaction, change, operation, token).ConfigureAwait(false);
            if (created is not null)
            {
                return created;
            }
        }

        HeaderLookup lookup = await ReadHeaderAsync(connection, transaction, HeaderKey.From(change.Reference),
            create ? "FOR UPDATE" : "FOR SHARE", token).ConfigureAwait(false);
        if (CheckActiveTarget(lookup, change) is { } refusal)
        {
            return refusal;
        }

        StoredHeader target = lookup.Header!;
        await using DbCommand command = Command(connection, transaction, FreshBindingSql(create: false));
        AddHeaderIdentity(command, target);
        Parameter(command, "incarnation", DbType.Guid, operation.Reference.IncarnationId);
        await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
        {
            return RefuseBatch(1, OperationProtectionChangeDisposition.InvalidBinding);
        }

        return ValidateFreshBinding(reader, target, operation);
    }

    /// <summary>Returns null only when no header was inserted. The reader is released before locking a conflicting header.</summary>
    private async Task<OperationProtectionChangeResult?> TryCreateAndAttachAsync(DbConnection connection, DbTransaction transaction,
        BoundProtectionChange change, ProtectionOperationBinding operation, CancellationToken token)
    {
        await using DbCommand command = Command(connection, transaction, FreshBindingSql(create: true));
        BindHeaderCreation(command, change);
        Parameter(command, "incarnation", DbType.Guid, operation.Reference.IncarnationId);
        await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
        {
            return null;
        }

        HeaderLookup lookup = DecodeHeader(reader.GetString(31));
        if (CheckActiveTarget(lookup, change) is { } refusal)
        {
            return refusal;
        }

        if (reader.IsDBNull(0))
        {
            return RefuseBatch(1, OperationProtectionChangeDisposition.InvalidBinding);
        }

        return ValidateFreshBinding(reader, lookup.Header!, operation);
    }

    /// <summary>Checks the database's actual identity, generation, allowlist, policy and state before accepting membership.</summary>
    private static OperationProtectionChangeResult? CheckActiveTarget(HeaderLookup lookup, BoundProtectionChange change)
    {
        if (ValidateHeader(lookup, change) is { } refused)
        {
            return RefuseBatch(1, refused);
        }

        return lookup.Header!.Header.State == OperationProtectionState.Active
            ? null
            : RefuseBatch(1, OperationProtectionChangeDisposition.Closed);
    }

    /// <summary>Gate the claim update on the inserted header and bind the actual returned IDs, never a conflicting row.</summary>
    /// <remarks>Project the header even when either dependent write returns no row. Only a genuinely empty
    /// creation result may enter the separate lock path. Both forms return the same original proof at columns 0 through 30.</remarks>
    private string FreshBindingSql(bool create)
    {
        string creation = create ? $"""
            created AS (
                {InsertHeaderSql()}
                RETURNING protection.protection_id, protection.generation_id, {HeaderJson("protection")}::text AS header
            ),
            """ : string.Empty;
        string ids = create ? "created.protection_id, created.generation_id" : "@protection, @generation";
        string proof = create
            ? "created LEFT JOIN bound AS journal ON true LEFT JOIN attached ON true"
            : "bound AS journal CROSS JOIN attached";

        return $"""
            WITH {creation} bound AS (
                UPDATE {settings.Journal} AS original SET membership_count = 1
                WHERE incarnation_id = @incarnation AND claim_xid = pg_current_xact_id() AND finalized
                    AND membership_count = 0 AND {FinalizationContract(lifecycle: true)}
                    AND NOT EXISTS (SELECT FROM {settings.Membership} WHERE incarnation_id = @incarnation)
                    {(create ? "AND EXISTS (SELECT FROM created)" : string.Empty)}
                RETURNING original.*
            ), attached AS (
                INSERT INTO {settings.Membership} (incarnation_id, protection_id, generation_id, attached_at)
                SELECT bound.incarnation_id, {ids}, clock_timestamp() FROM bound {(create ? "CROSS JOIN created" : string.Empty)}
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
                '[]'::text{(create ? ", created.header" : string.Empty)}
            FROM {proof}
            """;
    }

    /// <summary>Revalidates the protected original, readable result and policy tail on this exact owner.</summary>
    private static OperationProtectionChangeResult ValidateFreshBinding(DbDataReader reader, StoredHeader target,
        ProtectionOperationBinding operation)
    {
        ProtectedOperation row = ReadProtectedOperation(reader, operation.Reference.Identity, operation.DatabaseName);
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
