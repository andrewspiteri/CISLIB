using CIS.Messaging;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Messaging;

public sealed partial class MessagePublisherTests
{
    /// <summary>A full credit of one between partial heads neither spends nor restores the partial budget.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OrderedHeadsYieldAndRecheckWithinOneBatchUntilAnOrdinaryWake(bool overflow)
    {
        await using var host = new OrderedPublisherHost();
        PublicationUnitFixture fixture = host.Fixture;
        var empty = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var limits = new List<int>();
        int observations = 0;
        int startupThread = Environment.CurrentManagedThreadId;
        bool startupReturned = false;
        host.Credit = (turn, _) =>
        {
            Assert.AreEqual(observations, turn, "Observe the store before the next credit check.");
            Assert.IsTrue(fixture.Transactions.CreatedTransactions.All(owner => owner.DisposeRequested));
            Assert.IsTrue(turn == 1 || startupReturned || startupThread != Environment.CurrentManagedThreadId);
            return ValueTask.FromResult<MessagePublicationCapacity>(turn switch
            {
                2 => new(1, "events"),
                5 => new(3), // Only an ordinary poll may accept this fallback allowance.
                _ => new(3, "events")
            });
        };
        fixture.Store.OnReserve = request =>
        {
            limits.Add(request.MaximumRecords);
            if (limits.Count == 5)
            {
                return [];
            }

            return [FreshHead(fixture)];
        };
        fixture.Store.OnObserve = (_, _) =>
        {
            if (++observations == 5)
            {
                // Three partial heads are spent. Consume this coalesced wake in the ordinary idle path.
                host.Publisher.Wake();
            }
            else if (observations == 6)
            {
                empty.TrySetResult();
            }

            return Task.FromResult(new MessageStoreObservation(fixture.Clock.GetUtcNow(), overflow ? null : 1, 0.1, !overflow));
        };

        Task startup = host.Runtime.StartAsync(default);
        startupReturned = true;
        await startup.WaitAsync(ScheduleTimeout);
        await empty.Task.WaitAsync(ScheduleTimeout);
        await host.Runtime.StopAsync().WaitAsync(ScheduleTimeout);
        CollectionAssert.AreEqual(new[] { 3, 1, 3, 1, 3 }, limits);
        Assert.AreEqual(5, host.Probes);
        Assert.AreEqual(4, fixture.Broker.Calls);
        Assert.AreEqual(4, fixture.Store.AdmissionCalls);
        Assert.IsTrue(fixture.Transactions.CreatedTransactions.All(owner => owner.DisposeRequested));
    }

    /// <summary>Every settled grant, including a multi-head turn, needs a fresh post-commit observation.</summary>
    /// <example>Two confirmed heads spend two credits and share one observation, even with no cleanup work.</example>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OrderedBurstObservesAfterEveryConfirmedGrant(bool twoHeads)
    {
        await using var host = new OrderedPublisherHost(batchSize: 5);
        PublicationUnitFixture fixture = host.Fixture;
        var observed = new List<int>();
        var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Store.OnReserve = request =>
        {
            Assert.AreEqual(5 - fixture.Broker.Calls, request.MaximumRecords);
            MessageReservation row = FreshHead(fixture);
            // The scripted store can return two record fences over the same immutable bytes.
            return twoHeads && host.Probes == 2 ? [row, row with { RecordId = Guid.NewGuid() }] : [row];
        };
        fixture.Store.OnObserve = (_, _) =>
        {
            observed.Add(host.Probes);
            if (fixture.Broker.Calls == 5)
            {
                end.TrySetResult();
            }

            return Task.FromResult(IdleExpiryObservation(fixture, 5));
        };

        await host.Runtime.StartAsync(default).WaitAsync(ScheduleTimeout);
        await end.Task.WaitAsync(ScheduleTimeout);
        await host.Runtime.StopAsync().WaitAsync(ScheduleTimeout);
        Assert.AreEqual(twoHeads ? 4 : 5, host.Probes);
        CollectionAssert.AreEqual(Enumerable.Range(0, host.Probes + 1).ToArray(), observed);
        Assert.AreEqual(5, fixture.Store.AdmissionCalls);
        Assert.AreEqual(5, fixture.Broker.Calls);
        Assert.AreEqual(15 + host.Probes + observed.Count, fixture.Transactions.CreatedTransactions.Count);
        Assert.AreEqual(observed.Count, fixture.Transactions.CreatedTransactions.Count(owner => owner.RollbackRequested));
    }

    /// <summary>After an interior turn, a gap or lost confirmation must obtain a real observation and end the burst.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OrderedBurstObservesEmptyOrAmbiguousWorkBeforeWaiting(bool ambiguous)
    {
        await using var host = new OrderedPublisherHost(batchSize: 5);
        PublicationUnitFixture fixture = host.Fixture;
        var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observed = new List<int>();
        fixture.Store.OnReserve = _ => host.Probes == 3 && !ambiguous ? [] : [FreshHead(fixture)];
        fixture.Broker.OnPublish = (_, _) => Task.FromResult(host.Probes == 3
            ? new MessagePublicationResult(MessagePublicationDisposition.Unknown, MessagePublicationFailure.Transient)
            : new MessagePublicationResult(MessagePublicationDisposition.Confirmed));
        fixture.Store.OnObserve = (_, _) =>
        {
            observed.Add(host.Probes);
            if (host.Probes == 3)
            {
                end.TrySetResult();
            }

            return Task.FromResult(IdleExpiryObservation(fixture, 5));
        };

        await host.Runtime.StartAsync(default).WaitAsync(ScheduleTimeout);
        await end.Task.WaitAsync(ScheduleTimeout);
        await host.Runtime.StopAsync().WaitAsync(ScheduleTimeout);
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, observed);
        Assert.AreEqual(3, host.Probes);
        Assert.AreEqual(ambiguous ? 3 : 2, fixture.Broker.Calls);
    }

    /// <summary>The post-pump sample has an exact count and all three cleanup queues are known idle.</summary>
    private static MessageStoreObservation IdleExpiryObservation(PublicationUnitFixture fixture, int pending)
    {
        DateTimeOffset now = fixture.Clock.GetUtcNow();
        return new(now, pending, 0.1, true)
        {
            DeliveryExpiry = new(now, new(0, null), new(0, null), new(0, null), now)
        };
    }

    /// <summary>Issue distinct source and message identities for each confirmed ordered head.</summary>
    private static MessageReservation FreshHead(PublicationUnitFixture fixture)
    {
        EncodedMessage body = MessageWire.Encode(new(Guid.NewGuid(), MessageKind.Event, fixture.Codec.Contract,
            fixture.Identity.Application, fixture.Identity.Environment, DateTimeOffset.UnixEpoch, "7"u8.ToArray()));
        fixture.Store.Body = body;
        return fixture.Store.Rows.Single() with
        {
            RecordId = Guid.NewGuid(),
            MessageId = body.Envelope.MessageId,
            Digest = body.Digest,
            EncodedLength = body.Length
        };
    }

    /// <summary>A refreshed probe with no matching positive observation cannot open another reservation owner.</summary>
    [TestMethod]
    [DataRow(0, "events")]
    [DataRow(3, null)]
    [DataRow(3, "other")]
    public async Task OrderedRecheckCannotSpendPriorCreditOrFallback(int allowance, string? observedRoute)
    {
        await using var host = new OrderedPublisherHost();
        var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int observations = 0;
        host.Credit = (turn, _) => ValueTask.FromResult(turn == 1
            ? new MessagePublicationCapacity(3, "events") : new MessagePublicationCapacity(allowance, observedRoute));
        host.Fixture.Store.OnObserve = (_, _) =>
        {
            if (++observations == 3)
            {
                observed.TrySetResult();
            }

            return Task.FromResult(IdleExpiryObservation(host.Fixture, 5));
        };

        await host.Runtime.StartAsync(default).WaitAsync(ScheduleTimeout);
        await observed.Task.WaitAsync(ScheduleTimeout);
        await host.Runtime.StopAsync().WaitAsync(ScheduleTimeout);
        Assert.AreEqual(2, host.Probes);
        Assert.AreEqual(1, host.Fixture.Broker.Calls);
        Assert.AreEqual(7, host.Fixture.Transactions.CreatedTransactions.Count);
    }

    /// <summary>Shutdown cancels an outstanding credit read after all owners from the first head have drained.</summary>
    [TestMethod]
    public async Task OrderedRecheckStopsBeforeTakingANewLease()
    {
        await using var host = new OrderedPublisherHost();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var credit = new TaskCompletionSource<MessagePublicationCapacity>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Credit = (turn, token) =>
        {
            if (turn == 1)
            {
                return ValueTask.FromResult(new MessagePublicationCapacity(3, "events"));
            }

            entered.TrySetResult();
            return new(credit.Task.WaitAsync(token));
        };

        await host.Runtime.StartAsync(default).WaitAsync(ScheduleTimeout);
        await entered.Task.WaitAsync(ScheduleTimeout);
        await host.Runtime.StopAsync().WaitAsync(ScheduleTimeout);
        Assert.AreEqual(2, host.Probes);
        Assert.AreEqual(6, host.Fixture.Transactions.CreatedTransactions.Count);
        Assert.IsTrue(host.Fixture.Transactions.CreatedTransactions.All(owner => owner.DisposeRequested));
    }

    /// <summary>Partial grants require fresh ordered work, exact confirmations, durable evidence and eligible backlog.</summary>
    [TestMethod]
    [DataRow("ordinary", 1)]
    [DataRow("fallback", 1)]
    [DataRow("other-probe", 1)]
    [DataRow("other-head", 2)]
    [DataRow("retry", 1)]
    [DataRow("delayed", 1)]
    [DataRow("unknown-backlog", 1)]
    [DataRow("empty-backlog", 1)]
    [DataRow("empty-grant", 0)]
    [DataRow("expired", 0)]
    [DataRow("deferred", 0)]
    [DataRow("cancelled", 1)]
    [DataRow("unknown-send", 1)]
    [DataRow("rejected", 1)]
    [DataRow("stale", 2)]
    [DataRow("conflict", 2)]
    [DataRow("unknown-settlement", 1)]
    [DataRow("failed-settlement", 1)]
    public async Task OrderedPartialGrantPreservesIdleWhenEvidenceIsInsufficient(string scenario, int publications)
    {
        TransactionOutcome settlement = scenario switch
        {
            "unknown-settlement" => TransactionOutcome.Unknown,
            "failed-settlement" => TransactionOutcome.NotCommitted,
            _ => TransactionOutcome.Committed
        };
        await using var host = new OrderedPublisherHost(ordered: scenario != "ordinary", settlement: settlement);
        PublicationUnitFixture fixture = host.Fixture;
        using IDisposable? held = scenario == "deferred"
            ? await fixture.Resources.AcquireAsync(PublicationUnitFixture.ByteCapacity) : null;
        MessageReservation row = fixture.Store.Rows.Single();
        switch (scenario)
        {
            case "fallback":
            case "other-probe":
                host.Credit = (_, _) => ValueTask.FromResult(new MessagePublicationCapacity(3,
                    scenario == "fallback" ? null : "other"));
                break;
            case "other-head":
                fixture.Store.Rows = [row, row with { RecordId = Guid.NewGuid(), Destination = new("completion") }];
                break;
            case "retry":
                fixture.Store.Rows = [row with { AttemptCount = 2 }];
                break;
            case "delayed":
            case "unknown-backlog":
            case "empty-backlog":
                fixture.Store.OnObserve = (_, _) => Task.FromResult(new MessageStoreObservation(DateTimeOffset.UnixEpoch,
                    scenario == "delayed" ? 1 : scenario == "empty-backlog" ? 0 : null,
                    scenario == "empty-backlog" ? 0 : null, scenario != "unknown-backlog"));
                break;
            case "empty-grant":
                fixture.Store.Rows = [];
                break;
            case "expired":
                fixture.Store.AdmissionDisposition = MessagePublicationAdmissionDisposition.Expired;
                break;
            case "cancelled":
                fixture.Broker.OnPublish = (_, token) =>
                {
                    fixture.Clock.Advance(TimeSpan.FromSeconds(5));
                    Assert.IsTrue(token.IsCancellationRequested);
                    return Task.FromResult(new MessagePublicationResult(MessagePublicationDisposition.Confirmed));
                };
                break;
            case "unknown-send":
            case "rejected":
                fixture.Broker.OnPublish = (_, _) => Task.FromResult(new MessagePublicationResult(
                    scenario == "rejected" ? MessagePublicationDisposition.Rejected : MessagePublicationDisposition.Unknown,
                    MessagePublicationFailure.Transient));
                break;
            case "stale":
            case "conflict":
                fixture.Store.Rows = [row, row with { RecordId = Guid.NewGuid() }];
                fixture.Store.OnFiniteSettlement = (update, _) =>
                {
                    bool second = update.Admission.Reservation.RecordId != row.RecordId;
                    return Task.FromResult(new MessagePublicationOutcomeResult(
                        second && scenario == "stale" ? MessagePublicationSchedulingDisposition.StaleFence
                            : MessagePublicationSchedulingDisposition.Updated,
                        second && scenario == "conflict" ? MessagePublicationEvidenceDisposition.Conflict
                            : MessagePublicationEvidenceDisposition.Recorded));
                };
                break;
        }

        await host.Runtime.StartAsync(default).WaitAsync(ScheduleTimeout);
        // All scripted owners complete synchronously. An existing waiter rejects a second one without a sleep.
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => host.Publisher.WaitForWorkAsync(new CancellationToken(canceled: true)));
        Assert.AreEqual(1, host.Probes);
        Assert.AreEqual(publications, fixture.Broker.Calls);
    }

    /// <summary>Separate publication schedules own their delays even after a confirmed ordered head.</summary>
    [TestMethod]
    public async Task OrderedPartialGrantPreservesTheExplicitSchedule()
    {
        var schedule = new TestSchedule(TimeSpan.FromSeconds(1)) { Read = _ => TimeSpan.Zero };
        await using var host = new OrderedPublisherHost(schedule: schedule);
        await host.Runtime.StartAsync(default).WaitAsync(ScheduleTimeout);
        Assert.AreEqual(2, schedule.Samples);
        Assert.AreEqual(1, host.Probes);
        Assert.AreEqual(1, host.Fixture.Broker.Calls);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => host.Publisher.WaitForWorkAsync(new CancellationToken(canceled: true)));
    }

    /// <summary>Uses the real hosted loop with the existing scripted owners and a credit source per pump.</summary>
    private sealed class OrderedPublisherHost : IAsyncDisposable
    {
        private readonly ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        private readonly MessageDispatcher dispatcher;
        internal readonly PublicationUnitFixture Fixture;
        internal readonly MessageOutboxPublisher Publisher;
        internal readonly MessagingRuntime Runtime;
        internal int Probes;
        internal Func<int, CancellationToken, ValueTask<MessagePublicationCapacity>> Credit;

        internal OrderedPublisherHost(bool ordered = true, TransactionOutcome settlement = TransactionOutcome.Committed,
            IMessagePublicationSchedule? schedule = null, int batchSize = 3)
        {
            Credit = (_, _) => ValueTask.FromResult(new MessagePublicationCapacity(batchSize, "events"));
            Fixture = new(true, options =>
            {
                options.PublisherBatchSize = batchSize;
                options.IdlePollInterval = TimeSpan.FromMinutes(1);
            }, ordered ? new OrderedStore() : new PublicationStore());
            TransactionOutcome[] outcomes = Enumerable.Repeat(TransactionOutcome.Committed, 32).ToArray();
            outcomes[4] = settlement; // Startup observation, reservation, body, admission, then settlement.
            Fixture.Script(outcomes);
            Fixture.Store.OnObserve = (_, _) => Task.FromResult(new MessageStoreObservation(DateTimeOffset.UnixEpoch, 1, 1, true));

            dispatcher = new(services, Fixture.Snapshot, Fixture.Store, Fixture.Transactions, Fixture.Resources, Fixture.Identity);
            Publisher = new(Fixture.Snapshot, Fixture.Store, Fixture.Transactions, new OrderedBroker(this),
                Fixture.Resources, Fixture.Identity, Fixture.Clock);
            Runtime = new(Fixture.Snapshot, new(Fixture.Snapshot), Fixture.Store, Fixture.Transactions,
                Fixture.Broker, Fixture.Resources, Fixture.Outbox, Publisher, dispatcher, new(Fixture.Snapshot),
                Fixture.Identity, timeProvider: Fixture.Clock, schedule: schedule);
        }

        public async ValueTask DisposeAsync()
        {
            await Runtime.DisposeAsync().AsTask().WaitAsync(ScheduleTimeout);
            await dispatcher.DisposeAsync();
            await Publisher.DisposeAsync();
            await Fixture.DisposeAsync();
            await services.DisposeAsync();
        }
    }

    private sealed class OrderedStore : PublicationStore, IOrderedMessagePublicationStore
    {
        public string OrderedPublicationRoute => "events";
    }

    private sealed class OrderedBroker(OrderedPublisherHost host) : IMessageDeliveryExpiryPublisher, IObservedMessagePublicationCapacity
    {
        public ValueTask<MessagePublicationCapacity> ObserveFiniteCapacityAsync(CancellationToken cancellationToken)
            => host.Credit(++host.Probes, cancellationToken);

        public Task<MessagePublicationResult> PublishAsync(MessagePublication publication, CancellationToken cancellationToken = default)
            => host.Fixture.Broker.PublishAsync(publication, cancellationToken);
    }
}
