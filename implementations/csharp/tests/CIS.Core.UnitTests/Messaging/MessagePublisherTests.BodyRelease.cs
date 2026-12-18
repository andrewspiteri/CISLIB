using CIS.Messaging;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Messaging;

public sealed partial class MessagePublisherTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OnlyAnExplicitReadOnlyOptInReleasesTheBodyWithoutCommitting(bool readOnly)
    {
        await using var fixture = new PublicationUnitFixture(true, store: readOnly ? new ReadOnlyStore() : null);
        fixture.Script(Enumerable.Repeat(TransactionOutcome.Committed, 4).ToArray());
        fixture.Store.BeforeAdmissionReturn = () =>
        {
            var owners = fixture.Transactions.CreatedTransactions;
            Assert.AreEqual(3, owners.Count);
            Assert.IsTrue(owners[1].DisposeRequested);
            Assert.AreEqual(LocalTransactionStatus.Active, owners[2].Status);
        };

        MessagePublicationAttempt attempt = (await fixture.Publisher.PumpAsync()).Attempts.Single();

        var transactions = fixture.Transactions.CreatedTransactions;
        Assert.AreEqual(4, transactions.Count);
        Assert.IsTrue(transactions.All(owner => owner.DisposeRequested));
        Assert.IsTrue(transactions[0].CommitRequested);
        Assert.AreEqual(readOnly, transactions[1].RollbackRequested);
        Assert.AreEqual(!readOnly, transactions[1].CommitRequested);
        Assert.AreSame(transactions[1].Completion, attempt.ReadCompletion);
        Assert.AreEqual(readOnly ? TransactionOutcome.NotCommitted : TransactionOutcome.Committed, attempt.ReadCompletion!.Outcome);
        Assert.AreEqual(readOnly, attempt.ReadCompletion.RollbackConfirmed);
        Assert.IsTrue(transactions[2].CommitRequested);
        Assert.AreEqual(TransactionOutcome.Committed, attempt.AdmissionCompletion!.Outcome);
        Assert.IsTrue(transactions[3].CommitRequested);
        Assert.AreEqual(TransactionOutcome.Committed, attempt.SettlementCompletion!.Outcome);
        Assert.AreEqual(1, fixture.Broker.Calls);
        Assert.IsTrue(attempt.Published);
    }

    [TestMethod]
    [DataRow(TransactionOutcome.Unknown)]
    [DataRow(TransactionOutcome.NotCommitted)]
    public async Task StoresWithoutOptInStillRequireAKnownBodyCommit(TransactionOutcome outcome)
    {
        await using var fixture = new PublicationUnitFixture(true);
        fixture.Script(TransactionOutcome.Committed, outcome);

        MessagePublicationAttempt attempt = (await fixture.Publisher.PumpAsync()).Attempts.Single();

        Assert.IsTrue(fixture.Transactions.CreatedTransactions[1].CommitRequested);
        Assert.AreEqual(outcome, attempt.ReadCompletion!.Outcome);
        AssertNoAdmission(fixture, attempt);
    }

    [TestMethod]
    [DataRow("absent", "no finite body observation")]
    [DataRow("invalid", "inconsistent finite body evidence")]
    [DataRow("missing", "inconsistent finite body evidence")]
    [DataRow("unexpected", "inconsistent finite body evidence")]
    public async Task MalformedBodyEvidenceDisposesTheOwnerWithoutRequestingRelease(string fault, string reason)
    {
        var read = new TaskCompletionSource<MessagePublicationBodyRead>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = new PublicationUnitFixture(true, store: new ReadOnlyStore { PendingRead = read.Task });
        fixture.Script(TransactionOutcome.Committed, TransactionOutcome.Committed);
        var caller = new ProbeContext();

        Task<MessagePumpResult> pending = caller.StartPump(fixture.Publisher);
        read.SetResult(fault switch
        {
            "absent" => null!,
            "invalid" => new((MessagePublicationBodyDisposition)999),
            "missing" => new(MessagePublicationBodyDisposition.Available),
            _ => new(MessagePublicationBodyDisposition.Expired, fixture.Store.Body)
        });

        InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => pending);
        StringAssert.Contains(error.Message, reason);
        Assert.AreEqual(0, caller.Posts);
        var bodyOwner = fixture.Transactions.CreatedTransactions[1];
        Assert.IsTrue(bodyOwner.DisposeRequested);
        Assert.IsFalse(bodyOwner.RollbackRequested);
        Assert.IsFalse(bodyOwner.CommitRequested);
        Assert.AreEqual(0, fixture.Store.AdmissionCalls);
        Assert.AreEqual(0, fixture.Broker.Calls);
    }

    [TestMethod]
    [DataRow(MessagePublicationBodyDisposition.Expired)]
    [DataRow(MessagePublicationBodyDisposition.StaleFence)]
    [DataRow(MessagePublicationBodyDisposition.ContentUnavailable)]
    public async Task AConfirmedReleaseCannotMakeAnUnavailableBodyUsable(MessagePublicationBodyDisposition disposition)
    {
        await using var fixture = new PublicationUnitFixture(true, store: new ReadOnlyStore());
        fixture.Script(TransactionOutcome.Committed, TransactionOutcome.Committed);
        fixture.Store.FiniteBodyDisposition = disposition;

        MessagePublicationAttempt attempt = (await fixture.Publisher.PumpAsync()).Attempts.Single();

        Assert.AreEqual(disposition, attempt.BodyDisposition);
        Assert.AreEqual(disposition == MessagePublicationBodyDisposition.StaleFence, attempt.Stale);
        Assert.IsTrue(attempt.ReadCompletion!.RollbackConfirmed);
        AssertNoAdmission(fixture, attempt);
    }

    [TestMethod]
    public async Task AConfirmedReleaseStillRequiresTheReservedEnvelope()
    {
        await using var fixture = new PublicationUnitFixture(true, store: new ReadOnlyStore());
        fixture.Script(TransactionOutcome.Committed, TransactionOutcome.Committed);
        fixture.Store.Rows = [fixture.Store.Rows.Single() with { MessageId = Guid.NewGuid() }];

        MessagePublicationAttempt attempt = (await fixture.Publisher.PumpAsync()).Attempts.Single();

        Assert.AreEqual(MessagePublicationBodyDisposition.ContentUnavailable, attempt.BodyDisposition);
        Assert.IsTrue(attempt.ReadCompletion!.RollbackConfirmed);
        AssertNoAdmission(fixture, attempt);
    }

    [TestMethod]
    [DataRow("unknown")]
    [DataRow("wrong-reason")]
    [DataRow("unconfirmed")]
    [DataRow("primary-failure")]
    [DataRow("cleanup-failure")]
    [DataRow("rollback-only")]
    [DataRow("cancelled")]
    public async Task IncompleteOrVetoedReleaseCannotAuthorizeAnAvailableBody(string fault)
    {
        await using var fixture = new PublicationUnitFixture(true, store: new ReadOnlyStore());
        fixture.Script(TransactionOutcome.Committed, TransactionOutcome.Committed);
        using var stop = new CancellationTokenSource();
        TransactionCompletion? observed = null;
        await using var publisher = WithBodyRelease(fixture, async owner =>
        {
            if (fault == "rollback-only")
            {
                owner.Context.MarkRollbackOnly("test.participant_veto");
            }

            TransactionCompletion released = await owner.RollbackAsync();
            if (fault == "cancelled")
            {
                stop.Cancel();
            }

            var error = new TransactionError(TransactionErrorPhase.Rollback, "test.rollback", "Rollback failed.");
            var cleanup = new TransactionError(TransactionErrorPhase.ConnectionDispose, "test.cleanup", "Connection cleanup failed.");
            const TransactionOutcome noCommit = TransactionOutcome.NotCommitted;
            const TransactionEndReason rollback = TransactionEndReason.RollbackRequested;
            observed = fault switch
            {
                "unknown" => new(TransactionOutcome.Unknown, rollback, true, true, true),
                "wrong-reason" => new(noCommit, TransactionEndReason.UncommittedDisposal, false, true, true),
                "unconfirmed" => new(noCommit, rollback, false, true, false),
                "primary-failure" => new(noCommit, rollback, false, true, true, error),
                "cleanup-failure" => new(noCommit, rollback, false, true, true, cleanupErrors: [cleanup]),
                _ => released
            };
            return observed;
        });

        MessagePublicationAttempt attempt = (await publisher.PumpAsync(stop.Token)).Attempts.Single();

        Assert.IsNotNull(observed);
        Assert.AreSame(observed, attempt.ReadCompletion);
        Assert.AreEqual(MessagePublicationBodyDisposition.Available, attempt.BodyDisposition);
        AssertNoAdmission(fixture, attempt);
    }

    [TestMethod]
    public async Task ADelayedReleaseFinishesBeforeAdmissionWithoutCapturingTheCaller()
    {
        await using var fixture = new PublicationUnitFixture(true, store: new ReadOnlyStore());
        fixture.Script(Enumerable.Repeat(TransactionOutcome.Committed, 4).ToArray());
        var release = new TaskCompletionSource<TransactionCompletion>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var publisher = WithBodyRelease(fixture, _ => release.Task);
        var caller = new ProbeContext();

        Task<MessagePumpResult> pending = caller.StartPump(publisher);
        try
        {
            Assert.IsFalse(pending.IsCompleted);
            Assert.AreEqual(0, fixture.Store.AdmissionCalls);
            Assert.AreEqual(0, fixture.Broker.Calls);
        }
        finally
        {
            release.TrySetResult(await fixture.Transactions.CreatedTransactions[1].RollbackAsync());
        }

        Assert.AreEqual(1, (await pending.WaitAsync(TimeSpan.FromSeconds(5))).Confirmed);
        Assert.AreEqual(0, caller.Posts);
    }

    private static void AssertNoAdmission(PublicationUnitFixture fixture, MessagePublicationAttempt attempt)
    {
        Assert.AreEqual(2, fixture.Transactions.CreatedTransactions.Count);
        Assert.IsTrue(fixture.Transactions.CreatedTransactions[1].DisposeRequested);
        Assert.IsFalse(attempt.Published);
        Assert.IsNull(attempt.AdmissionCompletion);
        Assert.IsNull(attempt.SettlementCompletion);
        Assert.AreEqual(0, fixture.Store.AdmissionCalls);
        Assert.AreEqual(0, fixture.Broker.Calls);
        Assert.IsNull(fixture.Store.LastFiniteUpdate);
    }

    private static MessageOutboxPublisher WithBodyRelease(PublicationUnitFixture fixture,
        Func<ILocalTransaction, Task<TransactionCompletion>> release) =>
        new(fixture.Snapshot, fixture.Store, new BodyReleaseFactory(fixture.Transactions, release), fixture.Broker,
            fixture.Resources, fixture.Identity, fixture.Clock);

    /// <summary>Opts in through the interface while the ordinary fixture continues using the contract default.</summary>
    private sealed class ReadOnlyStore : PublicationStore, IMessageDeliveryExpiryStore
    {
        public bool IsPublicationBodyReadOnly => true;
        internal Task<MessagePublicationBodyRead>? PendingRead
        {
            get; init;
        }

        Task<MessagePublicationBodyRead> IMessageDeliveryExpiryStore.ReadReservedPublicationAsync(
            ILocalTransactionContext context, MessageReservation reservation, CancellationToken cancellationToken)
            => PendingRead ?? ReadReservedPublicationAsync(context, reservation, cancellationToken);
    }

    /// <summary>Controls only the body owner. Reservation, admission and outcome retain the ordinary scripted behavior.</summary>
    private sealed class BodyReleaseFactory(ILocalTransactionFactory inner, Func<ILocalTransaction, Task<TransactionCompletion>> release)
        : ILocalTransactionFactory
    {
        private int owners;

        public Task<ILocalTransaction> BeginAsync(string databaseName, CancellationToken cancellationToken = default)
            => BeginAsync(databaseName, new LocalTransactionOptions(), cancellationToken);

        public async Task<ILocalTransaction> BeginAsync(string databaseName, LocalTransactionOptions options,
            CancellationToken cancellationToken = default)
        {
            ILocalTransaction owner = await inner.BeginAsync(databaseName, options, cancellationToken);
            return Interlocked.Increment(ref owners) == 2 ? new BodyReleaseOwner(owner, release) : owner;
        }
    }

    /// <summary>Exposes explicit release evidence the ordinary script normalizes, such as an unconfirmed rollback.</summary>
    private sealed class BodyReleaseOwner(ILocalTransaction owner, Func<ILocalTransaction, Task<TransactionCompletion>> release)
        : ILocalTransaction
    {
        public ILocalTransactionContext Context => owner.Context;
        public LocalTransactionStatus Status => owner.Status;
        public TransactionCompletion? Completion => owner.Completion;
        public Task<TransactionCompletion> CommitAsync(CancellationToken cancellationToken = default) => owner.CommitAsync(cancellationToken);
        public Task<TransactionCompletion> RollbackAsync() => release(owner);
        public ValueTask DisposeAsync() => owner.DisposeAsync();
    }
}
