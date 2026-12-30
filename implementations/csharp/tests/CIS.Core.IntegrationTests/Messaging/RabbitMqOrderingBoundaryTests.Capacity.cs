using System.Reflection;
using CIS.Messaging;
using CIS.Messaging.RabbitMQ;
using CIS.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RabbitMQ.Client;

namespace CIS.Tests.IntegrationTests.Messaging;

public sealed partial class RabbitMqOrderingBoundaryTests
{
    /// <summary>A full observed queue allowance and a same-sized fallback have different recheck authority.</summary>
    [TestMethod]
    [DataRow("single", "events")]
    [DataRow("two-routes", null)]
    [DataRow("no-subscriber", null)]
    [DataRow("offline", null)]
    public async Task CapacityIdentifiesOnlyTheRouteOfASuccessfulCurrentProbe(string profile, string? route)
    {
        await using var probe = new QueueProbe(64, 8, profile);
        IObservedMessagePublicationCapacity capacity = probe.Transport;
        Assert.AreEqual(new MessagePublicationCapacity(32, route), await capacity.ObserveFiniteCapacityAsync(default));

        probe.Read = _ => throw new IOException("lost passive declaration");
        Assert.AreEqual(new MessagePublicationCapacity(32), await capacity.ObserveFiniteCapacityAsync(default));

        probe.Read = null;
        probe.Depth = 56;
        Assert.AreEqual(new MessagePublicationCapacity(route is null ? 32 : 0, route),
            await capacity.ObserveFiniteCapacityAsync(default));
        Assert.AreEqual(route is null ? 0 : 3, probe.Reads);
    }

    /// <summary>Ready messages limit the next claim without changing the configured queue size or prefetch.</summary>
    [TestMethod]
    [DataRow(64, 8, 0L, 32)]
    [DataRow(64, 8, 24L, 32)]
    [DataRow(64, 8, 25L, 31)]
    [DataRow(64, 8, 48L, 8)]
    [DataRow(64, 8, 55L, 1)]
    [DataRow(64, 8, 56L, 0)]
    [DataRow(64, 8, 4294967295L, 0)]
    [DataRow(8, 8, 0L, 6)]
    [DataRow(1, 1, 0L, 1)]
    public async Task CapacityLimitsOneBatchAndResumesAfterDrain(int limit, int prefetch, long depth, int expected)
    {
        await using var probe = new QueueProbe(limit, prefetch);
        probe.Depth = (uint)depth;
        Assert.AreEqual(expected, await probe.ReadAsync());
        probe.Depth = 0;
        Assert.AreEqual(Math.Min(32, limit - Math.Min(prefetch, limit / 4)), await probe.ReadAsync());
        Assert.AreEqual(1, probe.Created);
        Assert.AreEqual(2, probe.Reads);
        Assert.IsTrue(probe.Transport.IsReady);
        await probe.Transport.StopAsync().WaitAsync(Limit);
        Assert.AreEqual(1, probe.Disposed);
        Assert.AreEqual(32, await probe.ReadAsync());
        Assert.AreEqual(2, probe.Reads);
    }

    [TestMethod]
    [DataRow("two-routes")]
    [DataRow("two-queues")]
    [DataRow("no-subscriber")]
    [DataRow("no-expiry")]
    [DataRow("offline")]
    [DataRow("not-started")]
    public async Task CapacityCannotGateUnrelatedOrUnavailableQueues(string profile)
    {
        await using var probe = new QueueProbe(64, 8, profile);
        Assert.AreEqual(32, await probe.ReadAsync());
        Assert.AreEqual(0, probe.Created);
    }

    [TestMethod]
    public async Task CapacityFailureDoesNotLatchAndReplacementUsesItsOwnChannel()
    {
        await using var probe = new QueueProbe(64, 8);
        probe.Depth = 54;
        probe.Read = _ => throw new IOException("lost passive declaration");
        Assert.AreEqual(32, await probe.ReadAsync());
        Assert.IsTrue(probe.Transport.IsReady);
        probe.ChannelOpen = false;
        probe.Read = null;
        Assert.AreEqual(2, await probe.ReadAsync());
        Assert.AreEqual(2, probe.Created);
        Assert.AreEqual(1, probe.Disposed);
        Assert.IsTrue(probe.Transport.IsReady);
    }

    [TestMethod]
    public async Task CapacityHonoursCallerCancellationAndJoinsTheProbeOnStop()
    {
        await using var probe = new QueueProbe(64, 8);
        using var cancel = new CancellationTokenSource();
        probe.Read = token =>
        {
            cancel.Cancel();
            return Task.FromCanceled<uint>(token);
        };
        await Assert.ThrowsAsync<OperationCanceledException>(() => probe.ReadAsync(cancel.Token));
        var entered = Signal();
        var cancelled = Signal();
        var release = Signal();
        probe.Read = async token =>
        {
            using var registration = token.Register(() => cancelled.TrySetResult());
            entered.TrySetResult();
            await release.Task.WaitAsync(Limit);
            token.ThrowIfCancellationRequested();
            return 0;
        };
        var reading = probe.ReadAsync();
        await entered.Task.WaitAsync(Limit);
        var stop = probe.Transport.StopAsync();
        await cancelled.Task.WaitAsync(Limit);
        Assert.IsFalse(stop.IsCompleted);
        Assert.AreEqual(0, probe.Disposed);
        release.SetResult();
        Assert.AreEqual(32, await reading);
        await stop.WaitAsync(Limit);
        Assert.AreEqual(1, probe.Disposed);
    }

    [TestMethod]
    [DataRow("open")]
    [DataRow("depth")]
    [DataRow("replace")]
    [DataRow("stop")]
    public async Task CapacityNativeWaitsReleaseTheCallerContext(string phase)
    {
        await using var probe = new QueueProbe(64, 8);
        var context = new TrackingContext();
        var release = Signal();
        if (phase is "replace" or "stop")
        {
            Assert.AreEqual(32, await probe.ReadAsync());
            probe.ChannelOpen = phase == "stop";
            probe.Disposing = release.Task;
        }
        else if (phase == "open")
        {
            probe.Opening = release.Task;
        }
        else
        {
            probe.Read = async _ =>
            {
                await release.Task.WaitAsync(Limit).ConfigureAwait(false);
                return 0;
            };
        }
        Task work = context.Run(() => phase == "stop" ? probe.Transport.StopAsync() : probe.ReadAsync());
        Assert.IsFalse(work.IsCompleted);
        release.SetResult();
        await work.WaitAsync(Limit);
        Assert.AreEqual(0, context.Posts);
    }

    /// <summary>A depth observation cannot confirm a send or override a native failure after admission.</summary>
    [TestMethod]
    [DataRow("confirm", MessagePublicationDisposition.Confirmed, null)]
    [DataRow("cancel", MessagePublicationDisposition.Unknown, "messaging.publish.cancelled")]
    [DataRow("disconnect", MessagePublicationDisposition.Unknown, "messaging.publish.unknown")]
    [DataRow("unavailable", MessagePublicationDisposition.Rejected, "messaging.publish.unavailable")]
    public async Task CapacityDoesNotShareAChannelWithAConfirmedPublication(string result,
        MessagePublicationDisposition expected, string? code)
    {
        await using var probe = new QueueProbe(64, 8);
        Assert.AreEqual(32, await probe.ReadAsync());
        int sends = 0;
        var channel = Client.Create<IChannel>((name, _) =>
        {
            if (name == "BasicPublishAsync")
            {
                sends++;
                return result switch
                {
                    "cancel" => ValueTask.FromException(new OperationCanceledException()),
                    "disconnect" => ValueTask.FromException(new IOException("Lost confirmation")),
                    _ => ValueTask.CompletedTask
                };
            }
            return name == "DisposeAsync" ? ValueTask.CompletedTask : throw new InvalidOperationException(name);
        });
        var lanes = (System.Collections.IList)typeof(RabbitMqTransport)
            .GetField("publishers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(probe.Transport)!;
        if (result != "unavailable")
        {
            lanes.Add(Activator.CreateInstance(lanes.GetType().GetGenericArguments().Single(), channel));
        }
        var local = LocalApplicationIdentity.Capture();
        var message = MessageWire.Encode(new(Guid.NewGuid(), MessageKind.Event, new("fixture.number", 1),
            local.Application, local.Environment, DateTimeOffset.UtcNow, "1"u8.ToArray()));
        var outcome = await probe.Transport.PublishAsync(new(message, new("events"),
            MessageRecordPurpose.Application, 1, Guid.NewGuid()));
        Assert.AreEqual(result == "unavailable" ? 0 : 1, sends);
        Assert.AreEqual(expected, outcome.Disposition);
        Assert.AreEqual(code, outcome.SafeCode);
        Assert.AreEqual(result == "confirm" ? MessagePublicationFailure.None : MessagePublicationFailure.Transient,
            outcome.Failure);
        Assert.AreEqual(1, probe.Reads);
        await probe.Transport.StopAsync().WaitAsync(Limit);
        Assert.AreEqual(1, probe.ConnectionsClosed);
    }

    [TestMethod]
    public async Task CapacityCleanupSurfacesTheOriginalFaultAndStillClosesTheConnection()
    {
        var failure = new IOException("passive channel disposal failed");
        var probe = new QueueProbe(64, 8) { DisposeFault = failure };
        Assert.AreEqual(32, await probe.ReadAsync());
        var error = await Assert.ThrowsAsync<AggregateException>(() => probe.DisposeAsync().AsTask().WaitAsync(Limit));
        Assert.AreSame(failure, error.Flatten().InnerExceptions.Single());
        Assert.AreEqual(1, probe.Disposed);
        Assert.AreEqual(1, probe.ConnectionsClosed);
        Assert.IsFalse(probe.Transport.IsReady);
    }

    [TestMethod]
    public async Task CapacityObservationHasAnIndependentTimeout()
    {
        await using var probe = new QueueProbe(64, 8);
        probe.Read = async token =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return 0;
        };
        Assert.AreEqual(32, await probe.ReadAsync().WaitAsync(TimeSpan.FromSeconds(4)));
        Assert.IsTrue(probe.Transport.IsReady);
    }

    /// <summary>Controls the native queue declaration without creating another receiver or publisher.</summary>
    private sealed class QueueProbe : IAsyncDisposable
    {
        private readonly ServiceProvider provider;
        private readonly string queue;
        internal readonly RabbitMqTransport Transport;
        internal int Created, Reads, Disposed, ConnectionsClosed;
        internal Exception? DisposeFault;
        internal Task? Opening, Disposing;
        internal uint Depth;
        internal bool ChannelOpen = true;
        internal Func<CancellationToken, Task<uint>>? Read;

        internal QueueProbe(int limit, int prefetch, string profile = "single")
        {
            var local = LocalApplicationIdentity.Capture();
            var codec = new Codec();
            var options = new MessagingOptions();
            if (profile != "no-expiry")
            {
                options.DeliveryExpiryBindings = [new(local.Application, local.Environment, "Messaging", "events",
                    codec.Contract, new("event-window", 1, TimeSpan.FromSeconds(5)), "fixture")];
                options.DeliveryExpiryMaintenance = new(TimeSpan.FromSeconds(1), 256, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));
                options.MaintenanceCapabilities = ["fixture.maintain"];
            }
            MessageSubscriptionDefinition<int> Subscription(string alias) => new(alias, "Ledger", "events", codec,
                _ => throw new InvalidOperationException(), (_, _, _, _) =>
                    ValueTask.FromResult(new CapabilityTarget(local.Application, local.Environment)),
                ["fixture.handle"], new()
                {
                    Prefetch = prefetch,
                    Concurrency = 1
                });
            List<MessageRouteDefinition> routes = [new MessageRouteDefinition<int>("events", MessageKind.Event, codec,
                allowNoSubscribers: false, allowsFiniteDeliveryExpiry: true)];
            if (profile == "two-routes")
            {
                routes.Add(new MessageRouteDefinition<int>("completion", MessageKind.Event, codec));
            }
            var snapshot = new MessagingSnapshot(options, routes, [new("Messaging", "Ledger")], profile switch
            {
                "two-queues" => [Subscription("account"), Subscription("other")],
                "no-subscriber" => [],
                _ => [Subscription("account")]
            }, []);
            provider = CreateProvider("account", null, snapshot, limit);
            Transport = provider.GetRequiredService<RabbitMqTransport>();
            queue = RabbitMqTopology.GetSubscriptionQueue(provider.GetRequiredService<RabbitMqSettings>(),
                local.Application, local.Environment, "account");
            var connection = Client.Create<IConnection>((name, args) => name switch
            {
                "CreateChannelAsync" => Open(),
                "get_IsOpen" => profile != "offline",
                "DisposeAsync" => CloseConnection(),
                _ => throw new InvalidOperationException(name)
            });
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            typeof(RabbitMqTransport).GetField("connection", flags)!.SetValue(Transport, connection);
            typeof(RabbitMqTransport).GetField("ready", flags)!.SetValue(Transport, profile != "not-started");
        }

        private ValueTask CloseConnection()
        {
            ConnectionsClosed++;
            return ValueTask.CompletedTask;
        }

        private async Task<IChannel> Open()
        {
            Created++;
            if (Opening is not null)
            {
                await Opening.WaitAsync(Limit).ConfigureAwait(false);
            }
            ChannelOpen = true;
            return Client.Create<IChannel>((name, args) =>
            {
                switch (name)
                {
                    case "get_IsOpen":
                        return ChannelOpen;
                    case "DisposeAsync":
                        Disposed++;
                        return DisposeFault is null ? new ValueTask(Disposing ?? Task.CompletedTask) : ValueTask.FromException(DisposeFault);
                    case "MessageCountAsync":
                        Assert.AreEqual(queue, args[0]);
                        Reads++;
                        return Read?.Invoke((CancellationToken)args[1]!) ?? Task.FromResult(Depth);
                    default:
                        throw new InvalidOperationException(name);
                }
            });
        }

        internal Task<int> ReadAsync(CancellationToken token = default) =>
            ((IMessagePublicationCapacity)Transport).GetFiniteCapacityAsync(token).AsTask();

        public ValueTask DisposeAsync() => new(provider.DisposeAsync().AsTask().WaitAsync(Limit));
    }
}
