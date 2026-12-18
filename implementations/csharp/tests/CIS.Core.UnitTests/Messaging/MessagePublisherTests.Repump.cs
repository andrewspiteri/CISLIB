using CIS.Messaging;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Messaging;

public sealed partial class MessagePublisherTests
{
    [TestMethod]
    public async Task HostedPublisherChecksFreshCreditAsSoonAsASmallerGrantSettles()
    {
        await using var fixture = new PublicationUnitFixture(true, options =>
        {
            options.PublisherBatchSize = 32;
            options.IdlePollInterval = TimeSpan.FromMinutes(1);
        });
        // Startup, one finite publication and its observation, then one empty ordinary poll and observation.
        fixture.Script(Enumerable.Repeat(TransactionOutcome.Committed, 8).ToArray());
        int observations = 0;
        int probes = 0;
        var emptyObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var publisher = WithCapacity(fixture, _ =>
        {
            Assert.AreEqual(++probes, observations, "Observe the store before requesting another grant.");
            Assert.IsTrue(fixture.Transactions.CreatedTransactions.All(owner => owner.DisposeRequested));
            return new(probes == 1 ? 1 : 0);
        });
        fixture.Store.OnObserve = (_, _) =>
        {
            if (++observations == 3)
            {
                emptyObserved.TrySetResult();
            }
            return Task.FromResult(new MessageStoreObservation(fixture.Clock.GetUtcNow(), 0, null, true));
        };
        var requests = new List<MessageReservationRequest>();
        fixture.Store.OnReserve = request =>
        {
            requests.Add(request);
            return request.StoreAlias is null ? [] : fixture.Store.Rows;
        };
        await using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        await using var dispatcher = new MessageDispatcher(services, fixture.Snapshot, fixture.Store,
            fixture.Transactions, fixture.Resources, fixture.Identity);
        await using var runtime = new MessagingRuntime(fixture.Snapshot, new(fixture.Snapshot), fixture.Store,
            fixture.Transactions, fixture.Broker, fixture.Resources, fixture.Outbox, publisher,
            dispatcher, new(fixture.Snapshot), fixture.Identity, timeProvider: fixture.Clock);

        await runtime.StartAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        // No Wake signal. A configured idle wait here would time out the test.
        await emptyObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await runtime.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(2, probes);
        Assert.AreEqual(2, requests.Count);
        Assert.AreEqual("Messaging", requests[0].StoreAlias);
        Assert.AreEqual(1, requests[0].MaximumRecords);
        Assert.IsNull(requests[1].StoreAlias);
        Assert.AreEqual(32, requests[1].MaximumRecords);
        Assert.AreEqual(1, fixture.Broker.Calls);
        Assert.AreEqual(1, fixture.Store.AdmissionCalls);
        Assert.AreEqual(3, observations);
    }

    [TestMethod]
    public async Task FatalStoreObservationAfterAFullPublicationStopsBeforeRepumpingAndSurfacesOnDisposal()
    {
        await using var fixture = new PublicationUnitFixture(true, options => options.PublisherBatchSize = 1);
        fixture.Script(Enumerable.Repeat(TransactionOutcome.Committed, 6).ToArray());
        await using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        await using var dispatcher = new MessageDispatcher(services, fixture.Snapshot, fixture.Store,
            fixture.Transactions, fixture.Resources, fixture.Identity);
        var runtime = new MessagingRuntime(fixture.Snapshot, new(fixture.Snapshot), fixture.Store,
            fixture.Transactions, fixture.Broker, fixture.Resources, fixture.Outbox, fixture.Publisher,
            dispatcher, new(fixture.Snapshot), fixture.Identity, timeProvider: fixture.Clock);
        var fault = new InvalidOperationException("The store returned inconsistent observation data.");
        int observations = 0;
        fixture.Store.OnObserve = (_, _) => ++observations == 1
            ? Task.FromResult(new MessageStoreObservation(fixture.Clock.GetUtcNow(), 0, null, true))
            : throw fault;

        await runtime.StartAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        bool readyAfterBatch = runtime.IsReady;
        AggregateException disposal = await Assert.ThrowsExactlyAsync<AggregateException>(
            () => runtime.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.AreSame(fault, disposal.Flatten().InnerExceptions.Single());
        Assert.IsFalse(readyAfterBatch);
        Assert.AreEqual(2, observations);
        Assert.AreEqual(1, fixture.Broker.Calls);
        Assert.AreEqual(6, fixture.Transactions.CreatedTransactions.Count);
        Assert.IsTrue(fixture.Transactions.CreatedTransactions.All(owner => owner.DisposeRequested));
    }

    [TestMethod]
    [DataRow(true, 1, MessagePublicationDisposition.Confirmed, true, TransactionOutcome.Committed, true)]
    [DataRow(false, 1, MessagePublicationDisposition.Confirmed, true, TransactionOutcome.Committed, true)]
    [DataRow(true, 2, MessagePublicationDisposition.Confirmed, true, TransactionOutcome.Committed, false)]
    [DataRow(true, 1, MessagePublicationDisposition.Rejected, true, TransactionOutcome.Committed, false)]
    [DataRow(true, 1, MessagePublicationDisposition.Unknown, true, TransactionOutcome.Committed, false)]
    [DataRow(true, 2, MessagePublicationDisposition.Confirmed, false, TransactionOutcome.Committed, false)]
    [DataRow(true, 1, MessagePublicationDisposition.Confirmed, true, TransactionOutcome.Unknown, false)]
    [DataRow(true, 1, MessagePublicationDisposition.Confirmed, true, TransactionOutcome.NotCommitted, false)]
    public async Task HostedPublisherRepumpsOnlyFullConfirmedSettledBatches(bool finite, int batchSize,
        MessagePublicationDisposition disposition, bool updated, TransactionOutcome settlement, bool repump)
    {
        await using var fixture = new PublicationUnitFixture(finite, options =>
        {
            options.PublisherBatchSize = batchSize;
            options.IdlePollInterval = TimeSpan.FromMinutes(1);
        });
        if (!updated)
        {
            // Both native calls confirm the same bytes under distinct record fences. Only one update sticks.
            MessageReservation row = fixture.Store.Rows.Single();
            fixture.Store.Rows = [row, row with { RecordId = Guid.NewGuid() }];
            fixture.Store.OnFiniteSettlement = (update, _) => Task.FromResult(new MessagePublicationOutcomeResult(
                update.Admission.Reservation.RecordId == row.RecordId
                    ? MessagePublicationSchedulingDisposition.Updated
                    : MessagePublicationSchedulingDisposition.StaleFence, MessagePublicationEvidenceDisposition.Recorded));
        }
        // Startup observation and reservation, body/optional admission/settlement per row, observation, empty poll and observation.
        int throughFinalSettlement = 2 + fixture.Store.Rows.Count * (finite ? 3 : 2);
        fixture.Script(Enumerable.Repeat(TransactionOutcome.Committed, throughFinalSettlement - 1)
            .Append(settlement).Concat(Enumerable.Repeat(TransactionOutcome.Committed, 3)).ToArray());
        await using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        await using var dispatcher = new MessageDispatcher(services, fixture.Snapshot, fixture.Store,
            fixture.Transactions, fixture.Resources, fixture.Identity);
        await using var runtime = new MessagingRuntime(fixture.Snapshot, new(fixture.Snapshot), fixture.Store,
            fixture.Transactions, fixture.Broker, fixture.Resources, fixture.Outbox, fixture.Publisher,
            dispatcher, new(fixture.Snapshot), fixture.Identity, timeProvider: fixture.Clock);
        fixture.Broker.OnPublish = (_, _) => Task.FromResult(disposition == MessagePublicationDisposition.Confirmed
            ? new MessagePublicationResult(disposition)
            : new MessagePublicationResult(disposition, MessagePublicationFailure.Transient));
        var emptyObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int observations = 0;
        int reservations = 0;
        int startupThread = Environment.CurrentManagedThreadId;
        bool startupReturned = false;
        bool repumpedInline = false;
        fixture.Store.OnObserve = (_, _) =>
        {
            if (++observations == 3)
            {
                emptyObserved.TrySetResult();
            }
            return Task.FromResult(new MessageStoreObservation(fixture.Clock.GetUtcNow(), 0, null, true));
        };
        fixture.Store.OnReserve = _ =>
        {
            Assert.AreEqual(++reservations, observations, "Observe the store before each subsequent pump.");
            if (reservations == 1)
            {
                return fixture.Store.Rows;
            }
            repumpedInline = Environment.CurrentManagedThreadId == startupThread && !startupReturned;
            return [];
        };

        Task startup = runtime.StartAsync(CancellationToken.None);
        startupReturned = true;
        await startup.WaitAsync(TimeSpan.FromSeconds(5));
        if (!repump)
        {
            // All fixture operations complete synchronously. An existing idle waiter rejects a second one,
            // even with a pre-cancelled token. This proves backoff without a wall-clock sleep.
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => fixture.Publisher.WaitForWorkAsync(new CancellationToken(canceled: true)));
            Assert.AreEqual(1, reservations);
            fixture.Publisher.Wake();
        }
        await emptyObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(repumpedInline);
        Assert.AreEqual(2, reservations);
        Assert.AreEqual(fixture.Store.Rows.Count, fixture.Broker.Calls);
        Assert.IsTrue(runtime.IsReady);
        await runtime.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(fixture.Transactions.CreatedTransactions.All(owner => owner.DisposeRequested));
    }
}
