using CIS.Messaging;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Messaging;

public sealed partial class MessagePublisherTests
{
    [TestMethod]
    public async Task FiniteSettlementDrainTimeoutPreservesConfirmationAndJoinsOwnedCleanup()
    {
        await using var fixture = new PublicationUnitFixture(finite: true);
        fixture.Script(Enumerable.Repeat(TransactionOutcome.Committed, 4).ToArray());
        using var caller = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Store.OnFiniteSettlement = async (_, token) =>
        {
            using CancellationTokenRegistration registration = token.Register(() => cancelled.TrySetResult());
            entered.TrySetResult();
            await release.Task;
            token.ThrowIfCancellationRequested();
            return new(MessagePublicationSchedulingDisposition.Updated, MessagePublicationEvidenceDisposition.Recorded);
        };

        Task<MessagePumpResult> pumping = fixture.Publisher.PumpAsync(caller.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(1, fixture.Broker.Calls);
            Assert.AreEqual(4, fixture.Transactions.CreatedTransactions.Count);
            fixture.Clock.Advance(fixture.Snapshot.Settings.DrainTimeout);
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(caller.IsCancellationRequested);
            Assert.IsFalse(pumping.IsCompleted);
            Assert.IsFalse(fixture.Transactions.CreatedTransactions[^1].DisposeRequested);
            Assert.IsFalse(fixture.Resources.TryAcquireBytes(PublicationUnitFixture.ByteCapacity, out _));
        }
        finally
        {
            release.TrySetResult();
        }

        MessagePumpResult result = await pumping.WaitAsync(TimeSpan.FromSeconds(5));
        MessagePublicationAttempt attempt = result.Attempts.Single();
        Assert.AreEqual(1, result.Confirmed);
        Assert.AreEqual(MessagePublicationDisposition.Confirmed, attempt.Result!.Disposition);
        Assert.AreEqual(MessagePublicationDisposition.Confirmed, fixture.Store.LastFiniteUpdate!.Result!.Disposition);
        Assert.AreEqual(MessagePublicationSchedulingDisposition.RecordUnavailable, attempt.FiniteSettlement!.Scheduling);
        Assert.AreEqual(MessagePublicationEvidenceDisposition.EvidenceUnavailable, attempt.FiniteSettlement.Evidence);
        Assert.IsTrue(attempt.SettlementFault is OperationCanceledException);
        Assert.AreSame(fixture.Transactions.CreatedTransactions[^1].Completion, attempt.SettlementCompletion);
        Assert.AreEqual(TransactionOutcome.NotCommitted, attempt.SettlementCompletion!.Outcome);
        Assert.IsFalse(caller.IsCancellationRequested);
        Assert.IsTrue(fixture.Transactions.CreatedTransactions.All(owner => owner.DisposeRequested
            && owner.Status == LocalTransactionStatus.Completed));
        using IDisposable allBytes = await fixture.Resources.AcquireAsync(PublicationUnitFixture.ByteCapacity);
    }

    [TestMethod]
    public async Task MessagingRuntimeContinuesAfterFiniteSettlementDrainTimeout()
    {
        await using var fixture = new PublicationUnitFixture(finite: true);
        fixture.Script(Enumerable.Repeat(TransactionOutcome.Committed, 24).ToArray());
        await using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        await using var dispatcher = new MessageDispatcher(services, fixture.Snapshot, fixture.Store,
            fixture.Transactions, fixture.Resources, fixture.Identity);
        await using var runtime = new MessagingRuntime(fixture.Snapshot, new(fixture.Snapshot), fixture.Store,
            fixture.Transactions, fixture.Broker, fixture.Resources, fixture.Outbox, fixture.Publisher,
            dispatcher, new(fixture.Snapshot), fixture.Identity, timeProvider: fixture.Clock);
        using var caller = new CancellationTokenSource();
        var settlementEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var settlementCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSettlement = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        MessageReservation first = fixture.Store.Rows.Single();
        EncodedMessage secondBody = MessageWire.Encode(new(Guid.NewGuid(), MessageKind.Command, fixture.Codec.Contract,
            fixture.Identity.Application, fixture.Identity.Environment, DateTimeOffset.UnixEpoch, "8"u8.ToArray()));
        MessageReservation second = first with
        {
            RecordId = Guid.NewGuid(),
            MessageId = secondBody.Envelope.MessageId,
            Destination = new("commands"),
            Digest = secondBody.Digest,
            EncodedLength = secondBody.Length,
            DeliveryExpiry = null
        };
        int reservations = 0;
        int secondSettlementOwner = -1;
        fixture.Store.OnReserve = request =>
        {
            int current = Interlocked.Increment(ref reservations);
            if (current == 1)
            {
                return [first with { Owner = request.Owner }];
            }
            if (current == 2)
            {
                Assert.IsFalse(runtime.IsReady, "The failed owned settlement must invalidate the store observation.");
                fixture.Store.Body = secondBody;
                return [second with { Owner = request.Owner }];
            }
            Assert.IsTrue(runtime.IsReady, "A successful later publication and store observation must restore readiness.");
            recovered.TrySetResult();
            return [];
        };
        fixture.Store.OnObserve = (_, _) => Task.FromResult(new MessageStoreObservation(fixture.Clock.GetUtcNow(), 0, null, true));
        fixture.Store.OnFiniteSettlement = async (_, token) =>
        {
            using CancellationTokenRegistration registration = token.Register(() => settlementCancelled.TrySetResult());
            settlementEntered.TrySetResult();
            await releaseSettlement.Task;
            token.ThrowIfCancellationRequested();
            return new(MessagePublicationSchedulingDisposition.Updated, MessagePublicationEvidenceDisposition.Recorded);
        };
        fixture.Broker.OnPublish = (publication, _) =>
        {
            if (fixture.Broker.Calls == 1)
            {
                Assert.AreEqual(first.MessageId, publication.Message.Envelope.MessageId);
            }
            else
            {
                Assert.AreEqual(2, fixture.Broker.Calls);
                Assert.AreEqual(second.MessageId, publication.Message.Envelope.MessageId);
                Assert.AreNotEqual(first.MessageId, publication.Message.Envelope.MessageId);
                CollectionAssert.AreEqual(secondBody.CopyBytes(), publication.Message.CopyBytes());
                secondSettlementOwner = fixture.Transactions.CreatedTransactions.Count;
            }
            return Task.FromResult(new MessagePublicationResult(MessagePublicationDisposition.Confirmed));
        };

        try
        {
            await runtime.StartAsync(caller.Token).WaitAsync(TimeSpan.FromSeconds(5));
            await settlementEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            fixture.Clock.Advance(fixture.Snapshot.Settings.DrainTimeout);
            await settlementCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(caller.IsCancellationRequested);
            Assert.IsFalse(fixture.Transactions.CreatedTransactions[^1].DisposeRequested);
            releaseSettlement.TrySetResult();
            fixture.Publisher.Wake();
            await recovered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(2, fixture.Broker.Calls);
            Assert.AreEqual(second.RecordId, fixture.Store.LastUpdate!.Reservation.RecordId);
            Assert.AreEqual(MessagePublicationDisposition.Confirmed, fixture.Store.LastUpdate.Result.Disposition);
            Assert.IsTrue(secondSettlementOwner >= 0);
            Assert.AreEqual(TransactionOutcome.Committed,
                fixture.Transactions.CreatedTransactions[secondSettlementOwner].Completion!.Outcome);
            Assert.AreEqual(TransactionOutcome.NotCommitted, fixture.Transactions.CreatedTransactions[4].Completion!.Outcome);
            Assert.IsTrue(runtime.IsReady);
        }
        finally
        {
            releaseSettlement.TrySetResult();
            await runtime.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.IsFalse(caller.IsCancellationRequested);
        Assert.IsTrue(fixture.Transactions.CreatedTransactions.All(owner => owner.DisposeRequested
            && owner.Status == LocalTransactionStatus.Completed));
    }

    [TestMethod]
    public async Task UnrelatedFiniteSettlementCancellationRemainsAnUnexpectedFault()
    {
        await using var fixture = new PublicationUnitFixture(finite: true);
        fixture.Script(Enumerable.Repeat(TransactionOutcome.Committed, 4).ToArray());
        using var caller = new CancellationTokenSource();
        using var unrelated = new CancellationTokenSource();
        unrelated.Cancel();
        var original = new OperationCanceledException(unrelated.Token);
        fixture.Store.OnFiniteSettlement = (_, token) =>
        {
            Assert.IsFalse(token.IsCancellationRequested);
            return Task.FromException<MessagePublicationOutcomeResult>(original);
        };

        OperationCanceledException observed = await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => fixture.Publisher.PumpAsync(caller.Token));

        Assert.AreSame(original, observed);
        Assert.IsFalse(caller.IsCancellationRequested);
        Assert.AreEqual(1, fixture.Broker.Calls);
        Assert.AreEqual(MessagePublicationDisposition.Confirmed, fixture.Store.LastFiniteUpdate!.Result!.Disposition);
        Assert.AreEqual(TransactionOutcome.NotCommitted, fixture.Transactions.CreatedTransactions[^1].Completion!.Outcome);
        Assert.IsTrue(fixture.Transactions.CreatedTransactions.All(owner => owner.DisposeRequested
            && owner.Status == LocalTransactionStatus.Completed));
        using IDisposable allBytes = await fixture.Resources.AcquireAsync(PublicationUnitFixture.ByteCapacity);
    }

    [TestMethod]
    public async Task FiniteSettlementTimeoutCannotHideAnUnexpectedOwnerDisposalFault()
    {
        await using var fixture = new PublicationUnitFixture(finite: true);
        fixture.Script(Enumerable.Repeat(TransactionOutcome.Committed, 4).ToArray());
        var original = new IOException("The publication owner disposal failed.");
        var transactions = new SettlementDisposeFaultFactory(fixture.Transactions, original);
        await using var publisher = new MessageOutboxPublisher(fixture.Snapshot, fixture.Store, transactions,
            fixture.Broker, fixture.Resources, fixture.Identity, fixture.Clock);
        fixture.Store.OnFiniteSettlement = (_, token) =>
        {
            fixture.Clock.Advance(fixture.Snapshot.Settings.DrainTimeout);
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new MessagePublicationOutcomeResult(
                MessagePublicationSchedulingDisposition.Updated, MessagePublicationEvidenceDisposition.Recorded));
        };

        IOException observed = await Assert.ThrowsExactlyAsync<IOException>(() => publisher.PumpAsync());

        Assert.AreSame(original, observed);
        Assert.AreEqual(1, fixture.Broker.Calls);
        Assert.AreEqual(MessagePublicationDisposition.Confirmed, fixture.Store.LastFiniteUpdate!.Result!.Disposition);
        Assert.AreEqual(4, fixture.Transactions.CreatedTransactions.Count);
        Assert.AreEqual(TransactionOutcome.NotCommitted, fixture.Transactions.CreatedTransactions[^1].Completion!.Outcome);
        Assert.IsTrue(fixture.Transactions.CreatedTransactions.All(owner => owner.DisposeRequested
            && owner.Status == LocalTransactionStatus.Completed));
        using IDisposable allBytes = await fixture.Resources.AcquireAsync(PublicationUnitFixture.ByteCapacity);
    }

    // This private boundary delegates the actual scripted owner before exposing its unexpected disposal fault.
    private sealed class SettlementDisposeFaultFactory(ILocalTransactionFactory inner, IOException fault) : ILocalTransactionFactory
    {
        private int owners;

        public async Task<ILocalTransaction> BeginAsync(string databaseName, CancellationToken cancellationToken = default)
        {
            ILocalTransaction owner = await inner.BeginAsync(databaseName, cancellationToken);
            return Wrap(owner);
        }

        public async Task<ILocalTransaction> BeginAsync(string databaseName, LocalTransactionOptions options,
            CancellationToken cancellationToken = default)
        {
            ILocalTransaction owner = await inner.BeginAsync(databaseName, options, cancellationToken);
            return Wrap(owner);
        }

        private ILocalTransaction Wrap(ILocalTransaction owner)
        {
            return Interlocked.Increment(ref owners) == 4 ? new SettlementDisposeFaultOwner(owner, fault) : owner;
        }
    }

    private sealed class SettlementDisposeFaultOwner(ILocalTransaction inner, IOException fault) : ILocalTransaction
    {
        public ILocalTransactionContext Context => inner.Context;
        public LocalTransactionStatus Status => inner.Status;
        public TransactionCompletion? Completion => inner.Completion;

        public Task<TransactionCompletion> CommitAsync(CancellationToken cancellationToken = default)
        {
            return inner.CommitAsync(cancellationToken);
        }

        public Task<TransactionCompletion> RollbackAsync()
        {
            return inner.RollbackAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync();
            throw fault;
        }
    }
}
