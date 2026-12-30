using CIS.Security;

namespace CIS.Messaging.RabbitMQ;

/// <summary>Identifies the sole independent subscription whose ready depth limits finite publication.</summary>
/// <remarks>The publisher uses its configured endpoint namespace and queue bound. The receiver owns
/// topology installation, consumption, processing and its own retry publisher. Under the same
/// application and environment the two publishers must use separate outboxes. The selection
/// grants no authority.</remarks>
/// <example><c>options.ExternalReceiver = new("payments", "balances", "Production", "posting", 1);</c>
/// With 63 ready on a 64-message queue this publisher waits for the receiver to make room.</example>
public sealed record RabbitMqExternalReceiver
{
    /// <summary>Captures one trusted event route, recipient identity, subscription alias and prefetch.</summary>
    /// <param name="routeAlias">The publisher's exact finite event route.</param>
    /// <param name="application">The application that owns the subscription.</param>
    /// <param name="environment">The owning application's environment.</param>
    /// <param name="subscriptionAlias">The receiver's registered logical subscription.</param>
    /// <param name="prefetch">Its configured prefetch, between one and 256 inclusive.</param>
    public RabbitMqExternalReceiver(string routeAlias, string application, string environment, string subscriptionAlias, int prefetch)
    {
        var target = new CapabilityTarget(application, environment);
        Application = target.Application;
        Environment = target.Environment;
        RouteAlias = LogicalAlias(routeAlias, nameof(routeAlias));
        SubscriptionAlias = LogicalAlias(subscriptionAlias, nameof(subscriptionAlias));
        if (SubscriptionAlias == MessagingSystemSubscriptions.Replies)
        {
            throw new ArgumentException("The reply callback cannot receive ordinary events.", nameof(subscriptionAlias));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(prefetch, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(prefetch, 256);
        Prefetch = prefetch;
    }

    /// <summary>Gets the single finite event route whose publication uses this observation.</summary>
    public string RouteAlias
    {
        get;
    }

    /// <summary>Gets the receiver application used to resolve its physical namespace.</summary>
    public string Application
    {
        get;
    }

    /// <summary>Gets the receiver environment used to resolve its physical namespace.</summary>
    public string Environment
    {
        get;
    }

    /// <summary>Gets the logical subscription alias within that exact namespace.</summary>
    public string SubscriptionAlias
    {
        get;
    }

    /// <summary>Gets the receiver prefetch used to reserve headroom for unacknowledged deliveries.</summary>
    public int Prefetch
    {
        get;
    }

    /// <summary>Resolves the existing physical queue and rejects any second valid owner of that name.</summary>
    /// <example>Endpoint a and subscription b.c would share a queue with endpoint a.b and subscription c.</example>
    internal string ResolveQueue(RabbitMqSettings settings)
    {
        var owner = settings.GetNamespace(Application, Environment);
        string queue = RabbitMqTopology.SubscriptionQueue(settings, owner, SubscriptionAlias);
        foreach (var other in settings.EndpointNamespaces)
        {
            if (other == owner)
            {
                continue;
            }

            string prefix = RabbitMqTopology.SubscriptionQueue(settings, other, string.Empty);
            if (!queue.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            // Both components already use the ASCII resource alphabet. The remainder must
            // also qualify as a bounded ordinary subscription under the other endpoint.
            string suffix = queue[prefix.Length..];
            if (suffix.Length is >= 1 and <= 64 && char.IsAsciiLetterOrDigit(suffix[0])
                && suffix != MessagingSystemSubscriptions.Replies)
            {
                throw new ArgumentException("The external receiver queue is ambiguous across endpoint namespaces.");
            }
        }

        return queue;
    }

    /// <summary>Rejects ambiguous publisher registrations before broker setup or runtime I/O.</summary>
    internal void ValidateSource(MessagingSnapshot snapshot, RabbitMqEndpointNamespace publisher)
    {
        // MessagingSnapshot.Validate already checks the selected store, route eligibility and codec.
        if (snapshot.Subscriptions.Count != 0
            || snapshot.Routes is not [{ AllowNoSubscribers: false } route] || route.Alias != RouteAlias
            || snapshot.Settings.DeliveryExpiryBindings is not [var binding]
            || binding.Application != publisher.Application || binding.Environment != publisher.Environment)
        {
            throw new ArgumentException("External receiver capacity requires one matching, mandatory finite event route owned by this publisher and no local subscriptions.");
        }
    }

    // Match the portable logical alias rule in addition to the provider's resource restrictions.
    private static string LogicalAlias(string value, string name)
    {
        string alias = RabbitMqText.Name(value, name, 64);
        if (!char.IsAsciiLetterOrDigit(alias[0]))
        {
            throw new ArgumentException("A logical alias must start with an ASCII letter or digit.", name);
        }

        return alias;
    }
}
