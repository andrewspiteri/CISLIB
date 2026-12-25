using System.Diagnostics.Metrics;
using CIS.Messaging;
using CIS.Metrics;
using CIS.Security;
using CIS.Tests.UnitTests.Metrics;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Messaging;

[TestClass]
public sealed class MessagingInstrumentationTests
{
    [TestMethod]
    public async Task ExpiryWarningsAreThrottledAtThirtySecondsAndBoundedOverRepeatedFailures()
    {
        await using var fixture = new PublicationUnitFixture(finite: true);
        var clock = new MetricsTestClock();
        using var logger = new WarningLog();
        var owner = new MessagingInstrumentation(fixture.Snapshot, clock, logger);
        owner.ExpiryMaintenanceSettled(null, null);
        Assert.AreEqual(1, logger.Calls);
        clock.AdvanceMilliseconds(29999);
        owner.ExpiryMaintenanceSettled(null, null);
        Assert.AreEqual(1, logger.Calls);
        clock.AdvanceMilliseconds(1);
        owner.ExpiryMaintenanceSettled(null, null);
        Assert.AreEqual(2, logger.Calls);
        for (int i = 0; i < 40; ++i)
        {
            clock.AdvanceMilliseconds(30000);
            owner.ExpiryMaintenanceSettled(null, null);
        }

        Assert.AreEqual(32, logger.Calls);
        Assert.AreEqual(LogLevel.Warning, logger.Level);
        Assert.AreEqual(18001, logger.Event);
        StringAssert.Contains(logger.Message, "messaging.expiry.maintenance_unconfirmed");
        logger.ThrowOnCreate = true;
        var unavailable = new MessagingInstrumentation(fixture.Snapshot, clock, logger);
        unavailable.ExpiryMaintenanceSettled(null, null);
        Assert.AreEqual(32, logger.Calls);
    }

    private sealed class WarningLog : ILoggerFactory, ILogger
    {
        internal int Calls
        {
            get; private set;
        }
        internal LogLevel Level
        {
            get; private set;
        }
        internal int Event
        {
            get; private set;
        }
        internal string? Message
        {
            get; private set;
        }
        internal bool ThrowOnCreate
        {
            get; set;
        }

        public ILogger CreateLogger(string categoryName) => ThrowOnCreate ? throw new InvalidOperationException() : this;
        public void AddProvider(ILoggerProvider provider) => throw new NotSupportedException();
        public bool IsEnabled(LogLevel logLevel) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Calls++;
            Level = logLevel;
            Event = eventId.Id;
            Message = formatter(state, exception);
        }

        public void Dispose()
        {
        }
    }

    [TestMethod]
    [DataRow("publish", "confirmed")]
    [DataRow("publish", "unknown")]
    [DataRow("publish", "cancelled")]
    [DataRow("consume", "retry")]
    [DataRow("consume", "duplicate")]
    [DataRow("consume", "failed")]
    [DataRow("rpc", "submission_unknown")]
    [DataRow("rpc", "invalid_response")]
    public async Task OneOwnedObservationBalancesActiveAndKeepsItsFirstActualOutcome(string kind, string outcome)
    {
        using var meter = new Meter("Messaging.Unit");
        await using var runtime = new MetricsRuntime(meter);
        using var listener = new MetricsTestListener(meter);
        var clock = new MetricsTestClock();
        var owner = new MessagingInstrumentation(Snapshot(), clock);
        owner.AttachMetrics(runtime);
        using MessageObservation operation = Capture(owner, kind);
        clock.AdvanceMilliseconds(1250);
        operation.Complete(outcome);
        operation.Complete("failed");
        operation.Dispose();
        string instrument = kind == "publish" ? "publish" : kind == "consume" ? "delivery" : "rpc";
        MetricsPoint point = listener.Points("cis.messaging." + instrument + ".duration").Single();
        Assert.AreEqual(1.25d, (double)point.Value);
        Assert.IsTrue(point.Tags.Any(tag => tag.Key == "outcome" && Equals(tag.Value, outcome)));
        MetricsPoint[] active = listener.Points("cis.messaging.active");
        CollectionAssert.AreEqual(new long[] { 1, -1 }, active.Select(item => (long)item.Value).ToArray());
        Assert.IsTrue(active.All(item => item.Tags.Single().Key == "kind" && Equals(item.Tags.Single().Value, kind)));
    }

    [TestMethod]
    public async Task LateAttachmentDoesNotReplayAnAlreadyAdmittedCallAndReservedReplyAliasAddsNoStream()
    {
        using var meter = new Meter("Messaging.Late");
        await using var runtime = new MetricsRuntime(meter);
        using var listener = new MetricsTestListener(meter);
        var owner = new MessagingInstrumentation(Snapshot());
        using MessageObservation before = owner.Delivery("A");
        owner.AttachMetrics(runtime);
        before.Complete("handled");
        using (MessageObservation reply = owner.Delivery(MessagingSystemSubscriptions.Replies))
        {
            reply.Complete("handled");
        }
        using (MessageObservation unknown = owner.Publish("unregistered"))
        {
            unknown.Complete("confirmed");
        }
        Assert.HasCount(0, listener.Points("cis.messaging.delivery.duration"));
        Assert.HasCount(0, listener.Points("cis.messaging.publish.duration"));
        Assert.HasCount(0, listener.Points("cis.messaging.active"));
    }

    [TestMethod]
    public async Task BacklogOmitsUnknownIncompleteAndStaleCountsWithoutScrapeTimeWork()
    {
        using var meter = new Meter("Messaging.Backlog");
        await using var runtime = new MetricsRuntime(meter);
        using var listener = new MetricsTestListener(meter);
        var clock = new MetricsTestClock();
        var owner = new MessagingInstrumentation(Snapshot(), clock);
        owner.AttachMetrics(runtime);
        listener.Collect();
        Assert.HasCount(0, listener.Points("cis.messaging.outbox.pending"));
        owner.Observe(new(DateTimeOffset.UnixEpoch, null, 2, false));
        listener.Collect();
        Assert.HasCount(0, listener.Points("cis.messaging.outbox.pending"));
        Assert.AreEqual(2d, (double)listener.Points("cis.messaging.outbox.oldest.age").Single().Value);
        owner.Observe(new(DateTimeOffset.UnixEpoch, 0, 0, true));
        listener.Collect();
        Assert.AreEqual(0d, (double)listener.Points("cis.messaging.outbox.pending").Single().Value);
        clock.AdvanceMilliseconds(6000);
        listener.Collect();
        Assert.HasCount(1, listener.Points("cis.messaging.outbox.pending"));
        owner.Observe(null);
        listener.Collect();
        Assert.HasCount(1, listener.Points("cis.messaging.outbox.pending"));
    }

    [TestMethod]
    public async Task DispositionsUseOnlyRegisteredLogicalSubscriptionsAndFixedCommittedCategories()
    {
        using var meter = new Meter("Messaging.Dispositions");
        await using var runtime = new MetricsRuntime(meter);
        using var listener = new MetricsTestListener(meter);
        var owner = new MessagingInstrumentation(Snapshot());
        owner.AttachMetrics(runtime);
        owner.Disposition("A", "retry");
        owner.Disposition("A", "terminal");
        owner.Disposition("A", "duplicate");
        owner.Disposition("A", "private-exception-text");
        owner.Disposition("unregistered", "retry");
        Assert.HasCount(3, listener.Points("cis.messaging.dispositions"));
        Assert.IsTrue(listener.Points("cis.messaging.dispositions").All(item => (long)item.Value == 1
            && item.Tags.All(tag => tag.Key is "subscription" or "disposition")));
    }

    [TestMethod]
    public async Task OneInstrumentationOwnerCannotBeAttachedToAnotherHost()
    {
        using var firstMeter = new Meter("Messaging.First");
        using var secondMeter = new Meter("Messaging.Second");
        await using var first = new MetricsRuntime(firstMeter);
        await using var second = new MetricsRuntime(secondMeter);
        var owner = new MessagingInstrumentation(Snapshot());
        owner.AttachMetrics(first);
        owner.AttachMetrics(first);
        Assert.ThrowsExactly<InvalidOperationException>(() => owner.AttachMetrics(second));
    }

    internal static MessagingSnapshot Snapshot()
    {
        var codec = new PublicationNumberCodec();
        return new(new MessagingOptions(),
            [new MessageRouteDefinition<int>("events", MessageKind.Event, codec), new MessageRouteDefinition<int>("commands", MessageKind.Command, codec)],
            [new("Messaging", "Ledger")],
            [new MessageSubscriptionDefinition<int>("A", "Ledger", "events", codec, _ => new DispatchHandler((_, _, _) => Task.CompletedTask),
                (_, _, _, _) => ValueTask.FromResult(new CapabilityTarget("server", "test")), ["test.handle"])],
            [new MessageRequestDefinition<int, int>("Query", "commands", codec, codec, MessageRequestMode.Query, "server", "test")]);
    }

    private static MessageObservation Capture(MessagingInstrumentation owner, string kind) => kind switch
    {
        "publish" => owner.Publish("events"),
        "consume" => owner.Delivery("A"),
        _ => owner.Rpc("Query")
    };
}
