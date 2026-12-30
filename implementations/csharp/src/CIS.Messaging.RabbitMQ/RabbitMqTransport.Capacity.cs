using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace CIS.Messaging.RabbitMQ;

public sealed partial class RabbitMqTransport : IMessagePublicationCapacity
{
    // The single outbox pump owns this passive channel. A failed declaration must never
    // close a publisher-confirm channel or interfere with a consumer acknowledgement.
    private IChannel? capacityProbe;

    /// <summary>Samples the sole selected finite event queue before reserving another publication batch.</summary>
    /// <remarks>Ready depth excludes unacknowledged deliveries and cannot reserve space against other producers.
    /// Keep a small margin for change between the read and send. The broker still enforces count and byte
    /// limits, and each actual send still requires a confirm. A failed external observation defers finite
    /// work until the next sample. The local advisory probe keeps its original batch fallback.</remarks>
    /// <example>With a 64-message limit, prefetch eight and 48 ready, claim at most eight more messages.</example>
    async ValueTask<int> IMessagePublicationCapacity.GetFiniteCapacityAsync(CancellationToken cancellationToken)
    {
        int batch = snapshot.Settings.PublisherBatchSize;
        int unavailable = batch;
        int prefetch;
        string queue;
        if (settings.ExternalReceiver is { } receiver)
        {
            cancellationToken.ThrowIfCancellationRequested();
            queue = settings.ExternalReceiverQueue!;
            prefetch = receiver.Prefetch;
            unavailable = 0;
        }
        else if (snapshot.Routes.Count == 1 && snapshot.Settings.DeliveryExpiryBindings.Count == 1
            && snapshot.Subscriptions is [var subscription])
        {
            queue = RabbitMqTopology.SubscriptionQueue(settings, own, subscription.Alias);
            prefetch = subscription.Settings.Prefetch;
        }
        else
        {
            // A queue belonging to one route must not withhold another route's leases.
            return batch;
        }

        IConnection current;
        lock (gate)
        {
            if (!ready || stopping || connection?.IsOpen != true)
            {
                return unavailable;
            }
            current = connection;
            activePublications++;
        }
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(1));
            if (capacityProbe is not { IsOpen: true })
            {
                if (capacityProbe is { } closed)
                {
                    capacityProbe = null;
                    await closed.DisposeAsync().ConfigureAwait(false);
                }
                capacityProbe = await current.CreateChannelAsync(cancellationToken: timeout.Token).ConfigureAwait(false);
            }

            uint readyCount = await capacityProbe.MessageCountAsync(queue, timeout.Token).ConfigureAwait(false);
            int margin = Math.Min(prefetch, settings.MaximumQueueMessages / 4);
            int highWater = settings.MaximumQueueMessages - margin;
            return readyCount >= highWater ? 0 : Math.Min(batch, highWater - (int)readyCount);
        }
        catch (Exception error) when (error is OperationInterruptedException or IOException or TimeoutException
            or OperationCanceledException or ObjectDisposedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return unavailable;
        }
        finally
        {
            ExitPublication();
        }
    }
}
