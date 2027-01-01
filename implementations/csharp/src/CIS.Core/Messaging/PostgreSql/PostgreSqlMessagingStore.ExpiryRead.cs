using System.Data;
using System.Data.Common;

namespace CIS.Messaging.PostgreSql;

public sealed partial class PostgreSqlMessagingStore
{
    /// <summary>Keeps the ordinal layout of the locked metadata identical for read, admission and settlement owners.</summary>
    private static readonly string FiniteLockColumns = $"""
        outgoing.message_id,outgoing.route_alias,outgoing.digest,outgoing.encoded_length,outgoing.state,
        outgoing.reservation_owner,outgoing.reservation_version,outgoing.reserved_until,outgoing.envelope IS NOT NULL AS has_payload,
        outgoing.expiry_recorded_at,outgoing.expiry_admission_sequence,outgoing.expiry_admitted_owner,outgoing.expiry_admitted_version,
        outgoing.expiry_admitted_at,outgoing.expiry_last_disposition,outgoing.expiry_last_not_invoked_reason,outgoing.expiry_last_outcome_at,
        outgoing.expiry_confirmation_observed,outgoing.expiry_uncertainty_observed,{DeliveryExpiryColumns("outgoing")}
        """;

    /// <summary>Mutation owners observe the locked metadata only. They never receive an envelope.</summary>
    private const string FiniteWriteProjection = """
        SELECT locked.*,clock_timestamp() AS observed_at,installed.version
        FROM installed LEFT JOIN locked ON true
        """;

    /// <summary>Returns the envelope only for an exact, live reservation after its share lock has been acquired.</summary>
    /// <remarks>The lock may have waited for a replacement. Project from the locked tuple itself and sample database
    /// time once after acquisition. Never rejoin the table under the earlier statement snapshot. The application
    /// checks the returned metadata again before decoding and validating the immutable bytes.</remarks>
    /// <example>A lease expiring during lock contention returns its metadata and a null envelope.</example>
    private static readonly string FiniteReadProjection = $"""
        , observed AS MATERIALIZED
        (
            SELECT locked.*,clock_timestamp() AS observed_at FROM locked
        )
        SELECT {FiniteLockColumns},observed_at,installed.version,
            CASE WHEN @finite_shape AND message_id=@message AND route_alias COLLATE "C"=@route
                AND digest=@digest AND encoded_length=@length
                AND state=1 AND reservation_owner=@owner AND reservation_version=@version
                AND reserved_until=@lease AND reserved_until>observed_at
                AND expiry_recorded_at IS NULL AND NOT expiry_confirmation_observed AND expiry_deadline>observed_at
                AND expiry_store_alias COLLATE "C"=@store AND expiry_contract_name COLLATE "C"=@contract
                AND expiry_contract_version=@contract_version
                AND expiry_policy_id COLLATE "C"=@policy AND expiry_policy_version=@policy_version
                AND expiry_policy_fingerprint=@fingerprint AND expiry_configuration_revision COLLATE "C"=@revision
                AND expiry_window_micros=@window AND expiry_metadata_micros IS NOT DISTINCT FROM @metadata
                AND created_at=@recorded AND expiry_deadline=@deadline
                AND expiry_metadata_deadline IS NOT DISTINCT FROM @metadata_deadline
            THEN outgoing.envelope END AS eligible_envelope
        FROM installed LEFT JOIN observed AS outgoing ON true
        """;

    /// <summary>Restricts the finite path to original events, excluding replies, retries and redrives.</summary>
    private static bool IsFiniteEvent(MessageReservation reservation)
        => reservation.Purpose == MessageRecordPurpose.Application && reservation.Destination.ReplyRoute is null
            && reservation.ProcessingKey is null && reservation.TargetSubscription is null
            && reservation.DeliveryOrdinal == 1 && reservation.Generation == 0;

    /// <summary>Binds every immutable lifetime and owner fact used to decide whether bytes may leave the server.</summary>
    /// <example>A lease with fractional microseconds cannot match a PostgreSQL timestamp even if the driver truncates it.</example>
    private static void AddFiniteReadFence(DbCommand command, MessageReservation reservation)
    {
        MessageDeliveryExpiry expiry = reservation.DeliveryExpiry!;
        Parameter(command, "finite_shape", DbType.Boolean, IsFiniteEvent(reservation)
            && reservation.ExpiresAtUtc.UtcTicks % TimeSpan.TicksPerMicrosecond == 0);
        Parameter(command, "message", DbType.Guid, reservation.MessageId);
        Parameter(command, "route", DbType.String, reservation.Destination.RouteAlias);
        Parameter(command, "digest", DbType.Binary, reservation.Digest.CopyBytes());
        Parameter(command, "length", DbType.Int32, reservation.EncodedLength);
        Parameter(command, "owner", DbType.Guid, reservation.Owner);
        Parameter(command, "version", DbType.Int64, reservation.Version);
        Parameter(command, "lease", DbType.DateTimeOffset, reservation.ExpiresAtUtc.ToUniversalTime());
        // StoreAlias is an init-only claim. Reject unrepresentable caller text before handing it to the provider.
        Parameter(command, "store", DbType.String, expiry.StoreAlias is { Length: <= 64 } alias
            && alias.All(c => c is >= ' ' and <= '~') ? alias : null);
        Parameter(command, "contract", DbType.String, expiry.Contract?.Name);
        Parameter(command, "contract_version", DbType.Int32, expiry.Contract?.Version);
        Parameter(command, "policy", DbType.String, expiry.PolicyId);
        Parameter(command, "policy_version", DbType.Int32, expiry.PolicyVersion);
        Parameter(command, "fingerprint", DbType.Binary, expiry.PolicyFingerprint.CopyBytes());
        Parameter(command, "revision", DbType.String, expiry.ConfigurationRevision);
        Parameter(command, "window", DbType.Int64, Microseconds(expiry.Window));
        Parameter(command, "metadata", DbType.Int64, expiry.ExpiryMetadataRetention is { } retention ? Microseconds(retention) : null);
        Parameter(command, "recorded", DbType.DateTimeOffset, expiry.DatabaseRecordedAtUtc);
        Parameter(command, "deadline", DbType.DateTimeOffset, expiry.DeadlineUtc);
        Parameter(command, "metadata_deadline", DbType.DateTimeOffset, expiry.MetadataDeadlineUtc);
    }
}
