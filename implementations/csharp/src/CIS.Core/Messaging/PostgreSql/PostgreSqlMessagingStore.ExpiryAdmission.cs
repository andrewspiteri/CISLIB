using System.Data;
using System.Data.Common;
using CIS.Transactions;

namespace CIS.Messaging.PostgreSql;

public sealed partial class PostgreSqlMessagingStore
{
    /// <inheritdoc />
    public async Task<MessagePublicationBodyRead> ReadReservedPublicationAsync(ILocalTransactionContext context, MessageReservation reservation,
        CancellationToken cancellationToken = default)
    {
        RequireDeliveryExpiry();
        ValidateReservation(reservation);
        if (reservation.DeliveryExpiry is null)
        {
            EncodedMessage? legacy = await ReadReservedMessageAsync(context, reservation, cancellationToken).ConfigureAwait(false);
            return legacy is null
                ? new(MessagePublicationBodyDisposition.StaleFence)
                : new(MessagePublicationBodyDisposition.Available, legacy);
        }

        return await RunAsync(context, async (connection, transaction, token) =>
        {
            FinitePublicationRow? row = await LockFinitePublicationAsync(connection, transaction, reservation, "FOR SHARE", token).ConfigureAwait(false);
            if (row is null)
            {
                return new MessagePublicationBodyRead(MessagePublicationBodyDisposition.ContentUnavailable);
            }
            if (!row.Matches(reservation))
            {
                return new MessagePublicationBodyRead(MessagePublicationBodyDisposition.StaleFence);
            }

            DateTimeOffset now = await ObserveExpiryTimeAsync(connection, transaction, token).ConfigureAwait(false);
            if (row.IsExpired(now))
            {
                return new MessagePublicationBodyRead(MessagePublicationBodyDisposition.Expired);
            }
            if (!row.Owns(reservation, now) || row.ConfirmationObserved)
            {
                return new MessagePublicationBodyRead(MessagePublicationBodyDisposition.StaleFence);
            }
            if (!row.HasPayload)
            {
                return new MessagePublicationBodyRead(MessagePublicationBodyDisposition.ContentUnavailable);
            }

            EncodedMessage? body = await ReadEncodedAsync(connection, transaction, $"""
                SELECT encoded_length,envelope FROM {Outbox}
                WHERE record_id=@id AND application=@application AND environment=@environment
                """, command => AddFiniteIdentity(command, reservation), token).ConfigureAwait(false);
            if (body is null)
            {
                return new MessagePublicationBodyRead(MessagePublicationBodyDisposition.ContentUnavailable);
            }

            if (body.Length != reservation.EncodedLength || !body.Digest.Equals(reservation.Digest)
                || body.Envelope.MessageId != reservation.MessageId || body.Envelope.Kind != MessageKind.Event
                || body.Envelope.Contract != row.Expiry.Contract)
            {
                throw new InvalidDataException("Retained finite delivery body does not match its immutable reservation.");
            }

            return new MessagePublicationBodyRead(MessagePublicationBodyDisposition.Available, body);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<MessagePublicationAdmissionResult> TryAdmitPublicationAsync(ILocalTransactionContext context, MessageReservation reservation,
        CancellationToken cancellationToken = default)
    {
        RequireDeliveryExpiry();
        ValidateReservation(reservation);
        if (reservation.DeliveryExpiry is null)
        {
            throw new ArgumentException("Final expiry admission requires a finite delivery reservation.", nameof(reservation));
        }

        return RunAsync(context, async (connection, transaction, token) =>
        {
            FinitePublicationRow? row = await LockFinitePublicationAsync(connection, transaction, reservation, "FOR UPDATE", token).ConfigureAwait(false);
            if (row is null)
            {
                return new MessagePublicationAdmissionResult(MessagePublicationAdmissionDisposition.ContentUnavailable);
            }
            if (!row.Matches(reservation))
            {
                return new MessagePublicationAdmissionResult(MessagePublicationAdmissionDisposition.Conflict);
            }

            DateTimeOffset now = await ObserveExpiryTimeAsync(connection, transaction, token).ConfigureAwait(false);
            if (row.IsExpired(now) && row.ExpiryRecordedAt is null)
            {
                await MaterializeFiniteExpiryAsync(connection, transaction, reservation, now, token).ConfigureAwait(false);
            }
            if (row.MatchesLatestFence(reservation))
            {
                // An old receipt records a decision already made. It never permits another invocation.
                return new MessagePublicationAdmissionResult(MessagePublicationAdmissionDisposition.AlreadyAdmitted,
                    new(reservation, row.Sequence, row.AdmittedAt!.Value));
            }
            if (row.IsExpired(now))
            {
                return new MessagePublicationAdmissionResult(MessagePublicationAdmissionDisposition.Expired);
            }
            if (row.ConfirmationObserved)
            {
                return new MessagePublicationAdmissionResult(MessagePublicationAdmissionDisposition.AlreadyConfirmed);
            }
            if (row.State is MessageOutboxState.Published or MessageOutboxState.Blocked)
            {
                return new MessagePublicationAdmissionResult(MessagePublicationAdmissionDisposition.Closed);
            }
            if (!row.Owns(reservation, now))
            {
                return new MessagePublicationAdmissionResult(MessagePublicationAdmissionDisposition.StaleFence);
            }
            if (!row.HasPayload)
            {
                return new MessagePublicationAdmissionResult(MessagePublicationAdmissionDisposition.ContentUnavailable);
            }
            if (row.Sequence == long.MaxValue)
            {
                return new MessagePublicationAdmissionResult(MessagePublicationAdmissionDisposition.Unavailable);
            }

            long sequence = row.Sequence + 1;
            await using DbCommand command = Command(connection, transaction, $"""
                UPDATE {Outbox} SET expiry_admission_sequence=@sequence,expiry_admitted_owner=@owner,expiry_admitted_version=@version,
                    expiry_admitted_at=@observed,expiry_last_disposition=NULL,expiry_last_not_invoked_reason=NULL,expiry_last_outcome_at=NULL,
                    expiry_last_safe_code=NULL,updated_at=@observed,
                    expiry_uncertainty_observed=expiry_uncertainty_observed
                        OR (expiry_admission_sequence>0 AND expiry_last_outcome_at IS NULL)
                WHERE record_id=@id AND application=@application AND environment=@environment AND state=1
                    AND reservation_owner=@owner AND reservation_version=@version AND expiry_admission_sequence=@previous
                RETURNING true
                """);
            AddFence(command, reservation);
            Parameter(command, "observed", DbType.DateTimeOffset, now);
            Parameter(command, "sequence", DbType.Int64, sequence);
            Parameter(command, "previous", DbType.Int64, row.Sequence);
            await RequireExpiryMutationAsync(command, token).ConfigureAwait(false);

            return new MessagePublicationAdmissionResult(MessagePublicationAdmissionDisposition.Prepared, new(reservation, sequence, now));
        }, cancellationToken);
    }

    private void RequireDeliveryExpiry()
    {
        if (!SupportsDeliveryExpiry)
        {
            throw new NotSupportedException("The selected PostgreSQL messaging schema does not support finite delivery expiry.");
        }
    }

    private static string DeliveryExpiryColumns(string alias) => $"""
        {alias}.expiry_policy_id,{alias}.expiry_policy_version,{alias}.expiry_policy_fingerprint,{alias}.expiry_configuration_revision,
        {alias}.expiry_window_micros,{alias}.expiry_metadata_micros,{alias}.created_at,{alias}.expiry_deadline,{alias}.expiry_metadata_deadline,
        {alias}.expiry_store_alias,{alias}.expiry_contract_name,{alias}.expiry_contract_version
        """;

    private static MessageDeliveryExpiry? ReadDeliveryExpiry(DbDataReader reader, int offset)
    {
        if (reader.IsDBNull(offset))
        {
            return null;
        }

        return new(reader.GetString(offset), reader.GetInt32(offset + 1), new(reader.GetFieldValue<byte[]>(offset + 2)), reader.GetString(offset + 3),
            TimeSpan.FromTicks(checked(reader.GetInt64(offset + 4) * TimeSpan.TicksPerMicrosecond)),
            reader.IsDBNull(offset + 5) ? null : TimeSpan.FromTicks(checked(reader.GetInt64(offset + 5) * TimeSpan.TicksPerMicrosecond)),
            Time(reader, offset + 6), Time(reader, offset + 7), ExpiryTime(reader, offset + 8))
        {
            StoreAlias = reader.GetString(offset + 9),
            Contract = new(reader.GetString(offset + 10), reader.GetInt32(offset + 11))
        };
    }

    private static DateTimeOffset? ExpiryTime(DbDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : Time(reader, ordinal);

    private async Task<FinitePublicationRow?> LockFinitePublicationAsync(DbConnection connection, DbTransaction transaction,
        MessageReservation reservation, string lockClause, CancellationToken token)
    {
        await using DbCommand command = Command(connection, transaction, $"""
            SELECT outgoing.message_id,outgoing.route_alias,outgoing.digest,outgoing.encoded_length,outgoing.state,
                outgoing.reservation_owner,outgoing.reservation_version,outgoing.reserved_until,outgoing.envelope IS NOT NULL,
                outgoing.expiry_recorded_at,outgoing.expiry_admission_sequence,outgoing.expiry_admitted_owner,outgoing.expiry_admitted_version,
                outgoing.expiry_admitted_at,outgoing.expiry_last_disposition,outgoing.expiry_last_not_invoked_reason,outgoing.expiry_last_outcome_at,
                outgoing.expiry_confirmation_observed,outgoing.expiry_uncertainty_observed,{DeliveryExpiryColumns("outgoing")}
            FROM {Outbox} AS outgoing
            WHERE outgoing.record_id=@id AND outgoing.application=@application AND outgoing.environment=@environment
                AND outgoing.expiry_policy_id IS NOT NULL
            {lockClause}
            """);
        AddFiniteIdentity(command, reservation);
        await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
        {
            return null;
        }

        return new(reader.GetGuid(0), reader.GetString(1), new(reader.GetFieldValue<byte[]>(2)), reader.GetInt32(3),
            (MessageOutboxState)reader.GetInt16(4), NullableId(reader, 5), reader.GetInt64(6), ExpiryTime(reader, 7), reader.GetBoolean(8),
            ExpiryTime(reader, 9), reader.GetInt64(10), NullableId(reader, 11), reader.IsDBNull(12) ? null : reader.GetInt64(12),
            ExpiryTime(reader, 13), reader.IsDBNull(14) ? null : (MessagePublicationDisposition)reader.GetInt16(14),
            reader.IsDBNull(15) ? null : (MessagePublicationNotInvokedReason)reader.GetInt16(15), ExpiryTime(reader, 16),
            reader.GetBoolean(17), reader.GetBoolean(18),
            ReadDeliveryExpiry(reader, 19) ?? throw new InvalidDataException("Retained finite source metadata is unavailable."));
    }

    private async Task<DateTimeOffset> ObserveExpiryTimeAsync(DbConnection connection, DbTransaction transaction, CancellationToken token)
    {
        await using DbCommand command = Command(connection, transaction, "SELECT clock_timestamp()");
        await using DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
        {
            throw new InvalidOperationException("The database returned no time for a locked finite delivery decision.");
        }

        return Time(reader, 0);
    }

    private async Task MaterializeFiniteExpiryAsync(DbConnection connection, DbTransaction transaction,
        MessageReservation reservation, DateTimeOffset now, CancellationToken token)
    {
        await using DbCommand command = Command(connection, transaction, $"""
            UPDATE {Outbox} SET state=CASE WHEN state=2 THEN state ELSE 4 END,expiry_recorded_at=@observed,
                expiry_uncertainty_observed=expiry_uncertainty_observed
                    OR (expiry_admission_sequence>0 AND expiry_last_outcome_at IS NULL),
                reservation_owner=NULL,reserved_until=NULL,updated_at=@observed
            WHERE record_id=@id AND application=@application AND environment=@environment AND expiry_recorded_at IS NULL
            RETURNING true
            """);
        AddFiniteIdentity(command, reservation);
        Parameter(command, "observed", DbType.DateTimeOffset, now);
        await RequireExpiryMutationAsync(command, token).ConfigureAwait(false);
    }

    private static async Task RequireExpiryMutationAsync(DbCommand command, CancellationToken token)
    {
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is not true)
        {
            throw new InvalidOperationException("The locked finite delivery row could not record its exact mutation.");
        }
    }

    private static void AddFiniteIdentity(DbCommand command, MessageReservation reservation)
    {
        AddOwner(command, reservation.Application, reservation.Environment);
        Parameter(command, "id", DbType.Guid, reservation.RecordId);
    }

    private sealed record FinitePublicationRow(Guid MessageId, string Route, MessageDigest Digest, int EncodedLength,
        MessageOutboxState State, Guid? Owner, long Version, DateTimeOffset? ReservedUntil, bool HasPayload, DateTimeOffset? ExpiryRecordedAt,
        long Sequence, Guid? AdmittedOwner, long? AdmittedVersion, DateTimeOffset? AdmittedAt, MessagePublicationDisposition? LastDisposition,
        MessagePublicationNotInvokedReason? LastNotInvoked, DateTimeOffset? LastOutcomeAt,
        bool ConfirmationObserved, bool UncertaintyObserved, MessageDeliveryExpiry Expiry)
    {
        internal bool Matches(MessageReservation reservation)
            => MessageId == reservation.MessageId && Route == reservation.Destination.RouteAlias && Digest.Equals(reservation.Digest)
                && EncodedLength == reservation.EncodedLength && reservation.Purpose == MessageRecordPurpose.Application
                && reservation.Destination.ReplyRoute is null && reservation.ProcessingKey is null && reservation.TargetSubscription is null
                && reservation.DeliveryOrdinal == 1 && reservation.Generation == 0 && Expiry == reservation.DeliveryExpiry;

        internal bool IsExpired(DateTimeOffset now) => ExpiryRecordedAt is not null || now >= Expiry.DeadlineUtc;

        internal bool Owns(MessageReservation reservation, DateTimeOffset now)
            => State == MessageOutboxState.Reserved && Owner == reservation.Owner && Version == reservation.Version
                && ReservedUntil == reservation.ExpiresAtUtc && ReservedUntil > now;

        internal bool MatchesLatestFence(MessageReservation reservation)
            => Sequence > 0 && AdmittedOwner == reservation.Owner && AdmittedVersion == reservation.Version && AdmittedAt is not null;
    }
}
