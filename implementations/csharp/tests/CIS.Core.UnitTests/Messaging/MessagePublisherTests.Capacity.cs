using CIS.Messaging;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Messaging;

public sealed partial class MessagePublisherTests
{
    [TestMethod]
    [DataRow(1, 1)]
    [DataRow(2, 2)]
    [DataRow(3, 3)]
    [DataRow(int.MaxValue, 3)]
    public async Task FiniteCreditBoundsTheReservationBeforeTheFirstTransaction(int allowance, int expected)
    {
        await using var fixture = new PublicationUnitFixture(true, options => options.PublisherBatchSize = 3);
        fixture.Script(Enumerable.Repeat(TransactionOutcome.Committed, 4).ToArray());
        var credit = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var publisher = WithCapacity(fixture, token => new(credit.Task.WaitAsync(token)));
        MessageReservationRequest? request = null;
        fixture.Store.OnReserve = value =>
        {
            request = value;
            return fixture.Store.Rows;
        };

        var caller = new ProbeContext();
        Task<MessagePumpResult> pending = caller.StartPump(publisher);
        try
        {
            Assert.IsFalse(pending.IsCompleted);
            Assert.AreEqual(0, fixture.Transactions.CreatedTransactions.Count);
            Assert.IsNull(request);
        }
        finally
        {
            credit.TrySetResult(allowance);
        }

        MessagePumpResult result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(0, caller.Posts);
        Assert.IsNotNull(request);
        Assert.AreEqual("Messaging", request.StoreAlias);
        Assert.AreEqual(expected, request.MaximumRecords);
        Assert.AreEqual(fixture.Snapshot.Settings.ReservationDuration, request.Duration);
        Assert.AreEqual(1, result.Confirmed);
        Assert.AreEqual(expected == 1, result.FilledBatch);
        Assert.AreEqual(1, fixture.Store.AdmissionCalls);
        Assert.AreEqual(TransactionOutcome.Committed, result.Attempts.Single().SettlementCompletion!.Outcome);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public async Task DelayedReservationSettlesWithoutPostingToTheCallerForEitherCreditPath(int allowance)
    {
        await using var fixture = new PublicationUnitFixture(true);
        fixture.Script(TransactionOutcome.Committed);
        var reservation = new TaskCompletionSource<IReadOnlyList<MessageReservation>>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Store.PendingReservation = reservation.Task;
        await using var publisher = WithCapacity(fixture, _ => new(allowance));
        var caller = new ProbeContext();

        Task<MessagePumpResult> pending = caller.StartPump(publisher);
        try
        {
            Assert.IsFalse(pending.IsCompleted);
            Assert.AreEqual(1, fixture.Transactions.CreatedTransactions.Count);
            Assert.IsFalse(fixture.Transactions.CreatedTransactions.Single().DisposeRequested);
        }
        finally
        {
            reservation.TrySetResult([]);
        }

        MessagePumpResult result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(0, caller.Posts);
        Assert.AreEqual(0, result.Reserved);
        Assert.IsFalse(result.FilledBatch);
        Assert.AreEqual(TransactionOutcome.Committed, result.ReservationCompletion!.Outcome);
        Assert.IsTrue(fixture.Transactions.CreatedTransactions.Single().DisposeRequested);
        Assert.AreEqual(0, fixture.Broker.Calls);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(3)]
    public async Task ZeroCreditLeavesFiniteWorkUnclaimedAndStillPublishesAnOrdinaryRecord(int batchSize)
    {
        await using var fixture = new PublicationUnitFixture(true, options => options.PublisherBatchSize = batchSize);
        await using var ordinary = new PublicationUnitFixture();
        fixture.Script(Enumerable.Repeat(TransactionOutcome.Committed, 7).ToArray());
        int probes = 0;
        await using var publisher = WithCapacity(fixture, _ => new(probes++ == 0 ? 0 : 1));
        var requests = new List<MessageReservationRequest>();
        fixture.Store.OnReserve = request =>
        {
            requests.Add(request);
            return request.StoreAlias is null ? ordinary.Store.Rows : fixture.Store.Rows;
        };

        // Ordinary traffic can use its own route until the next pump observes credit.
        EncodedMessage finite = fixture.Store.Body;
        fixture.Store.Body = ordinary.Store.Body;
        MessagePumpResult first = await publisher.PumpAsync();
        Assert.AreEqual(1, probes);
        Assert.IsNull(requests.Single().StoreAlias);
        Assert.AreEqual(batchSize, requests.Single().MaximumRecords);
        Assert.AreEqual(1, first.Confirmed);
        Assert.IsFalse(first.FilledBatch, "A zero-credit fallback cannot trigger immediate polling.");
        Assert.AreEqual(ordinary.Store.Rows.Single().RecordId, first.Attempts.Single().RecordId);
        Assert.AreEqual(0, fixture.Store.AdmissionCalls);
        Assert.IsNull(fixture.Store.LastFiniteUpdate);

        fixture.Store.Body = finite;
        MessagePumpResult next = await publisher.PumpAsync();
        Assert.AreEqual(2, probes);
        Assert.AreEqual(2, requests.Count);
        Assert.AreEqual("Messaging", requests[1].StoreAlias);
        Assert.AreEqual(1, requests[1].MaximumRecords);
        Assert.AreEqual(1, next.Confirmed);
        Assert.IsTrue(next.FilledBatch);
        Assert.AreEqual(fixture.Store.Rows.Single().RecordId, next.Attempts.Single().RecordId);
        Assert.AreEqual(1, fixture.Store.AdmissionCalls);
        Assert.AreEqual(2, fixture.Broker.Calls);
    }

    [TestMethod]
    [DataRow(0, "immutable metadata")]
    [DataRow(1, "bounded metadata reservation batch")]
    [DataRow(2, "immutable metadata")]
    public async Task PublisherRejectsStoreRowsOutsideTheCurrentCreditBeforeLoadingBodies(int credit, string reason)
    {
        await using var fixture = new PublicationUnitFixture(true, options => options.PublisherBatchSize = 4);
        fixture.Script(TransactionOutcome.Committed);
        await using var publisher = WithCapacity(fixture, _ => new(credit));
        MessageReservation row = fixture.Store.Rows.Single();
        fixture.Store.OnReserve = request =>
        {
            Assert.AreEqual(credit == 0 ? 4 : credit, request.MaximumRecords);
            Assert.AreEqual(credit == 0 ? null : "Messaging", request.StoreAlias);
            return credit switch
            {
                0 => [row],
                1 => [row, row with { RecordId = Guid.NewGuid() }],
                _ => [row with { Purpose = MessageRecordPurpose.Retry }]
            };
        };

        InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => publisher.PumpAsync());
        StringAssert.Contains(error.Message, reason);
        Assert.IsTrue(fixture.Transactions.CreatedTransactions.Single().DisposeRequested);
        Assert.AreEqual(0, fixture.Store.ReadCalls);
        Assert.AreEqual(0, fixture.Store.AdmissionCalls);
        Assert.AreEqual(0, fixture.Broker.Calls);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public async Task CapacityNeverAuthorizesLoadingAnInvalidEnvelope(int allowance)
    {
        await using var fixture = new PublicationUnitFixture(true);
        await using var publisher = WithCapacity(fixture, _ => new(allowance));
        MessageReservation source = fixture.Store.Rows.Single();
        fixture.Store.Rows = [allowance == 0
            ? source with { Destination = new("commands"), DeliveryExpiry = null, EncodedLength = 0 }
            : source with { EncodedLength = fixture.Snapshot.Settings.Limits.MaximumEnvelopeBytes + 1 }];
        fixture.Script(Enumerable.Repeat(TransactionOutcome.Committed, allowance == 0 ? 2 : 1).ToArray());

        MessagePublicationAttempt attempt = (await publisher.PumpAsync()).Attempts.Single();

        Assert.IsFalse(attempt.Published);
        Assert.AreEqual(0, fixture.Store.ReadCalls);
        Assert.AreEqual(0, fixture.Store.AdmissionCalls);
        Assert.AreEqual(0, fixture.Broker.Calls);
        Assert.IsNull(fixture.Store.LastFiniteUpdate);
        if (allowance == 0)
        {
            Assert.AreEqual(MessagePublicationFailure.Configuration, fixture.Store.LastUpdate!.Result.Failure);
            Assert.AreEqual(TransactionOutcome.Committed, attempt.SettlementCompletion!.Outcome);
        }
        else
        {
            Assert.AreEqual(MessagePublicationBodyDisposition.ContentUnavailable, attempt.BodyDisposition);
            Assert.IsNull(fixture.Store.LastUpdate);
            Assert.IsNull(attempt.SettlementCompletion);
        }
    }

    [TestMethod]
    public async Task NegativeCreditIsAProviderFaultBeforeAnyReservation()
    {
        await using var fixture = new PublicationUnitFixture(true);
        await using var publisher = WithCapacity(fixture, _ => new(-1));
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => publisher.PumpAsync());
        Assert.AreEqual(0, fixture.Transactions.CreatedTransactions.Count);
        Assert.AreEqual(0, fixture.Broker.Calls);
    }

    [TestMethod]
    public async Task CancellingTheCreditProbeOpensNoTransactionAndReleasesThePump()
    {
        await using var fixture = new PublicationUnitFixture(true);
        fixture.Script(Enumerable.Repeat(TransactionOutcome.Committed, 4).ToArray());
        int calls = 0;
        var pendingCredit = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var publisher = WithCapacity(fixture, token => ++calls == 1
            ? new(pendingCredit.Task.WaitAsync(token)) : new(1));
        using var cancellation = new CancellationTokenSource();
        Task<MessagePumpResult> pending = publisher.PumpAsync(cancellation.Token);
        try
        {
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreEqual(0, fixture.Transactions.CreatedTransactions.Count);
            Assert.AreEqual(0, fixture.Broker.Calls);
        }
        finally
        {
            pendingCredit.TrySetResult(0);
        }

        Assert.AreEqual(1, (await publisher.PumpAsync()).Confirmed);
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OnlyAnOptedInPublisherWithAFiniteStoreCanLimitTheBatch(bool finite)
    {
        await using var fixture = new PublicationUnitFixture(finite, options => options.PublisherBatchSize = 3);
        fixture.Script(Enumerable.Repeat(TransactionOutcome.Committed, finite ? 4 : 3).ToArray());
        await using var capable = WithCapacity(fixture, _ => throw new AssertFailedException("No finite store to probe."));
        fixture.Store.OnReserve = request =>
        {
            Assert.AreEqual(finite ? "Messaging" : null, request.StoreAlias);
            Assert.AreEqual(3, request.MaximumRecords);
            return fixture.Store.Rows;
        };

        MessageOutboxPublisher publisher = finite ? fixture.Publisher : capable;
        Assert.AreEqual(1, (await publisher.PumpAsync()).Confirmed);
        Assert.AreEqual(finite ? 1 : 0, fixture.Store.AdmissionCalls);
    }

    /// <summary>Uses the fixture's real outbox pump and gives its simulated broker one capacity probe.</summary>
    private static MessageOutboxPublisher WithCapacity(PublicationUnitFixture fixture,
        Func<CancellationToken, ValueTask<int>> probe) =>
        new(fixture.Snapshot, fixture.Store, fixture.Transactions, new CapacityBroker(fixture.Broker, probe),
            fixture.Resources, fixture.Identity, fixture.Clock);

    /// <summary>Detects whether a delayed broker probe or reservation captures the caller's synchronization context.</summary>
    private sealed class ProbeContext : SynchronizationContext
    {
        internal int Posts;

        internal Task<MessagePumpResult> StartPump(MessageOutboxPublisher publisher)
        {
            SynchronizationContext? previous = Current;
            try
            {
                SetSynchronizationContext(this);
                return publisher.PumpAsync();
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref Posts);
            base.Post(d, state);
        }
    }

    /// <summary>Controls the next finite allowance without replacing the fixture's publication evidence.</summary>
    private sealed class CapacityBroker(PublicationBroker broker, Func<CancellationToken, ValueTask<int>> probe)
        : IMessageDeliveryExpiryPublisher, IMessagePublicationCapacity
    {
        public ValueTask<int> GetFiniteCapacityAsync(CancellationToken cancellationToken) => probe(cancellationToken);

        public Task<MessagePublicationResult> PublishAsync(MessagePublication publication, CancellationToken cancellationToken = default)
            => broker.PublishAsync(publication, cancellationToken);
    }
}
