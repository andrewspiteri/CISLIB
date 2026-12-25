using System.Data;
using System.Data.Common;
using System.Text.Json;
using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Operations.PostgreSql;

public sealed partial class PostgreSqlOperationJournal
{
    internal Task<AtomicWrite> ApplyAtomicAsync(ILocalTransactionContext context, PostgreSqlAtomicContract contract,
        AtomicOriginal original, IReadOnlyList<BoundProtectionChange> changes, PostgreSqlMessagingStore store,
        MessagePreparedStage? stage, CancellationToken cancellationToken)
    {
        Validate(context, original.Identity);
        return context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            await using DbCommand command = Command(connection, transaction, $"""
                SELECT * FROM {contract.Routine}(
                    @deployment, @prepared, @application, @environment, @scope, @operation, @key, @database,
                    @resource_type, @resource_identifier, @fingerprint_contract, @fingerprint_version, @fingerprint,
                    @result_contract, @result_version, @business_decision, @payload, @error_code, @error_message,
                    @policy_id, @policy_version, @result_micros, @duplicate_micros, @mutation, @changes::jsonb,
                    @enforcing, @compatible, @maximum, @outgoing::jsonb, @envelope, @digest, @expiry_fingerprint)
                """);
            command.CommandTimeout = Math.Min(settings.CommandTimeoutSeconds, store.AtomicSettings.CommandTimeoutSeconds);
            Parameter(command, "deployment", DbType.Guid, contract.Generation);
            Parameter(command, "prepared", DbType.Boolean, settings.UsePreparedSchema);
            AddIdentity(command, original.Identity);
            AddResource(command, context.DatabaseName, original.Target.ResourceType, original.Target.ResourceIdentifier);
            AddFingerprint(command, original.Fingerprint);
            AddResult(command, original.Result);
            Parameter(command, "policy_id", DbType.String, original.Retention.Profile?.Identifier);
            Parameter(command, "policy_version", DbType.Int32, original.Retention.Profile?.Version);
            long? result = original.Retention.ResultRetention is { } r ? Microseconds(r) : null;
            long? duplicate = original.Retention.DuplicateProtectionRetention is { } d ? Microseconds(d) : null;
            Parameter(command, "result_micros", DbType.Int64, result);
            Parameter(command, "duplicate_micros", DbType.Int64, duplicate);
            Parameter(command, "mutation", DbType.Binary, original.Mutation);
            Parameter(command, "changes", DbType.String, EncodeChanges(changes));
            MessageDeliveryExpiryBinding? binding = store.BindAtomicStage(command, stage);
            await using (DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                if (!await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    throw new InvalidOperationException("The atomic adapter returned no arbitration result.");
                }

                if (!reader.IsDBNull(4))
                {
                    OperationJournalTimes times = ProtectedTimes(reader, reader.GetGuid(4));
                    if (times.RecordedAtUtc is not { } recorded || times.ResultExpiresAtUtc != AddMicroseconds(recorded, result)
                        || times.ProtectionExpiresAtUtc != AddMicroseconds(recorded, duplicate)
                        || reader.IsDBNull(5) != (stage is null))
                    {
                        throw new InvalidOperationException("The atomic receipt does not match the proposed retention or outgoing responsibility.");
                    }

                    MessageStageReceipt? receipt = stage is null ? null : new(reader.GetGuid(5), reader.GetGuid(6), context.DatabaseName,
                        original.Identity.Application, original.Identity.Environment, new(reader.GetFieldValue<byte[]>(7)))
                    {
                        DeliveryExpiry = binding is null ? null : PostgreSqlMessagingStore.ReadLifetime(reader, binding, 8)
                    };
                    if (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        throw new InvalidOperationException("A single original must return exactly one native receipt.");
                    }

                    return new AtomicWrite(Times: times, Receipt: receipt);
                }
            }

            // ON CONFLICT can observe an as-yet invisible winner. Read under a new snapshot, then copy after its row lock.
            OperationJournalRecord? winner = await ReadRowAsync(connection, transaction, original.Identity, context.DatabaseName,
                lifecycle: true, token).ConfigureAwait(false);
            return new AtomicWrite(Existing: winner);
        }, cancellationToken);
    }

    private static string EncodeChanges(IReadOnlyList<BoundProtectionChange> changes) =>
        JsonSerializer.Serialize(changes.Select(item => new
        {
            action = (int)item.Kind,
            kind = item.Reference.Kind,
            lifecycle = item.Reference.LifecycleId,
            generation = item.Reference.GenerationId,
            operations = item.AllowedOperationNames,
            policy = item.ExpectedPolicy?.Identifier,
            version = item.ExpectedPolicy?.Version,
            result_tail = item.CreationPolicy is { } policy ? Microseconds(policy.ResultTail) : (long?)null,
            duplicate_tail = item.CreationPolicy is { } saved ? Microseconds(saved.DuplicateTail) : (long?)null
        }));
}
