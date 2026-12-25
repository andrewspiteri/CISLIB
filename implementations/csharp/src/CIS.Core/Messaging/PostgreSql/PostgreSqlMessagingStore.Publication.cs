using System.Data;
using System.Data.Common;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Messaging.PostgreSql;

public sealed partial class PostgreSqlMessagingStore
{
    /// <inheritdoc />
    public async Task<MessageStageReceipt> StageAsync(ILocalTransactionContext context, MessageOutgoingRecord record, CancellationToken cancellationToken = default)
    {
        ValidateContext(context);
        try
        {
            ValidateOutgoing(record);
            MessageDeliveryExpiryBinding? binding = DeliveryExpiryBindings.FirstOrDefault(candidate =>
                candidate.Application == record.Application && candidate.Environment == record.Environment
                && candidate.RouteAlias == record.Destination.RouteAlias);
            if (binding is not null)
            {
                MessageDeliveryExpiryBinding.ValidateSelectedRecord(record, binding);
            }

            MessageDeliveryExpiry? expiry;
            if (record.Purpose == MessageRecordPurpose.Reply)
            {
                // A reply must first establish its native processing/rejection anchor.
                expiry = await RunAsync(context, async (connection, transaction, token) =>
                {
                    await InitializeBudgetAsync(connection, transaction, record.Application, record.Environment, token).ConfigureAwait(false);
                    return await InsertOutgoingAsync(connection, transaction, record, token, binding).ConfigureAwait(false);
                }, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                expiry = await context.UseAdoNetAsync((connection, transaction, token) =>
                    InsertOutgoingAsync(connection, transaction, record, token, binding, inline: true), cancellationToken).ConfigureAwait(false);
            }

            return new(record.RecordId, record.Message.Envelope.MessageId, context.DatabaseName,
                record.Application, record.Environment, record.Message.Digest)
            {
                DeliveryExpiry = expiry
            };
        }
        catch
        {
            try
            {
                context.MarkRollbackOnly(cancellationToken.IsCancellationRequested ? "messaging.stage_cancelled" : "messaging.stage_failed");
            }
            catch (InvalidOperationException)
            {
                // A concurrently completed/misused owner must not replace the original staging fault.
            }
            throw;
        }
    }

    private async Task<MessageDeliveryExpiry?> InsertOutgoingAsync(DbConnection connection, DbTransaction transaction, MessageOutgoingRecord record,
        CancellationToken token, MessageDeliveryExpiryBinding? binding = null, bool inline = false)
    {
        if (record.Purpose == MessageRecordPurpose.Reply)
        {
            await ValidateReplyAnchorAsync(connection, transaction, record, token).ConfigureAwait(false);
        }
        if (!inline)
        {
            await AccountAsync(connection, transaction, record.Application, record.Environment, record.Message.Length, token).ConfigureAwait(false);
        }

        const string ordinaryValues = """
            @id, @application, @environment, @message, @route, @target_subscription, @reply_application, @reply_environment, @reply_endpoint,
            @purpose, @digest, @envelope, @length, @processing_application, @processing_environment, @subscription, @original,
            @ordinal, @generation, @provenance,
            """;
        string expiryColumnNames = binding is null ? "" : """
            ,created_at,updated_at,expiry_policy_id,expiry_policy_version,expiry_policy_fingerprint,expiry_configuration_revision,
            expiry_store_alias,expiry_contract_name,expiry_contract_version,expiry_window_micros,expiry_deadline,
            expiry_metadata_micros,expiry_metadata_deadline
            """;
        string source = inline ? "FROM admitted" : "";
        string values = binding is null
            ? $"SELECT {ordinaryValues} clock_timestamp()+@delay::bigint*INTERVAL '1 microsecond',@code,@retention,@rejection,@reply_to {source} RETURNING true AS staged"
            : $"""
                SELECT {ordinaryValues} deadlines.recorded_at+@delay::bigint*INTERVAL '1 microsecond',@code,NULL,@rejection,@reply_to,
                    deadlines.recorded_at,deadlines.recorded_at,@policy,@policy_version,@fingerprint,@revision,@store,@contract,@contract_version,
                    @window,deadlines.deadline,@metadata,deadlines.deadline+@metadata::bigint*INTERVAL '1 microsecond'
                FROM
                (
                    SELECT observed.recorded_at,observed.recorded_at+@window::bigint*INTERVAL '1 microsecond' AS deadline
                    FROM (SELECT clock_timestamp() AS recorded_at {source}) AS observed
                ) AS deadlines
                RETURNING true AS staged,created_at,expiry_deadline,expiry_metadata_deadline
                """;
        string insert = $"""
            INSERT INTO {Outbox}
                (record_id, application, environment, message_id, route_alias, target_subscription, reply_application, reply_environment, reply_endpoint,
                 purpose, digest, envelope, encoded_length, processing_application, processing_environment, subscription, original_message_id,
                 ordinal, generation, provenance, eligible_at, safe_code, payload_retention_micros, rejection_id, reply_to_message_id{expiryColumnNames})
            {values}
            """;
        await using DbCommand command = Command(connection, transaction, inline ? StageSql(insert) : insert);
        AddOwner(command, record.Application, record.Environment);
        Parameter(command, "id", DbType.Guid, record.RecordId);
        Parameter(command, "message", DbType.Guid, record.Message.Envelope.MessageId);
        Parameter(command, "route", DbType.String, record.Destination.RouteAlias);
        Parameter(command, "target_subscription", DbType.String, record.TargetSubscription ?? record.ProcessingKey?.Subscription);
        Parameter(command, "reply_application", DbType.String, record.Destination.ReplyRoute?.Application);
        Parameter(command, "reply_environment", DbType.String, record.Destination.ReplyRoute?.Environment);
        Parameter(command, "reply_endpoint", DbType.Guid, record.Destination.ReplyRoute?.EndpointId);
        Parameter(command, "purpose", DbType.Int16, (short)record.Purpose);
        Parameter(command, "digest", DbType.Binary, record.Message.Digest.CopyBytes());
        Parameter(command, "envelope", DbType.Binary, NativeBody(record.Message));
        Parameter(command, "length", DbType.Int32, record.Message.Length);
        Parameter(command, "processing_application", DbType.String, record.ProcessingKey?.Application);
        Parameter(command, "processing_environment", DbType.String, record.ProcessingKey?.Environment);
        Parameter(command, "subscription", DbType.String, record.ProcessingKey?.Subscription);
        Parameter(command, "original", DbType.Guid, record.ProcessingKey?.MessageId);
        Parameter(command, "rejection", DbType.Guid, record.RejectionId);
        Parameter(command, "reply_to", DbType.Guid,
            record.Purpose == MessageRecordPurpose.Reply ? record.Message.Envelope.InReplyToMessageId : null);
        Parameter(command, "ordinal", DbType.Int32, record.DeliveryOrdinal);
        Parameter(command, "generation", DbType.Int32, record.Generation);
        Parameter(command, "provenance", DbType.String, record.OriginalProvenance is null ? null : Json(record.OriginalProvenance));
        Parameter(command, "delay", DbType.Int64, Microseconds(record.Delay));
        Parameter(command, "code", DbType.String, record.DiagnosticCode);
        AddLifetime(command, binding);
        if (inline)
        {
            return await ExecuteStageAsync(command, connection, transaction, record, binding, token).ConfigureAwait(false);
        }

        await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
        {
            throw new InvalidOperationException("The outgoing responsibility was not inserted.");
        }

        return binding is null ? null : ReadLifetime(reader, binding, 1);
    }

    private void AddLifetime(DbCommand command, MessageDeliveryExpiryBinding? binding)
    {
        if (binding is null)
        {
            Parameter(command, "retention", DbType.Int64,
                settings.Retention.PublishedPayloadRetention is { } retention ? Microseconds(retention) : null);
            return;
        }

        MessageDeliveryExpiryPolicy policy = binding.Policy;
        Parameter(command, "policy", DbType.String, policy.PolicyId);
        Parameter(command, "policy_version", DbType.Int32, policy.PolicyVersion);
        Parameter(command, "fingerprint", DbType.Binary, policy.Fingerprint.CopyBytes());
        Parameter(command, "revision", DbType.String, binding.ConfigurationRevision);
        Parameter(command, "store", DbType.String, binding.StoreAlias);
        Parameter(command, "contract", DbType.String, binding.Contract.Name);
        Parameter(command, "contract_version", DbType.Int32, binding.Contract.Version);
        Parameter(command, "window", DbType.Int64, policy.WindowMicroseconds);
        Parameter(command, "metadata", DbType.Int64, policy.MetadataMicroseconds);
    }

    internal static MessageDeliveryExpiry ReadLifetime(DbDataReader reader, MessageDeliveryExpiryBinding binding, int offset)
    {
        MessageDeliveryExpiryPolicy policy = binding.Policy;
        return new MessageDeliveryExpiry(policy.PolicyId, policy.PolicyVersion, policy.Fingerprint, binding.ConfigurationRevision,
            policy.Window, policy.ExpiryMetadataRetention, Time(reader, offset), Time(reader, offset + 1), ExpiryTime(reader, offset + 2))
        {
            StoreAlias = binding.StoreAlias,
            Contract = binding.Contract
        };
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<MessageReservation>> ReserveAsync(ILocalTransactionContext context, MessageReservationRequest request,
        CancellationToken cancellationToken = default) => ReserveCoreAsync(context, request, includeFinite: false, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<MessageReservation>> ReserveForPublicationAsync(ILocalTransactionContext context, MessageReservationRequest request,
        CancellationToken cancellationToken = default)
    {
        RequireDeliveryExpiry();
        return ReserveCoreAsync(context, request, includeFinite: true, cancellationToken);
    }

    private Task<IReadOnlyList<MessageReservation>> ReserveCoreAsync(ILocalTransactionContext context, MessageReservationRequest request,
        bool includeFinite, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateOwner(request.Application, request.Environment);
        MessageText.Id(request.Owner, nameof(request.Owner));
        MessageText.Range(request.MaximumRecords, 1, 32, nameof(request.MaximumRecords));
        if (includeFinite && request.StoreAlias is { } storeAlias)
        {
            MessageText.Alias(storeAlias, nameof(request.StoreAlias));
        }

        TimeSpan duration = MessageText.Duration(request.Duration ?? TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(1), TimeSpan.FromMinutes(15), nameof(request.Duration));
        return RunAsync<IReadOnlyList<MessageReservation>>(context, async (connection, transaction, expiryInstalled, token) =>
        {
            string finiteSelection = !expiryInstalled ? "" : includeFinite
                ? """
                    AND (expiry_policy_id IS NULL OR (expiry_recorded_at IS NULL AND NOT expiry_confirmation_observed
                        AND clock_timestamp()<expiry_deadline AND (@expiry_store::text IS NULL OR expiry_store_alias=@expiry_store)))
                    """
                : "AND expiry_policy_id IS NULL";
            const string leaseDuration = "@duration::bigint*INTERVAL '1 microsecond'";
            string lease = !includeFinite ? "clock_timestamp()+" + leaseDuration
                : $"LEAST(observation.observed_at+{leaseDuration},COALESCE(outgoing.expiry_deadline,'infinity'::timestamptz))";
            string observed = includeFinite ? "observation.observed_at" : "clock_timestamp()";
            string observation = includeFinite ? """
                , observation AS MATERIALIZED
                (
                    SELECT clock_timestamp() AS observed_at FROM (SELECT count(*) AS locked FROM selected) AS acquired WHERE acquired.locked>0
                )
                """ : "";
            string source = includeFinite ? "selected CROSS JOIN observation" : "selected";
            string stillEligible = includeFinite
                ? "AND (outgoing.expiry_policy_id IS NULL OR observation.observed_at<outgoing.expiry_deadline)"
                : "";
            string expiryFields = includeFinite
                ? $",{DeliveryExpiryColumns("outgoing")}"
                : "";
            string displacedEvidence = includeFinite ? """
                ,expiry_uncertainty_observed=outgoing.expiry_uncertainty_observed
                    OR (outgoing.expiry_policy_id IS NOT NULL AND outgoing.state=1
                        AND outgoing.expiry_admission_sequence>0 AND outgoing.expiry_last_outcome_at IS NULL)
                """ : "";
            await using DbCommand command = Command(connection, transaction, $"""
                WITH selected AS MATERIALIZED
                (
                    SELECT record_id FROM {Outbox}
                    WHERE application=@application AND environment=@environment AND envelope IS NOT NULL
                        AND (state=0 AND eligible_at<=clock_timestamp() OR state=1 AND reserved_until<=clock_timestamp())
                        AND reservation_version<9223372036854775807
                        {finiteSelection}
                    ORDER BY eligible_at, record_id FOR UPDATE SKIP LOCKED LIMIT @maximum
                ) {observation}
                UPDATE {Outbox} AS outgoing SET state=1, reservation_owner=@owner,
                    reservation_version=outgoing.reservation_version+1, reserved_until={lease},
                    attempts=LEAST(outgoing.attempts::bigint+1,2147483647)::integer, updated_at={observed}
                    {displacedEvidence}
                FROM {source} WHERE outgoing.record_id=selected.record_id {stillEligible}
                RETURNING outgoing.record_id,outgoing.message_id,outgoing.route_alias,outgoing.reply_application,outgoing.reply_environment,outgoing.reply_endpoint,
                    outgoing.purpose,outgoing.ordinal,outgoing.generation,outgoing.processing_application,outgoing.processing_environment,outgoing.subscription,outgoing.original_message_id,
                    outgoing.digest,outgoing.encoded_length,outgoing.reservation_version,outgoing.reserved_until,outgoing.created_at,outgoing.attempts,
                    outgoing.safe_code,outgoing.target_subscription{expiryFields}
                """);
            AddOwner(command, request.Application, request.Environment);
            Parameter(command, "owner", DbType.Guid, request.Owner);
            Parameter(command, "maximum", DbType.Int32, request.MaximumRecords);
            Parameter(command, "duration", DbType.Int64, Microseconds(duration));
            if (includeFinite)
            {
                Parameter(command, "expiry_store", DbType.String, request.StoreAlias ?? DeliveryExpiryBindings.FirstOrDefault()?.StoreAlias);
            }

            var result = new List<MessageReservation>();
            await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
            while (await reader.ReadAsync(token).ConfigureAwait(false))
            {
                MessageReplyRoute? reply = reader.IsDBNull(3) ? null : new(reader.GetString(3), reader.GetString(4), reader.GetGuid(5));
                MessageProcessingKey? processing = reader.IsDBNull(9) ? null : new(reader.GetString(9), reader.GetString(10), reader.GetString(11), reader.GetGuid(12));
                result.Add(new(reader.GetGuid(0), reader.GetGuid(1), request.Application, request.Environment,
                    new(reader.GetString(2), reply), (MessageRecordPurpose)reader.GetInt16(6), reader.GetInt32(7), reader.GetInt32(8), processing,
                    new(reader.GetFieldValue<byte[]>(13)), reader.GetInt32(14), request.Owner, reader.GetInt64(15), Time(reader, 16), Time(reader, 17),
                    reader.GetInt32(18), NullableText(reader, 19), NullableText(reader, 20))
                {
                    DeliveryExpiry = includeFinite ? ReadDeliveryExpiry(reader, 21) : null
                });
            }
            return result.AsReadOnly();
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<EncodedMessage?> ReadReservedMessageAsync(ILocalTransactionContext context, MessageReservation reservation,
        CancellationToken cancellationToken = default)
    {
        ValidateReservation(reservation);
        return RunAsync(context, async (connection, transaction, expiryInstalled, token) =>
        {
            string legacyOnly = expiryInstalled ? "AND expiry_policy_id IS NULL" : "";
            EncodedMessage? message = await ReadEncodedAsync(connection, transaction, $"""
                SELECT encoded_length,envelope FROM {Outbox}
                WHERE record_id=@id AND application=@application AND environment=@environment
                    AND state=1 AND reservation_owner=@owner AND reservation_version=@version AND reserved_until>clock_timestamp()
                    {legacyOnly}
                """, command => AddFence(command, reservation), token).ConfigureAwait(false);
            if (message is not null && (message.Length != reservation.EncodedLength || !message.Digest.Equals(reservation.Digest)
                || message.Envelope.MessageId != reservation.MessageId))
            {
                throw new InvalidDataException("Retained messaging body does not match its reservation metadata.");
            }
            return message;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> RecordPublicationAsync(ILocalTransactionContext context, MessagePublicationUpdate update,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        ValidateReservation(update.Reservation);
        ArgumentNullException.ThrowIfNull(update.Result);
        MessageText.Duration(update.RetryDelay, TimeSpan.Zero, TimeSpan.FromSeconds(60), nameof(update.RetryDelay));
        bool expiredReply = update.Result.Failure == MessagePublicationFailure.ReplyDestinationExpired;
        if (expiredReply && update.Reservation.Purpose != MessageRecordPurpose.Reply)
        {
            throw new ArgumentException("Only an explicitly classified obsolete reply destination can retire outgoing responsibility.", nameof(update));
        }
        short state = update.Result.Disposition == MessagePublicationDisposition.Confirmed ? (short)MessageOutboxState.Published
            : update.Result.Failure is MessagePublicationFailure.Unroutable or MessagePublicationFailure.Configuration or MessagePublicationFailure.ReplyDestinationExpired
                ? (short)MessageOutboxState.Blocked : (short)MessageOutboxState.Pending;
        return RunAsync(context, async (connection, transaction, expiryInstalled, token) =>
        {
            string legacyOnly = expiryInstalled ? "AND expiry_policy_id IS NULL" : "";
            await using DbCommand command = Command(connection, transaction, $"""
                UPDATE {Outbox} SET state=@state, reply_expired=@expired, reservation_owner=NULL, reserved_until=NULL,
                    published_at=CASE WHEN @state=2 THEN clock_timestamp() ELSE published_at END,
                    payload_expires=CASE WHEN (@state=2 OR @expired) AND payload_retention_micros IS NOT NULL
                        THEN clock_timestamp()+payload_retention_micros*INTERVAL '1 microsecond' ELSE payload_expires END,
                    eligible_at=clock_timestamp()+@delay::bigint*INTERVAL '1 microsecond', updated_at=clock_timestamp(),
                    safe_code=CASE WHEN @expired THEN 'messaging.reply_destination_expired' ELSE @code END
                WHERE record_id=@id AND application=@application AND environment=@environment AND state=1
                    AND reservation_owner=@owner AND reservation_version=@version AND reserved_until>clock_timestamp()
                    AND (NOT @expired OR purpose=3)
                    {legacyOnly}
                RETURNING true
                """);
            AddFence(command, update.Reservation);
            Parameter(command, "state", DbType.Int16, state);
            Parameter(command, "expired", DbType.Boolean, expiredReply);
            Parameter(command, "delay", DbType.Int64, Microseconds(update.RetryDelay));
            Parameter(command, "code", DbType.String, update.Result.SafeCode);
            return await command.ExecuteScalarAsync(token).ConfigureAwait(false) is true;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<MessageSubmissionObservation> ReadSubmissionAsync(ILocalTransactionContext context, MessageStageReceipt receipt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        MessageText.Id(receipt.RecordId, nameof(receipt.RecordId));
        MessageText.Id(receipt.MessageId, nameof(receipt.MessageId));
        ArgumentNullException.ThrowIfNull(receipt.Digest);
        ValidateOwner(receipt.Application, receipt.Environment);
        if (context.DatabaseName != receipt.DatabaseName)
        {
            throw new ArgumentException("The receipt belongs to another original database alias.", nameof(receipt));
        }
        return RunAsync(context, async (connection, transaction, token) =>
        {
            await using DbCommand command = Command(connection, transaction, $"SELECT message_id,digest FROM {Outbox} WHERE record_id=@id AND application=@application AND environment=@environment");
            AddOwner(command, receipt.Application, receipt.Environment);
            Parameter(command, "id", DbType.Guid, receipt.RecordId);
            await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
            if (!await reader.ReadAsync(token).ConfigureAwait(false))
            {
                return MessageSubmissionObservation.NotFound;
            }
            return reader.GetGuid(0) == receipt.MessageId && new MessageDigest(reader.GetFieldValue<byte[]>(1)).Equals(receipt.Digest)
                ? MessageSubmissionObservation.Found : MessageSubmissionObservation.ContentConflict;
        }, cancellationToken);
    }

    private static long Microseconds(TimeSpan value) => checked((value.Ticks + 9) / 10);

    private static void ValidateReservation(MessageReservation reservation)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        MessageText.Id(reservation.RecordId, nameof(reservation.RecordId));
        MessageText.Id(reservation.MessageId, nameof(reservation.MessageId));
        MessageText.Id(reservation.Owner, nameof(reservation.Owner));
        ValidateOwner(reservation.Application, reservation.Environment);
        ArgumentNullException.ThrowIfNull(reservation.Digest);
        ArgumentNullException.ThrowIfNull(reservation.Destination);
        MessageText.Range(reservation.DeliveryOrdinal, 1, 32, nameof(reservation.DeliveryOrdinal));
        MessageText.Range(reservation.Generation, 0, int.MaxValue, nameof(reservation.Generation));
        if (!Enum.IsDefined(reservation.Purpose) || reservation.AttemptCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(reservation));
        }
        if (reservation.TargetSubscription is { } target)
        {
            MessageText.Alias(target, nameof(reservation.TargetSubscription));
        }
        MessageText.Range(reservation.EncodedLength, 1, StorageLimits.MaximumEnvelopeBytes, nameof(reservation.EncodedLength));
        if (reservation.Version < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(reservation.Version));
        }
    }

    private static void AddFence(DbCommand command, MessageReservation reservation)
    {
        AddOwner(command, reservation.Application, reservation.Environment);
        Parameter(command, "id", DbType.Guid, reservation.RecordId);
        Parameter(command, "owner", DbType.Guid, reservation.Owner);
        Parameter(command, "version", DbType.Int64, reservation.Version);
    }
}
