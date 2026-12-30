using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using CIS.Messaging;
using CIS.Messaging.RabbitMQ;
using CIS.Security;
using CIS.Security.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RabbitMQ.Client;

namespace CIS.Tests.IntegrationTests.Messaging;

/// <summary>Reproduces narrow channel-generation races without restarting a live broker between two ACKs.</summary>
/// <remarks>The TLS cases exercise real delivery. This fixture controls the exact broker callback, acknowledgement
/// and reconnection boundaries on the same transport to prove ordering and shutdown behavior.</remarks>
[TestClass]
[DoNotParallelize]
public sealed partial class RabbitMqOrderingBoundaryTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [TestMethod]
    public async Task OrderingRequiresRegisteredEventSubscriptionAndAValidSelector()
    {
        await using var missing = CreateProvider("missing", _ => "group");
        var bad = Assert.ThrowsExactly<ArgumentException>(() => missing.GetRequiredService<RabbitMqTransport>());
        Assert.Contains("registered event subscription", bad.Message);

        await using var wrong = CreateProvider("commands", _ => "group");
        Assert.ThrowsExactly<ArgumentException>(() => wrong.GetRequiredService<RabbitMqTransport>());
        var options = Options();
        options.OrderedSubscriptions.Add("events", null!);
        var selector = Assert.ThrowsExactly<ArgumentException>(() => options.Capture());
        Assert.Contains("ordering key selector", selector.Message);

        options.OrderedSubscriptions.Clear();
        options.OrderedSubscriptions[new string('x', 64)] = _ => "valid";
        _ = options.Capture();
        options.OrderedSubscriptions[new string('x', 65)] = _ => "invalid";
        Assert.ThrowsExactly<ArgumentException>(() => options.Capture());
    }

    [TestMethod]
    public async Task StaleBufferedTagsCannotRunOrSettleAfterAConnectionChange()
    {
        var release = Signal();
        var entered = Signal();
        var finished = Signal();
        var effect = new ConcurrentQueue<int>();
        await using var owner = new Consumer(_ => "same");
        await owner.StartAsync(async (delivery, token) =>
        {
            int value = await EnterAsync(delivery);
            effect.Enqueue(value);
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            await delivery.AcknowledgeAsync(token);
            finished.TrySetResult();
        });

        try
        {
            await owner.SendAsync(1);
            await entered.Task.WaitAsync(Limit);
            await owner.SendAsync(2);
            owner.Reconnect();
            release.SetResult();
            await owner.SendAsync(3);
            await finished.Task.WaitAsync(Limit);
        }
        finally
        {
            release.TrySetResult();
        }
        await owner.Transport.StopConsumersAsync().WaitAsync(Limit);
        CollectionAssert.AreEqual(new[] { 1, 3 }, effect.ToArray());
        CollectionAssert.AreEqual(new ulong[] { 3 }, owner.Settled.ToArray());
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(" ")]
    [DataRow("oversize")]
    public async Task InvalidKeyStopsBeforeTheHandlerAndSurfacesTheOriginalFailure(string invalid)
    {
        var owner = new Consumer(_ => invalid == "oversize" ? new string('x', 257) : invalid);
        int calls = 0;
        await owner.StartAsync(async (delivery, token) =>
        {
            _ = await EnterAsync(delivery);
            Interlocked.Increment(ref calls);
            await delivery.AcknowledgeAsync(token);
        });
        await owner.SendAsync(1);
        Assert.AreEqual("messaging.dispatch.failed", owner.Transport.FailureCode);
        await owner.SendAsync(2);
        Assert.AreEqual(0, calls);
        Assert.IsEmpty(owner.Settled);
        var error = await Assert.ThrowsExactlyAsync<ArgumentException>(() => owner.DisposeAsync().AsTask());
        Assert.AreEqual("orderingKey", error.ParamName);
    }

    [TestMethod]
    public async Task DefaultDispatchKeepsTheOriginalFailureAndDoesNotReleaseEarly()
    {
        var release = Signal();
        var owner = new Consumer(null);
        var fault = new InvalidDataException("dispatch failure");
        await owner.StartAsync(async (delivery, token) =>
        {
            Assert.IsFalse(delivery is IOrderedMessageDelivery);
            await release.Task.WaitAsync(token);
            throw fault;
        });
        Task work = owner.SendAsync(1);
        release.SetResult();
        Assert.AreSame(fault, await Assert.ThrowsExactlyAsync<InvalidDataException>(() => work));
        Assert.AreSame(fault, await Assert.ThrowsExactlyAsync<InvalidDataException>(() => owner.DisposeAsync().AsTask()));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task StopAndRequeueRetainAlreadyBufferedTags(bool requeue)
    {
        var release = Signal();
        var settled = Signal();
        int started = 0;
        int dispatched = 0;
        await using var owner = new Consumer(_ => "same");
        await owner.StartAsync(async (delivery, token) =>
        {
            Interlocked.Increment(ref dispatched);
            var ordered = Assert.IsInstanceOfType<IOrderedMessageDelivery>(delivery);
            Assert.IsTrue(MessageWire.TryDecode(delivery.Body, out var message, out _));
            if (!await ordered.EnterTurnAsync(message!.Envelope))
            {
                return;
            }
            Interlocked.Increment(ref started);
            await release.Task.WaitAsync(token);
            if (requeue)
            {
                await delivery.RequeueAsync(token);
            }
            else
            {
                await delivery.AcknowledgeAsync(token);
            }
            settled.TrySetResult();
        });
        try
        {
            for (int i = 1; i <= 8; i++)
            {
                await owner.SendAsync(i);
            }
            Task ninth = owner.SendAsync(9);
            if (!requeue)
            {
                Assert.IsFalse(owner.Transport.StopConsumersAsync().IsCompleted);
            }
            release.TrySetResult();
            await settled.Task.WaitAsync(Limit);
            await ninth;
            if (requeue)
            {
                Assert.AreEqual("messaging.ordered.requeued", owner.Transport.FailureCode);
                Assert.AreEqual(1UL, owner.Returned.Single());
            }
            await owner.Transport.StopConsumersAsync().WaitAsync(Limit);
            Assert.AreEqual(1, started);
            Assert.AreEqual(8, dispatched);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(true, false)]
    [DataRow(false, false)]
    public async Task NativeSettlementIsAwaitedAndDoesNotNeedTheCallingContext(bool acknowledge, bool deferIngress)
    {
        var context = new TrackingContext();
        await using var owner = new Consumer(_ => "A");
        var entered = new TaskCompletionSource<IMessageDelivery>(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.DelayNative = true;
        Task start = context.Run(() => owner.StartAsync(async (delivery, token) =>
        {
            _ = await EnterAsync(delivery).ConfigureAwait(false);
            Assert.IsNotNull(await delivery.GetNativeEvidenceAsync(token));
            entered.SetResult(delivery);
            if (acknowledge)
            {
                await delivery.AcknowledgeAsync(token).ConfigureAwait(false);
            }
            else
            {
                Assert.IsTrue(await delivery.QuarantineMalformedAsync("fixture.invalid", token).ConfigureAwait(false));
            }
        }));
        Assert.IsFalse(start.IsCompleted);
        owner.OpenChannel();
        await start;
        if (!deferIngress)
        {
            owner.EnableIngress();
        }
        Task send = context.Run(() => owner.SendAsync(1));
        if (deferIngress)
        {
            Assert.IsFalse(send.IsCompleted);
            owner.EnableIngress();
        }
        await send;
        IMessageDelivery admitted = await entered.Task.WaitAsync(Limit);
        Task drain = owner.Transport.StopConsumersAsync();
        Assert.IsFalse(drain.IsCompleted);
        owner.CompleteSettlement();
        await drain.WaitAsync(Limit);
        Assert.IsNull(owner.Transport.FailureCode);
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => admitted.GetNativeEvidenceAsync().AsTask());
        Assert.AreEqual(0, context.Posts);
    }

    [TestMethod]
    public async Task ReadyKeysRunInOrderUntilThePrefetchSlotsAreReturned()
    {
        var release = Signal();
        var completed = Signal();
        var order = new ConcurrentQueue<int>();
        var other = Signal();
        var lastReady = Signal();
        var context = new TrackingContext();
        await using var owner = new Consumer(envelope => Number(envelope) switch
        {
            1 or 2 => "A",
            3 => "a",
            _ => new string('B', 256)
        });
        await owner.StartAsync(async (delivery, token) =>
        {
            int value = await EnterAsync(delivery).ConfigureAwait(false);
            order.Enqueue(value);
            Assert.IsNotNull(await delivery.GetNativeEvidenceAsync(token));
            if (value == 12)
            {
                lastReady.SetResult();
            }
            if (value == 1)
            {
                await release.Task.WaitAsync(token).ConfigureAwait(false);
            }
            if (value == 3)
            {
                await other.Task.WaitAsync(token).ConfigureAwait(false);
            }
            await delivery.AcknowledgeAsync(token);
            if (value == 2)
            {
                completed.TrySetResult();
            }
        });
        try
        {
            for (int i = 1; i <= 8; i++)
            {
                await context.Run(() => owner.SendAsync(i));
            }
            CollectionAssert.AreEqual(new[] { 1, 3 }, order.ToArray());
            Task ninth = context.Run(() => owner.SendAsync(9));
            Assert.IsFalse(ninth.IsCompleted);
            other.SetResult();
            await ninth;
            for (int i = 10; i <= 12; i++)
            {
                await owner.SendAsync(i);
            }
            await lastReady.Task.WaitAsync(Limit);
            CollectionAssert.AreEqual(new[] { 1, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }, order.ToArray());
            release.SetResult();
            await completed.Task.WaitAsync(Limit);
        }
        finally
        {
            release.TrySetResult();
            other.TrySetResult();
        }
        await owner.Transport.StopConsumersAsync().WaitAsync(Limit);
        Assert.AreEqual(12, owner.Settled.Distinct().Count());
        Assert.AreEqual(2, order.Last());
        Assert.AreEqual(0, context.Posts);
    }

    private static async Task<int> EnterAsync(IMessageDelivery delivery)
    {
        var ordered = Assert.IsInstanceOfType<IOrderedMessageDelivery>(delivery);
        Assert.IsTrue(MessageWire.TryDecode(delivery.Body, out var message, out _));
        Assert.IsTrue(await ordered.EnterTurnAsync(message!.Envelope).ConfigureAwait(false));
        Assert.IsTrue(delivery.Body.IsEmpty);
        return Number(message.Envelope);
    }

    private static int Number(MessageEnvelope envelope) => JsonSerializer.Deserialize<int>(envelope.CopyPayload());

    private static RabbitMqOptions Options()
    {
        var identity = LocalApplicationIdentity.Capture();
        return new()
        {
            UserName = "service",
            Password = Guid.NewGuid().ToString("N"),
            EndpointNamespaces = [new(identity.Application, identity.Environment, "fixture")],
            SafeDeadLetteringVerified = true
        };
    }

    private static ServiceProvider CreateProvider(string alias, Func<MessageEnvelope, string>? orderBy,
        MessagingSnapshot? snapshot = null, int? queueLimit = null, RabbitMqOptions? broker = null)
    {
        var local = LocalApplicationIdentity.Capture();
        var options = broker ?? Options();
        if (queueLimit.HasValue)
        {
            options.MaximumQueueMessages = queueLimit.Value;
        }
        if (orderBy is not null)
        {
            options.OrderedSubscriptions.Add(alias, orderBy);
        }
        var selected = options.Capture();
        var security = new SecurityOptions { PolicyVersion = "native-turns" };
        security.Profiles.Add(new(selected.SecurityProfile, SecurityProfileKind.Native, SecurityProfileRoles.Inbound,
            authenticationScheme: "cis-rabbitmq", identityMappings:
            [
                new(new(selected.SubjectIssuer, selected.UserName), local.Application, local.Environment)
            ]));
        security.Capabilities.Add("fixture.handle");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCisSecurity(security);
        services.AddCisRabbitMqMessaging(options);
        var codec = new Codec();
        MessageSubscriptionDefinition<int> Subscription(string route) => new(route, "Ledger", route, codec,
            _ => throw new InvalidOperationException(), (_, _, _, _) =>
                ValueTask.FromResult(new CapabilityTarget(local.Application, local.Environment)), ["fixture.handle"]);
        services.AddSingleton(snapshot ?? new MessagingSnapshot(new MessagingOptions(),
            [new MessageRouteDefinition<int>("events", MessageKind.Event, codec), new MessageRouteDefinition<int>("commands", MessageKind.Command, codec)],
            [new("Messaging", "Ledger")], [Subscription("events"), Subscription("commands")], []));
        return services.BuildServiceProvider();
    }

    private sealed class Codec : IMessageCodec<int>
    {
        public MessageContract Contract { get; } = new("fixture.number", 1);

        public byte[] Encode(int value) => JsonSerializer.SerializeToUtf8Bytes(value);

        public bool TryDecode(MessageContract contract, ReadOnlyMemory<byte> json, out int value)
        {
            value = JsonSerializer.Deserialize<int>(json.Span);
            return contract == Contract;
        }
    }

    /// <summary>A pending key or full prefetch window must not need the caller's synchronization context to resume.</summary>
    private sealed class TrackingContext : SynchronizationContext
    {
        internal int Posts;

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref Posts);
            base.Post(d, state);
        }

        internal Task Run(Func<Task> action)
        {
            var original = Current;
            SetSynchronizationContext(this);
            try
            {
                return action();
            }
            finally
            {
                SetSynchronizationContext(original);
            }
        }
    }

    private sealed class Consumer : IAsyncDisposable
    {
        private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        private readonly ServiceProvider provider;
        private readonly string exchange;
        private readonly IChannel channel;
        private readonly bool ordered;
        private IAsyncBasicConsumer? consumer;
        private readonly TaskCompletionSource<IChannel> opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource settled = Signal();
        internal bool DelayNative
        {
            get; set;
        }

        internal Consumer(Func<MessageEnvelope, string>? selector)
        {
            ordered = selector is not null;
            provider = CreateProvider("events", selector);
            Transport = provider.GetRequiredService<RabbitMqTransport>();
            exchange = RabbitMqTopology.GetRouteExchange(provider.GetRequiredService<RabbitMqSettings>(), "events");
            channel = Client.Create<IChannel>(InvokeChannel);
            var connection = Client.Create<IConnection>((name, args) => name switch
            {
                "CreateChannelAsync" => Open(args),
                "get_IsOpen" => true,
                "DisposeAsync" => ValueTask.CompletedTask,
                _ => throw new InvalidOperationException(name)
            });
            Set("connection", connection);
        }

        internal RabbitMqTransport Transport
        {
            get;
        }
        internal ConcurrentQueue<ulong> Settled { get; } = new();
        internal ConcurrentQueue<ulong> Returned { get; } = new();

        private void Set(string name, object value)
            => typeof(RabbitMqTransport).GetField(name, Private)!.SetValue(Transport, value);

        internal void Reconnect() => Set("connectionGeneration", 1L);
        internal void OpenChannel() => opened.SetResult(channel);
        internal void CompleteSettlement() => settled.SetResult();

        internal void EnableIngress()
        {
            var ready = (TaskCompletionSource)typeof(RabbitMqTransport).GetField("dispatchReady", Private)!.GetValue(Transport)!;
            ready.SetResult();
        }

        private Task<IChannel> Open(object?[] args)
        {
            var options = Assert.IsInstanceOfType<CreateChannelOptions>(args[0]);
            Assert.AreEqual((ushort)(ordered ? 1 : 2), options.ConsumerDispatchConcurrency);
            return DelayNative ? opened.Task : Task.FromResult(channel);
        }

        private object InvokeChannel(string name, object?[] args)
        {
            switch (name)
            {
                case "BasicConsumeAsync":
                    consumer = Assert.IsInstanceOfType<IAsyncBasicConsumer>(args[6]);
                    string tag = (string)args[2]!;
                    return RegisterAsync(consumer, tag);
                case "BasicAckAsync":
                    Assert.IsFalse((bool)args[1]!);
                    Settled.Enqueue((ulong)args[0]!);
                    return DelayNative ? new ValueTask(settled.Task) : ValueTask.CompletedTask;
                case "BasicNackAsync":
                    Assert.IsFalse((bool)args[1]!);
                    Assert.AreEqual(!DelayNative, (bool)args[2]!);
                    Returned.Enqueue((ulong)args[0]!);
                    return DelayNative ? new ValueTask(settled.Task) : ValueTask.CompletedTask;
                case "get_IsOpen":
                    return true;
                case "BasicQosAsync":
                case "BasicCancelAsync":
                    return Task.CompletedTask;
                case "DisposeAsync":
                    return ValueTask.CompletedTask;
                default:
                    throw new InvalidOperationException(name);
            }
        }

        private static async Task<string> RegisterAsync(IAsyncBasicConsumer current, string tag)
        {
            await current.HandleBasicConsumeOkAsync(tag);
            return tag;
        }

        internal Task StartAsync(Func<IMessageDelivery, CancellationToken, Task> dispatch)
        {
            if (!DelayNative)
            {
                EnableIngress();
            }
            var start = typeof(RabbitMqTransport).GetMethod("StartConsumerAsync", Private)!;
            return ((Task)start.Invoke(Transport, ["events", "events", "queue", 2, 8, false, dispatch, CancellationToken.None])!)
                .WaitAsync(Limit);
        }

        internal Task SendAsync(int number)
        {
            var identity = LocalApplicationIdentity.Capture();
            var message = MessageWire.Encode(new(Guid.NewGuid(), MessageKind.Event, new("fixture.number", 1),
                identity.Application, identity.Environment, DateTimeOffset.UtcNow, JsonSerializer.SerializeToUtf8Bytes(number)));
            return consumer!.HandleBasicDeliverAsync("tag", (ulong)number, false, exchange, "",
                new BasicProperties { UserId = "service" }, message.CopyBytes(), CancellationToken.None).WaitAsync(Limit);
        }

        public ValueTask DisposeAsync() => new(provider.DisposeAsync().AsTask().WaitAsync(Limit));
    }

    public class Client : DispatchProxy
    {
        private Func<string, object?[], object>? invoke;

        internal static T Create<T>(Func<string, object?[], object> invoke) where T : class
        {
            T value = Create<T, Client>();
            ((Client)(object)value).invoke = invoke;
            return value;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            invoke!(targetMethod!.Name, args ?? []);
    }
}
