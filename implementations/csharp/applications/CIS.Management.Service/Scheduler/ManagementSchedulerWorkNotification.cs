using CIS.Messaging;

namespace CIS.Management.Service.Scheduler;

// A wakeup carries no selection or authority. Durable pending rows remain the recovery source.
internal sealed record ManagementSchedulerWorkNotification;

internal static class ManagementSchedulerWorkNotifications
{
    internal const string RouteAlias = "management-scheduler-work";

    internal static MessageRouteDefinition<ManagementSchedulerWorkNotification> Route()
        => new(RouteAlias, MessageKind.Event, new Codec(), allowNoSubscribers: true);

    private sealed class Codec : IMessageCodec<ManagementSchedulerWorkNotification>
    {
        public MessageContract Contract { get; } = new("cis.management.scheduler.work-available", 1);

        public byte[] Encode(ManagementSchedulerWorkNotification value)
        {
            ArgumentNullException.ThrowIfNull(value);
            return "{}"u8.ToArray();
        }

        public bool TryDecode(MessageContract contract, ReadOnlyMemory<byte> json, out ManagementSchedulerWorkNotification? value)
        {
            value = contract == Contract && json.Span.SequenceEqual("{}"u8) ? new() : null;
            return value is not null;
        }
    }
}
