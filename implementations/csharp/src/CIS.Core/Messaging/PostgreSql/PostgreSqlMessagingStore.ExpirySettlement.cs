using System.Data;
using System.Data.Common;
using CIS.Transactions;
using CIS.Transactions.AdoNet;

namespace CIS.Messaging.PostgreSql;

public sealed partial class PostgreSqlMessagingStore
{
    /// <inheritdoc />
    public Task<MessagePublicationOutcomeResult> RecordPublicationOutcomeAsync(ILocalTransactionContext context,
        MessagePublicationOutcomeUpdate update, CancellationToken cancellationToken = default)
    {
        RequireDeliveryExpiry();
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(update.Admission);
        MessageReservation reservation = update.Admission.Reservation;
        ValidateReservation(reservation);
        _ = MessageText.Duration(update.RetryDelay, TimeSpan.Zero, TimeSpan.FromSeconds(60), nameof(update.RetryDelay));
        if (reservation.DeliveryExpiry is not { } expiry || update.Admission.Sequence < 1 || update.Admission.AdmittedAtUtc >= expiry.DeadlineUtc
            || (update.Result is null) == (update.NotInvoked is null)
            || update.NotInvoked is { } reason && !Enum.IsDefined(reason)
            || update.Result?.Failure == MessagePublicationFailure.ReplyDestinationExpired)
        {
            throw new ArgumentException("Record one native observation or a not-invoked reason for an exact finite admission.", nameof(update));
        }

        ValidateContext(context);
        return context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            FinitePublicationRow? row = await LockFinitePublicationAsync(connection, transaction, reservation, "FOR UPDATE", token).ConfigureAwait(false);
            if (row is null)
            {
                return new MessagePublicationOutcomeResult(MessagePublicationSchedulingDisposition.RecordUnavailable,
                    MessagePublicationEvidenceDisposition.EvidenceUnavailable);
            }

            bool latest = update.Admission.Sequence == row.Sequence;
            if (!row.Matches(reservation) || update.Admission.Sequence > row.Sequence || reservation.Version > row.Version
                || latest && (!row.MatchesLatestFence(reservation) || row.AdmittedAt != update.Admission.AdmittedAtUtc))
            {
                return new MessagePublicationOutcomeResult(MessagePublicationSchedulingDisposition.StaleFence,
                    MessagePublicationEvidenceDisposition.Conflict);
            }

            DateTimeOffset now = row.ObservedAt;
            MessagePublicationEvidenceDisposition evidence = ClassifyEvidence(row, update, latest);
            bool expired = row.IsExpired(now);
            bool retire = expired && row.ExpiryRecordedAt is null;
            bool updateLatest = latest && evidence == MessagePublicationEvidenceDisposition.Recorded;
            MessagePublicationDisposition? disposition = update.Result?.Disposition;
            bool accepted = evidence != MessagePublicationEvidenceDisposition.Conflict;
            bool confirmed = row.ConfirmationObserved || accepted && disposition == MessagePublicationDisposition.Confirmed;
            bool uncertain = row.UncertaintyObserved || accepted && disposition == MessagePublicationDisposition.Unknown
                || retire && row.Sequence > 0 && row.LastOutcomeAt is null && !updateLatest;

            MessagePublicationSchedulingDisposition scheduling = ClassifyScheduling(row, reservation, now, expired,
                updateLatest, confirmed, disposition);
            bool schedule = scheduling == MessagePublicationSchedulingDisposition.Updated;
            if (retire || schedule || updateLatest || confirmed != row.ConfirmationObserved || uncertain != row.UncertaintyObserved)
            {
                await WriteFiniteOutcomeAsync(connection, transaction, update, row, now, retire, schedule, updateLatest,
                    confirmed, uncertain, token).ConfigureAwait(false);
            }

            return new MessagePublicationOutcomeResult(scheduling, evidence);
        }, cancellationToken);
    }

    private static MessagePublicationEvidenceDisposition ClassifyEvidence(FinitePublicationRow row, MessagePublicationOutcomeUpdate update, bool latest)
    {
        if (!latest)
        {
            return MessagePublicationEvidenceDisposition.SummaryOnly;
        }

        MessagePublicationDisposition? observed = update.Result?.Disposition;
        if (row.LastOutcomeAt is null || row.LastDisposition == MessagePublicationDisposition.Unknown
            && observed is MessagePublicationDisposition.Confirmed or MessagePublicationDisposition.Rejected)
        {
            return MessagePublicationEvidenceDisposition.Recorded;
        }
        if (row.LastDisposition == observed && row.LastNotInvoked == update.NotInvoked)
        {
            return MessagePublicationEvidenceDisposition.AlreadyRecorded;
        }
        if (observed == MessagePublicationDisposition.Unknown && row.LastDisposition is not null)
        {
            return MessagePublicationEvidenceDisposition.SummaryOnly;
        }

        return MessagePublicationEvidenceDisposition.Conflict;
    }

    private static MessagePublicationSchedulingDisposition ClassifyScheduling(FinitePublicationRow row, MessageReservation reservation,
        DateTimeOffset now, bool expired, bool updateLatest, bool confirmed, MessagePublicationDisposition? observed)
    {
        if (expired)
        {
            return MessagePublicationSchedulingDisposition.Expired;
        }

        if (row.State is MessageOutboxState.Published or MessageOutboxState.Blocked
            || confirmed && observed != MessagePublicationDisposition.Confirmed)
        {
            return MessagePublicationSchedulingDisposition.Closed;
        }

        return updateLatest && row.Owns(reservation, now)
            ? MessagePublicationSchedulingDisposition.Updated
            : MessagePublicationSchedulingDisposition.StaleFence;
    }

    private async Task WriteFiniteOutcomeAsync(DbConnection connection, DbTransaction transaction, MessagePublicationOutcomeUpdate update,
        FinitePublicationRow row, DateTimeOffset now, bool retire, bool schedule, bool updateLatest, bool confirmed, bool uncertain,
        CancellationToken token)
    {
        MessageOutboxState state = retire
            ? row.State == MessageOutboxState.Published ? row.State : MessageOutboxState.Expired
            : schedule ? EligibleSettlementState(update.Result) : row.State;
        bool released = retire || schedule;
        await using DbCommand command = Command(connection, transaction, $"""
            UPDATE {Outbox} SET state=@state, updated_at=@observed, expiry_confirmation_observed=@confirmed,
                expiry_uncertainty_observed=@uncertain,
                expiry_recorded_at=CASE WHEN @retire THEN @observed ELSE expiry_recorded_at END,
                expiry_last_disposition=CASE WHEN @latest THEN @disposition ELSE expiry_last_disposition END,
                expiry_last_not_invoked_reason=CASE WHEN @latest THEN @not_invoked ELSE expiry_last_not_invoked_reason END,
                expiry_last_outcome_at=CASE WHEN @latest THEN @observed ELSE expiry_last_outcome_at END,
                expiry_last_safe_code=CASE WHEN @latest THEN @code ELSE expiry_last_safe_code END,
                reservation_owner=CASE WHEN @release THEN NULL ELSE reservation_owner END,
                reserved_until=CASE WHEN @release THEN NULL ELSE reserved_until END,
                published_at=CASE WHEN @schedule AND @state=2 THEN @observed ELSE published_at END,
                eligible_at=CASE WHEN @schedule AND @state=0
                    THEN LEAST(@observed+@delay::bigint*INTERVAL '1 microsecond',expiry_deadline) ELSE eligible_at END,
                safe_code=CASE WHEN @schedule THEN @code ELSE safe_code END
            WHERE record_id=@id AND application=@application AND environment=@environment
                AND expiry_admission_sequence=@sequence AND expiry_policy_id IS NOT NULL
            RETURNING true
            """);
        AddFiniteIdentity(command, update.Admission.Reservation);
        Parameter(command, "observed", DbType.DateTimeOffset, now);
        Parameter(command, "state", DbType.Int16, (short)state);
        Parameter(command, "sequence", DbType.Int64, row.Sequence);
        Parameter(command, "retire", DbType.Boolean, retire);
        Parameter(command, "schedule", DbType.Boolean, schedule);
        Parameter(command, "release", DbType.Boolean, released);
        Parameter(command, "latest", DbType.Boolean, updateLatest);
        Parameter(command, "confirmed", DbType.Boolean, confirmed);
        Parameter(command, "uncertain", DbType.Boolean, uncertain);
        Parameter(command, "disposition", DbType.Int16, update.Result is { } native ? (short)native.Disposition : null);
        Parameter(command, "not_invoked", DbType.Int16, update.NotInvoked is { } reason ? (short)reason : null);
        Parameter(command, "delay", DbType.Int64, Microseconds(update.RetryDelay));
        Parameter(command, "code", DbType.String, update.Result?.SafeCode);
        await RequireExpiryMutationAsync(command, token).ConfigureAwait(false);
    }

    private static MessageOutboxState EligibleSettlementState(MessagePublicationResult? native)
    {
        if (native?.Disposition == MessagePublicationDisposition.Confirmed)
        {
            return MessageOutboxState.Published;
        }

        return native?.Failure is MessagePublicationFailure.Unroutable or MessagePublicationFailure.Configuration
            ? MessageOutboxState.Blocked
            : MessageOutboxState.Pending;
    }
}
