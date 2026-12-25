using System.Data;
using System.Data.Common;

namespace CIS.Messaging.PostgreSql;

public sealed partial class PostgreSqlMessagingStore
{
    internal PostgreSqlMessagingSettings AtomicSettings => settings;

    internal MessageDeliveryExpiryBinding? BindAtomicStage(DbCommand command, MessagePreparedStage? stage)
    {
        MessageOutgoingRecord? record = stage?.Record;
        MessageDeliveryExpiryBinding? binding = null;
        string? outgoing = null;
        if (record is not null)
        {
            if (!ReferenceEquals(stage!.Owner.Store, this) || record.Purpose != MessageRecordPurpose.Application
                || record.Message.Envelope.Kind != MessageKind.Event)
            {
                throw new InvalidOperationException("An atomic application event requires its admitting store.");
            }

            ValidateOutgoing(record);
            binding = DeliveryExpiryBindings.SingleOrDefault(item => item.Application == record.Application
                && item.Environment == record.Environment && item.RouteAlias == record.Destination.RouteAlias);
            if (binding is not null)
            {
                MessageDeliveryExpiryBinding.ValidateSelectedRecord(record, binding);
            }

            outgoing = Json(new
            {
                id = record.RecordId,
                message = record.Message.Envelope.MessageId,
                route = record.Destination.RouteAlias,
                retention = binding is null && settings.Retention.PublishedPayloadRetention is { } retention
                    ? Microseconds(retention) : (long?)null,
                policy = binding?.Policy.PolicyId,
                version = binding?.Policy.PolicyVersion,
                revision = binding?.ConfigurationRevision,
                store = binding?.StoreAlias,
                contract = binding?.Contract.Name,
                contract_version = binding?.Contract.Version,
                window_micros = binding?.Policy.WindowMicroseconds,
                metadata = binding?.Policy.MetadataMicroseconds
            });
        }

        Parameter(command, "enforcing", DbType.Boolean, SupportsDeliveryExpiry);
        Parameter(command, "compatible", DbType.Boolean, settings.UsePreparedContract);
        Parameter(command, "maximum", DbType.Int64, settings.MaximumRetainedEnvelopeBytes);
        Parameter(command, "outgoing", DbType.String, outgoing);
        Parameter(command, "envelope", DbType.Binary, record is null ? null : NativeBody(record.Message));
        Parameter(command, "digest", DbType.Binary, record?.Message.Digest.CopyBytes());
        Parameter(command, "expiry_fingerprint", DbType.Binary, binding?.Policy.Fingerprint.CopyBytes());
        return binding;
    }
}
