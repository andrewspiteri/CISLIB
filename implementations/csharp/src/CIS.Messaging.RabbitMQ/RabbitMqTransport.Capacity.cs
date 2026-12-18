using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace CIS.Messaging.RabbitMQ;

public sealed partial class RabbitMqTransport : IMessagePublicationCapacity
{
    // The single outbox pump owns this passive channel. A failed declaration must never
    // close a publisher-confirm channel or interfere with a consumer acknowledgement.
    private IChannel? capacityProbe;

    /// <summary>Samples the sole local finite event queue before reserving another publication batch.</summary>
    /// <remarks>Ready depth excludes unacknowledged deliveries and cannot reserve space against other producers.
    /// Keep a small margin for change between the read and send. The broker still enforces count and byte
    /// limits, and each actual send still requires a confirm. A failed observation restores ordinary polling.</remarks>
    /// <example>With a 64-message limit, prefetch eight and 48 ready, claim at most eight more messages.</example>
    async ValueTask<int> IMessagePublicationCapacity.GetFiniteCapacityAsync(CancellationToken cancellationToken)
    {
        int batch = snapshot.Settings.PublisherBatchSize;
        // A queue belonging to one route must not withhold another route's leases.
        if (snapshot.Routes.Count != 1 || snapshot.Settings.DeliveryExpiryBindings.Count != 1
            || snapshot.Subscriptions is not [var subscription])
        {
            return batch;
        }

        IConnection current;
        lock (gate)
        {
            if (!ready || stopping || connection?.IsOpen != true)
            {
                return batch;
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

            string queue = RabbitMqTopology.SubscriptionQueue(settings, own, subscription.Alias);
            uint readyCount = await capacityProbe.MessageCountAsync(queue, timeout.Token).ConfigureAwait(false);
            int margin = Math.Min(subscription.Settings.Prefetch, settings.MaximumQueueMessages / 4);
            int highWater = settings.MaximumQueueMessages - margin;
            return readyCount >= highWater ? 0 : Math.Min(batch, highWater - (int)readyCount);
        }
        catch (Exception error) when (error is OperationInterruptedException or IOException or TimeoutException
            or OperationCanceledException or ObjectDisposedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return batch;
        }
        finally
        {
            ExitPublication();
        }
    }
}
