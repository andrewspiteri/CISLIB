using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Messaging.PostgreSql;

public sealed partial class PostgreSqlMessagingStore
{
    // At 16 standard PostgreSQL pages, give completion a fresh prepared statement instead of
    // retaining a sequential scan chosen at first use on a nearly empty processing table.
    // The value changes only the UPDATE alias. No receipt or transaction fact is cached.
    private volatile string growthExpression = "false";
    private static readonly object GrownMarker = new();
    private readonly ConditionalWeakTable<ILocalTransactionContext, object> grownProcessing = new();

    /// <summary>Opt in to separate receipt completion plans if the runtime role can measure the processing heap.</summary>
    /// <param name="connection">Open runtime connection for this store, outside a financial or receipt transaction.</param>
    /// <param name="cancellationToken">Cancels the capability query.</param>
    /// <returns>True when the role can use the size expression. Otherwise both claims and retries use no hint.</returns>
    /// <remarks>Optional. Call during startup with the same database and effective role as all participants.
    /// Drain entered work and repeat before resuming after any role, grant or connection-profile change.
    /// A permission change during execution can abort the transaction. Never retry a failed write in place.
    /// No grant, schema change or transaction is performed. Connection and command failures propagate.</remarks>
    /// <example><code>
    /// await using var runtime = await source.OpenConnectionAsync(token);
    /// bool enabled = await store.ConfigureReceiptPlansAsync(runtime, token);
    /// </code></example>
    public async Task<bool> ConfigureReceiptPlansAsync(DbConnection connection, CancellationToken cancellationToken = default)
    {
        growthExpression = "false";
        ArgumentNullException.ThrowIfNull(connection);
        await using DbCommand command = connection.CreateCommand();
        command.CommandTimeout = settings.CommandTimeoutSeconds;
        command.CommandText = $"""
            SELECT pg_catalog.has_function_privilege('pg_catalog.pg_relation_size(regclass)', 'EXECUTE')
                AND pg_catalog.has_table_privilege('{Processing}'::pg_catalog.regclass, 'SELECT')
            """;
        bool enabled = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
        if (enabled)
        {
            growthExpression = $"pg_catalog.pg_relation_size('{Processing}'::pg_catalog.regclass) >= 131072";
        }

        return enabled;
    }

    /// <summary>Remember a size observation only for this exact participant and store.</summary>
    /// <remarks>The weak key cannot extend owner lifetime. Missing or stale hints have no effect
    /// on the conditional write, including for retries and multiple claims in one transaction.</remarks>
    private void ObserveProcessingSize(ILocalTransactionContext context, bool grown)
    {
        if (grown)
        {
            grownProcessing.GetValue(context, static _ => GrownMarker);
        }
    }

    /// <inheritdoc />
    public Task<MessageProcessingRecord?> ReadProcessingAsync(ILocalTransactionContext context, MessageProcessingKey key,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        return RunAsync(context, async (connection, transaction, token) =>
            (await ReadProcessingRowAsync(connection, transaction, key, false, token).ConfigureAwait(false))?.Record, cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>An original delivery validates the installed schema and owner budget in its unique insert.
    /// A retry still requires the retained row and its independently verified handoff.</remarks>
    public Task<MessageProcessingClaim> ClaimProcessingAsync(ILocalTransactionContext context, MessageProcessingAttempt attempt,
        CancellationToken cancellationToken = default)
    {
        ValidateAttempt(attempt);
        if (attempt.Purpose == MessageRecordPurpose.Application)
        {
            ValidateContext(context);
            return context.UseAdoNetAsync(ClaimAsync, cancellationToken);
        }

        return RunAsync(context, ClaimAsync, cancellationToken);

        async Task<MessageProcessingClaim> ClaimAsync(DbConnection connection, DbTransaction transaction, CancellationToken token)
        {
            ProcessingInsert inserted = default;
            if (attempt.Purpose == MessageRecordPurpose.Application)
            {
                inserted = await InsertClaimAsync(connection, transaction, attempt, token).ConfigureAwait(false);
            }
            if (inserted.Corrupt)
            {
                return new MessageProcessingClaim(MessageClaimDisposition.Corrupt);
            }
            ProcessingRow? row;
            try
            {
                // A new statement snapshot after unique arbitration observes a concurrently committed winner.
                row = inserted.Row ?? await ReadProcessingRowAsync(connection, transaction, attempt.Key, true, token).ConfigureAwait(false);
            }
            catch (InvalidDataException)
            {
                return new MessageProcessingClaim(MessageClaimDisposition.Corrupt);
            }
            if (row is null)
            {
                return new MessageProcessingClaim(MessageClaimDisposition.InvalidOrdinal);
            }
            MessageClaimDisposition? incompatible = CompareAttempt(row.Record, attempt);
            if (incompatible is { } mismatch)
            {
                return new MessageProcessingClaim(mismatch, row.Record);
            }
            if (inserted.Row is not null)
            {
                ObserveProcessingSize(context, inserted.Grown);
                return new MessageProcessingClaim(MessageClaimDisposition.Acquired, row.Record);
            }
            if (row.Record.Disposition == MessageProcessingDisposition.Handled)
            {
                return new MessageProcessingClaim(MessageClaimDisposition.HandledDuplicate, row.Record);
            }
            if (row.Record.Disposition == MessageProcessingDisposition.Terminal)
            {
                return new MessageProcessingClaim(MessageClaimDisposition.Terminal, row.Record);
            }
            if (row.Record.Disposition == MessageProcessingDisposition.RetryScheduled)
            {
                if (attempt.Generation < row.Record.Generation || attempt.DeliveryOrdinal < row.Record.DeliveryOrdinal)
                {
                    return new MessageProcessingClaim(MessageClaimDisposition.RetryScheduled, row.Record);
                }
                if (!MatchesScheduled(row.Record, attempt)
                    || !await VerifyHandoffAsync(connection, transaction, row.Record, attempt.Purpose, token).ConfigureAwait(false))
                {
                    return new MessageProcessingClaim(MessageClaimDisposition.InvalidOrdinal, row.Record);
                }
                await using DbCommand command = Command(connection, transaction, $"""
                    UPDATE {Processing} SET state=0, claim_xid=pg_current_xact_id(), version=version+1, updated_at=clock_timestamp()
                    WHERE {KeyPredicate} AND version=@version AND version<9223372036854775807
                    RETURNING version, {growthExpression}
                    """);
                AddKey(command, attempt.Key);
                Parameter(command, "version", DbType.Int64, row.Record.Version);
                await using (DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false) || reader.GetValue(0) is not long)
                    {
                        return new MessageProcessingClaim(MessageClaimDisposition.Corrupt, row.Record);
                    }

                    ObserveProcessingSize(context, reader.GetBoolean(1));
                }

                return new MessageProcessingClaim(MessageClaimDisposition.Acquired,
                    (await ReadProcessingRowAsync(connection, transaction, attempt.Key, false, token).ConfigureAwait(false))!.Record);
            }
            // Ready must never be committed without successful finalization. A repeated own claim is unsupported too.
            return new MessageProcessingClaim(MessageClaimDisposition.Corrupt, row.Record);
        }
    }

    private readonly record struct ProcessingInsert(ProcessingRow? Row, bool Corrupt, bool Grown = false);

    /// <summary>Claims an original delivery in one command for an established owner on a fresh layout.</summary>
    /// <remarks>Only a missing budget needs initialization. If another transaction creates it first,
    /// initialization checks the winner and a fresh statement rechecks both guards before inserting.</remarks>
    private async Task<ProcessingInsert> InsertClaimAsync(DbConnection connection, DbTransaction transaction,
        MessageProcessingAttempt attempt, CancellationToken token)
    {
        ProcessingInsert? claim = await TryInsertClaimAsync(connection, transaction, attempt, token).ConfigureAwait(false);
        if (claim.HasValue)
        {
            return claim.Value;
        }

        await InitializeBudgetAsync(connection, transaction, attempt.Key.Application, attempt.Key.Environment, token).ConfigureAwait(false);
        return await TryInsertClaimAsync(connection, transaction, attempt, token).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Messaging storage capacity mode differs from the owner's immutable deployed mode.");
    }

    /// <summary>Returns null for an absent budget, an empty result for a unique conflict, or the actual inserted row.</summary>
    /// <remarks>A conflicting winner must be read in a new statement snapshot. Only an inserted row consumes capacity.</remarks>
    private async Task<ProcessingInsert?> TryInsertClaimAsync(DbConnection connection, DbTransaction transaction,
        MessageProcessingAttempt attempt, CancellationToken token)
    {
        bool inserted = false;
        try
        {
            string projection = $"""
                {ProcessingColumns}, ({KeyPredicate} AND state=0 AND version=1 AND claim_xid=pg_current_xact_id()
                    AND ordinal=@ordinal AND generation=@generation AND envelope IS NOT NULL
                    AND handoff_id IS NULL AND reply_id IS NULL)
                """;
            const string guard = "FROM deployment WHERE installed=@schema_version AND matches";
            await using DbCommand command = Command(connection, transaction, $"""
                WITH deployment AS MATERIALIZED
                (
                    SELECT {InlineVersionSql} AS installed,
                        (SELECT maximum_bytes IS NOT DISTINCT FROM @maximum FROM {Budget}
                         WHERE application=@application AND environment=@environment) AS matches
                ), claimed AS
                (
                    {ProcessingInsertSql(projection, guard)}
                )
                SELECT claimed.*, deployment.installed, deployment.matches,
                    CASE WHEN claimed.version IS NOT NULL
                        THEN {growthExpression}
                        ELSE false END
                FROM deployment LEFT JOIN claimed ON true
                """);
            BindProcessingInsert(command, attempt);
            Parameter(command, "maximum", DbType.Int64, settings.MaximumRetainedEnvelopeBytes);
            await using DbDataReader reader = await ExecuteContractReaderAsync(connection, transaction, command, 15, token).ConfigureAwait(false);
            if (reader.IsDBNull(16))
            {
                return null;
            }
            if (!reader.GetBoolean(16))
            {
                throw new InvalidOperationException("Messaging storage capacity mode differs from the owner's immutable deployed mode.");
            }
            if (reader.IsDBNull(0))
            {
                return default(ProcessingInsert);
            }

            inserted = true;
            if (!reader.GetBoolean(14))
            {
                return new(null, true);
            }
            try
            {
                return new(DecodeProcessingRow(reader, attempt.Key), false, reader.GetBoolean(17));
            }
            catch (InvalidDataException)
            {
                return new(null, true);
            }
        }
        finally
        {
            // Charge an actual insert after the reader closes, including a corrupt returned row.
            if (inserted)
            {
                await AccountAsync(connection, transaction, attempt.Key.Application, attempt.Key.Environment, attempt.Message.Length, token).ConfigureAwait(false);
            }
        }
    }

    private async Task<bool> InsertProcessingAsync(DbConnection connection, DbTransaction transaction,
        MessageProcessingAttempt attempt, CancellationToken token)
    {
        await using DbCommand command = Command(connection, transaction, ProcessingInsertSql("true"));
        BindProcessingInsert(command, attempt);
        bool inserted = await command.ExecuteScalarAsync(token).ConfigureAwait(false) is true;
        if (inserted)
        {
            await AccountAsync(connection, transaction, attempt.Key.Application, attempt.Key.Environment, attempt.Message.Length, token).ConfigureAwait(false);
        }
        return inserted;
    }

    private string ProcessingInsertSql(string returning, string guard = "")
        => $"""
            INSERT INTO {Processing}
                (record_id,application,environment,subscription,message_id,digest,envelope,provenance,operation_binding,ordinal,generation,
                 protection_retention_micros,terminal_retention_micros,payload_retention_micros,redrive_horizon_micros,delivery_horizon_micros)
            SELECT @id,@application,@environment,@subscription,@message,@digest,@envelope,@provenance,@binding,@ordinal,@generation,
                @protection,@terminal,@payload_retention,@redrive_horizon,@delivery_horizon
            {guard}
            ON CONFLICT (application,environment,subscription,message_id) DO NOTHING RETURNING {returning}
            """;

    private void BindProcessingInsert(DbCommand command, MessageProcessingAttempt attempt)
    {
        AddKey(command, attempt.Key);
        Parameter(command, "id", DbType.Guid, Guid.NewGuid());
        Parameter(command, "digest", DbType.Binary, attempt.Message.Digest.CopyBytes());
        Parameter(command, "envelope", DbType.Binary, NativeBody(attempt.Message));
        Parameter(command, "provenance", DbType.String, Json(attempt.Provenance));
        Parameter(command, "binding", DbType.String, attempt.OperationBinding is null ? null : Json(attempt.OperationBinding));
        Parameter(command, "ordinal", DbType.Int32, attempt.DeliveryOrdinal);
        Parameter(command, "generation", DbType.Int32, attempt.Generation);
        Parameter(command, "protection", DbType.Int64, settings.Retention.InboxProtectionRetention is { } protection ? Microseconds(protection) : null);
        Parameter(command, "terminal", DbType.Int64, settings.Retention.TerminalRetention is { } terminal ? Microseconds(terminal) : null);
        Parameter(command, "payload_retention", DbType.Int64, settings.Retention.PublishedPayloadRetention is { } payload ? Microseconds(payload) : null);
        Parameter(command, "redrive_horizon", DbType.Int64, settings.Retention.SupportedRedriveHorizon is { } redrive ? Microseconds(redrive) : null);
        Parameter(command, "delivery_horizon", DbType.Int64, settings.Retention.MaximumDeliveryAge is { } delivery ? Microseconds(delivery) : null);
    }

    private static MessageClaimDisposition? CompareAttempt(MessageProcessingRecord record, MessageProcessingAttempt attempt)
    {
        if (!record.Digest.Equals(attempt.Message.Digest))
        {
            return MessageClaimDisposition.ContentConflict;
        }
        if (!SameEvidence(record, attempt))
        {
            return MessageClaimDisposition.ProvenanceConflict;
        }
        if (attempt.Generation > record.Generation || attempt.Generation == record.Generation && attempt.DeliveryOrdinal > record.DeliveryOrdinal)
        {
            return MessageClaimDisposition.InvalidOrdinal;
        }
        return null;
    }

    private static bool MatchesScheduled(MessageProcessingRecord record, MessageProcessingAttempt attempt)
        => record.Generation == attempt.Generation && record.DeliveryOrdinal == attempt.DeliveryOrdinal
            && record.HandoffRecordId == attempt.HandoffRecordId
            && attempt.Purpose is MessageRecordPurpose.Retry or MessageRecordPurpose.Redrive;

    private async Task<bool> VerifyHandoffAsync(DbConnection connection, DbTransaction transaction,
        MessageProcessingRecord record, MessageRecordPurpose purpose, CancellationToken token)
    {
        await using DbCommand command = Command(connection, transaction, $"""
            SELECT true FROM {Outbox} WHERE record_id=@id AND application=@application AND environment=@environment
                AND processing_application=@application AND processing_environment=@environment AND subscription=@subscription
                AND original_message_id=@message AND message_id=@message AND purpose=@purpose AND ordinal=@ordinal
                AND generation=@generation AND digest=@digest AND provenance=@provenance AND target_subscription=@subscription
            """);
        AddKey(command, record.Key);
        Parameter(command, "id", DbType.Guid, record.HandoffRecordId);
        Parameter(command, "purpose", DbType.Int16, (short)purpose);
        Parameter(command, "ordinal", DbType.Int32, record.DeliveryOrdinal);
        Parameter(command, "generation", DbType.Int32, record.Generation);
        Parameter(command, "digest", DbType.Binary, record.Digest.CopyBytes());
        Parameter(command, "provenance", DbType.String, Json(record.Provenance));
        return await command.ExecuteScalarAsync(token).ConfigureAwait(false) is true;
    }

    /// <inheritdoc />
    public Task<bool> CompleteProcessingAsync(ILocalTransactionContext context, MessageProcessingCompletion completion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(completion);
        ArgumentNullException.ThrowIfNull(completion.Key);
        if (completion.ExpectedVersion < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(completion.ExpectedVersion));
        }
        MessageText.Range(completion.ExpectedOrdinal, 1, 32, nameof(completion.ExpectedOrdinal));
        MessageText.Range(completion.Generation, 0, int.MaxValue, nameof(completion.Generation));
        if (completion.ReplyRecordId is { } reply)
        {
            MessageText.Id(reply, nameof(completion.ReplyRecordId));
        }
        ValidateBinding(completion.Key, completion.OperationBinding);
        ValidateContext(context);
        return context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            // Different command texts partition the connection's statement cache. Both use the same
            // predicates, return contract and single UPDATE, even if the table shrinks or a hint is absent.
            string alias = grownProcessing.TryGetValue(context, out _) ? " AS grown_receipt" : string.Empty;
            await using DbCommand command = Command(connection, transaction, $"""
                WITH installed AS MATERIALIZED
                (
                    SELECT {InlineVersionSql} AS version
                ), completed AS
                (
                    UPDATE {Processing}{alias} SET state=1, reply_id=@reply, version=version+1, updated_at=clock_timestamp(),
                        payload_expires=CASE WHEN payload_retention_micros IS NULL THEN NULL
                            ELSE clock_timestamp()+payload_retention_micros*INTERVAL '1 microsecond' END,
                        protection_expires=CASE WHEN protection_retention_micros IS NULL THEN NULL
                            ELSE clock_timestamp()+protection_retention_micros*INTERVAL '1 microsecond' END
                    WHERE {KeyPredicate} AND state=0 AND claim_xid=pg_current_xact_id() AND version=@version
                        AND version<9223372036854775807 AND ordinal=@ordinal AND generation=@generation
                        AND operation_binding IS NOT DISTINCT FROM @binding
                        AND EXISTS (SELECT 1 FROM installed WHERE version=@schema_version)
                        AND (@reply IS NULL OR EXISTS(SELECT 1 FROM {Outbox} AS reply WHERE reply.record_id=@reply AND reply.purpose=3
                            AND reply.processing_application=@application AND reply.processing_environment=@environment
                            AND reply.application=@application AND reply.environment=@environment AND reply.staged_xid=pg_current_xact_id()
                            AND reply.subscription=@subscription AND reply.original_message_id=@message AND reply.reply_to_message_id=@message
                            AND reply.ordinal=@ordinal AND reply.generation=@generation AND reply.rejection_id IS NULL))
                    RETURNING true AS secured
                )
                SELECT installed.version, completed.secured FROM installed LEFT JOIN completed ON true
                """);
            AddKey(command, completion.Key);
            Parameter(command, "reply", DbType.Guid, completion.ReplyRecordId);
            Parameter(command, "version", DbType.Int64, completion.ExpectedVersion);
            Parameter(command, "ordinal", DbType.Int32, completion.ExpectedOrdinal);
            Parameter(command, "generation", DbType.Int32, completion.Generation);
            Parameter(command, "binding", DbType.String, completion.OperationBinding is null ? null : Json(completion.OperationBinding));
            await using DbDataReader reader = await ExecuteContractReaderAsync(connection, transaction, command, 0, token).ConfigureAwait(false);
            return !reader.IsDBNull(1) && reader.GetBoolean(1);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<MessageDispositionResult> SecureDispositionAsync(ILocalTransactionContext context, MessageDispositionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateAttempt(request.Attempt);
        ValidateOutgoing(request.Handoff);
        MessageText.Code(request.SafeCode, nameof(request.SafeCode));
        MessageProcessingAttempt attempt = request.Attempt;
        bool retry = request.Disposition == MessageProcessingDisposition.RetryScheduled;
        if (request.Disposition is not (MessageProcessingDisposition.RetryScheduled or MessageProcessingDisposition.Terminal)
            || request.Handoff.Purpose != (retry ? MessageRecordPurpose.Retry : MessageRecordPurpose.Terminal)
            || request.Handoff.ProcessingKey != attempt.Key || !request.Handoff.Message.Digest.Equals(attempt.Message.Digest)
            || request.Handoff.OriginalProvenance != attempt.Provenance || request.Handoff.Generation != attempt.Generation
            || request.Handoff.DeliveryOrdinal != (retry ? attempt.DeliveryOrdinal + 1 : attempt.DeliveryOrdinal))
        {
            throw new ArgumentException("The failed attempt and its one targeted handoff must agree.", nameof(request));
        }
        return RunAsync(context, async (connection, transaction, token) =>
        {
            await InitializeBudgetAsync(connection, transaction, attempt.Key.Application, attempt.Key.Environment, token).ConfigureAwait(false);
            bool inserted = attempt.Purpose == MessageRecordPurpose.Application
                && await InsertProcessingAsync(connection, transaction, attempt, token).ConfigureAwait(false);
            ProcessingRow? row = await ReadProcessingRowAsync(connection, transaction, attempt.Key, true, token).ConfigureAwait(false);
            if (row is null)
            {
                return new MessageDispositionResult(MessageDispositionResultKind.InvalidOrdinal);
            }
            MessageClaimDisposition? mismatch = CompareAttempt(row.Record, attempt);
            if (mismatch is MessageClaimDisposition.ContentConflict or MessageClaimDisposition.ProvenanceConflict)
            {
                return new MessageDispositionResult(mismatch == MessageClaimDisposition.ContentConflict
                    ? MessageDispositionResultKind.ContentConflict : MessageDispositionResultKind.ProvenanceConflict, row.Record);
            }
            if (mismatch == MessageClaimDisposition.InvalidOrdinal)
            {
                return new MessageDispositionResult(MessageDispositionResultKind.InvalidOrdinal, row.Record);
            }
            if (row.Record.Disposition == MessageProcessingDisposition.Handled)
            {
                return new MessageDispositionResult(MessageDispositionResultKind.AlreadyHandled, row.Record, row.Record.ReplyRecordId);
            }
            if (attempt.Generation < row.Record.Generation || attempt.DeliveryOrdinal < row.Record.DeliveryOrdinal
                || row.Record.Disposition == MessageProcessingDisposition.Terminal)
            {
                return new MessageDispositionResult(MessageDispositionResultKind.AlreadySecured, row.Record, row.Record.HandoffRecordId);
            }
            bool matchingRetry = row.Record.Disposition == MessageProcessingDisposition.RetryScheduled && MatchesScheduled(row.Record, attempt)
                && await VerifyHandoffAsync(connection, transaction, row.Record, attempt.Purpose, token).ConfigureAwait(false);
            if (mismatch is not null || !inserted && !matchingRetry)
            {
                return new MessageDispositionResult(MessageDispositionResultKind.InvalidOrdinal, row.Record);
            }
            await InsertOutgoingAsync(connection, transaction, request.Handoff, token).ConfigureAwait(false);
            await using DbCommand update = Command(connection, transaction, $"""
                UPDATE {Processing} SET state=@state, ordinal=@ordinal, handoff_id=@handoff, safe_code=@code,
                    version=version+1, updated_at=clock_timestamp(),claim_xid=pg_current_xact_id(),reply_id=NULL,
                    payload_expires=CASE WHEN @state=3 AND payload_retention_micros IS NOT NULL
                        THEN clock_timestamp()+payload_retention_micros*INTERVAL '1 microsecond' ELSE NULL END,
                    terminal_expires=CASE WHEN @state=3 AND terminal_retention_micros IS NOT NULL
                        THEN clock_timestamp()+terminal_retention_micros*INTERVAL '1 microsecond' ELSE terminal_expires END
                WHERE {KeyPredicate} AND version=@version AND version<9223372036854775807 RETURNING true
                """);
            AddKey(update, attempt.Key);
            Parameter(update, "state", DbType.Int16, (short)request.Disposition);
            Parameter(update, "ordinal", DbType.Int32, request.Handoff.DeliveryOrdinal);
            Parameter(update, "handoff", DbType.Guid, request.Handoff.RecordId);
            Parameter(update, "code", DbType.String, request.SafeCode);
            Parameter(update, "version", DbType.Int64, row.Record.Version);
            if (await update.ExecuteScalarAsync(token).ConfigureAwait(false) is not true)
            {
                throw new InvalidDataException("The locked messaging disposition could not be finalized.");
            }
            MessageProcessingRecord current = (await ReadProcessingRowAsync(connection, transaction, attempt.Key, false, token).ConfigureAwait(false))!.Record;
            return new MessageDispositionResult(MessageDispositionResultKind.Secured, current, request.Handoff.RecordId);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task RecordRejectionAsync(ILocalTransactionContext context, MessageRejection rejection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rejection);
        MessageText.Id(rejection.RejectionId, nameof(rejection.RejectionId));
        ValidateOwner(rejection.Application, rejection.Environment);
        MessageText.Alias(rejection.Subscription, nameof(rejection.Subscription));
        MessageText.Code(rejection.SafeCode, nameof(rejection.SafeCode));
        ArgumentNullException.ThrowIfNull(rejection.Message);
        ValidateOutgoing(rejection.Quarantine);
        if (rejection.Quarantine.Purpose != MessageRecordPurpose.Rejection
            || rejection.Quarantine.Application != rejection.Application || rejection.Quarantine.Environment != rejection.Environment
            || rejection.Quarantine.TargetSubscription != rejection.Subscription
            || !rejection.Quarantine.Message.Digest.Equals(rejection.Message.Digest))
        {
            throw new ArgumentException("The separate rejection and quarantine handoff must agree.", nameof(rejection));
        }
        return RunAsync(context, async (connection, transaction, token) =>
        {
            await InitializeBudgetAsync(connection, transaction, rejection.Application, rejection.Environment, token).ConfigureAwait(false);
            await InsertOutgoingAsync(connection, transaction, rejection.Quarantine, token).ConfigureAwait(false);
            await using DbCommand command = Command(connection, transaction, $"""
                INSERT INTO {Rejections}(record_id,application,environment,subscription,message_id,digest,provenance,handoff_id,safe_code,terminal_expires)
                VALUES (@id,@application,@environment,@subscription,@message,@digest,@provenance,@handoff,@code,
                    CASE WHEN @terminal::bigint IS NULL THEN NULL ELSE clock_timestamp()+@terminal*INTERVAL '1 microsecond' END)
                """);
            AddOwner(command, rejection.Application, rejection.Environment);
            Parameter(command, "id", DbType.Guid, rejection.RejectionId);
            Parameter(command, "subscription", DbType.String, rejection.Subscription);
            Parameter(command, "message", DbType.Guid, rejection.Message.Envelope.MessageId);
            Parameter(command, "digest", DbType.Binary, rejection.Message.Digest.CopyBytes());
            Parameter(command, "provenance", DbType.String, rejection.Provenance is null ? null : Json(rejection.Provenance));
            Parameter(command, "handoff", DbType.Guid, rejection.Quarantine.RecordId);
            Parameter(command, "code", DbType.String, rejection.SafeCode);
            Parameter(command, "terminal", DbType.Int64, settings.Retention.TerminalRetention is { } terminal ? Microseconds(terminal) : null);
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }
}
