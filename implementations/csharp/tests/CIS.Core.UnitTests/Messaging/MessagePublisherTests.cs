using System.Data.Common;
using CIS.Messaging;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Messaging;

[TestClass]
[DoNotParallelize]
public sealed partial class MessagePublisherTests
{
    [TestMethod]
    [DataRow("undefined")]
    [DataRow("missing")]
    [DataRow("expired")]
    [DataRow("foreign")]
    [DataRow("sequence")]
    [DataRow("early")]
    [DataRow("deadline")]
    [DataRow("lease")]
    public async Task InconsistentAdmissionNeverReachesThePublisher(string fault)
    {
        await using var fixture = new PublicationUnitFixture(finite: true);
        fixture.Script(TransactionOutcome.Committed, TransactionOutcome.Committed, TransactionOutcome.NotCommitted);
        MessageReservation row = fixture.Store.Rows.Single();
        if (fault == "lease")
        {
            row = row with
            {
                ExpiresAtUtc = DateTimeOffset.UnixEpoch.AddSeconds(1)
            };
            fixture.Store.Rows = [row];
        }
        var receipt = new MessagePublicationAdmission(row, 1, DateTimeOffset.UnixEpoch);
        fixture.Store.AdmissionResult = fault switch
        {
            "undefined" => new((MessagePublicationAdmissionDisposition)999),
            "missing" => new(MessagePublicationAdmissionDisposition.Prepared),
            "expired" => new(MessagePublicationAdmissionDisposition.Expired, receipt),
            _ => new(MessagePublicationAdmissionDisposition.Prepared, fault switch
            {
                "foreign" => receipt with { Reservation = row with { RecordId = Guid.NewGuid() } },
                "sequence" => receipt with { Sequence = 0 },
                "early" => receipt with { AdmittedAtUtc = DateTimeOffset.UnixEpoch.AddTicks(-1) },
                "deadline" => receipt with { AdmittedAtUtc = row.DeliveryExpiry!.DeadlineUtc },
                _ => receipt with { AdmittedAtUtc = row.ExpiresAtUtc }
            })
        };

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => fixture.Publisher.PumpAsync());
        Assert.AreEqual(1, fixture.Store.AdmissionCalls);
        Assert.AreEqual(0, fixture.Broker.Calls);
        Assert.IsNull(fixture.Store.LastFiniteUpdate);
        Assert.IsTrue(fixture.Transactions.CreatedTransactions.All(owner => owner.DisposeRequested));
    }

    [TestMethod]
    [DataRow(TransactionOutcome.Unknown)]
    [DataRow(TransactionOutcome.NotCommitted)]
    public async Task UnconfirmedReservationCommitCannotStartBodyLoadingOrBrokerPublication(TransactionOutcome outcome)
    {
        await using var fixture = new PublicationUnitFixture();
        fixture.Script(outcome);
        MessagePumpResult result = await fixture.Publisher.PumpAsync();
        Assert.AreEqual(outcome, result.ReservationCompletion!.Outcome);
        Assert.AreEqual(0, result.Attempted);
        Assert.AreEqual(0, fixture.Store.ReadCalls);
        Assert.AreEqual(0, fixture.Broker.Calls);
        Assert.IsNull(fixture.Store.LastUpdate);
    }

    [TestMethod]
    public async Task BrokerWaitHasNoOpenDatabaseOwnerAndAnUncertainStateCommitDoesNotRewriteNativeConfirmation()
    {
        await using var fixture = new PublicationUnitFixture();
        fixture.Script(TransactionOutcome.Committed, TransactionOutcome.Committed, TransactionOutcome.Unknown);
        fixture.Broker.OnPublish = (_, _) =>
        {
            Assert.AreEqual(2, fixture.Transactions.CreatedTransactions.Count);
            Assert.IsTrue(fixture.Transactions.CreatedTransactions.All(owner => owner.Status == LocalTransactionStatus.Completed));
            return Task.FromResult(new MessagePublicationResult(MessagePublicationDisposition.Confirmed));
        };
        MessagePumpResult result = await fixture.Publisher.PumpAsync();
        Assert.AreEqual(1, result.Confirmed);
        MessagePublicationAttempt attempt = result.Attempts.Single();
        Assert.IsTrue(attempt.UpdatePrepared);
        Assert.AreEqual(TransactionOutcome.Unknown, attempt.SettlementCompletion!.Outcome);
        Assert.IsTrue(fixture.Transactions.CreatedTransactions.All(owner => owner.DisposeRequested));
        CollectionAssert.AreEqual(fixture.Store.Body.CopyBytes(), fixture.Broker.Last!.Message.CopyBytes());
    }

    [TestMethod]
    public async Task ByteAdmissionPrecedesMaterializationAndAStaleReservationNeverTransmits()
    {
        await using var fixture = new PublicationUnitFixture();
        fixture.Script(TransactionOutcome.Committed, TransactionOutcome.Committed,
            TransactionOutcome.Committed, TransactionOutcome.Committed);
        using IDisposable held = await fixture.Resources.AcquireAsync(PublicationUnitFixture.ByteCapacity);
        MessagePumpResult deferred = await fixture.Publisher.PumpAsync();
        Assert.IsTrue(deferred.Attempts.Single().Deferred);
        Assert.AreEqual(0, fixture.Store.ReadCalls);
        Assert.AreEqual(0, fixture.Broker.Calls);
        Assert.AreEqual(MessagePublicationFailure.Transient, fixture.Store.LastUpdate!.Result.Failure);
        held.Dispose();
        fixture.Store.MissingBody = true;
        MessagePumpResult stale = await fixture.Publisher.PumpAsync();
        Assert.IsTrue(stale.Attempts.Single().Stale);
        Assert.AreEqual(1, fixture.Store.ReadCalls);
        Assert.AreEqual(0, fixture.Broker.Calls);
    }

    [TestMethod]
    [DataRow(MessagePublicationDisposition.Unknown, MessagePublicationFailure.Transient)]
    [DataRow(MessagePublicationDisposition.Rejected, MessagePublicationFailure.Unroutable)]
    [DataRow(MessagePublicationDisposition.Rejected, MessagePublicationFailure.Configuration)]
    public async Task ActualNativeClassificationAndBoundedBackoffReachTheFreshConditionalSettlement(
        MessagePublicationDisposition disposition, MessagePublicationFailure failure)
    {
        await using var fixture = new PublicationUnitFixture();
        fixture.Script(TransactionOutcome.Committed, TransactionOutcome.Committed, TransactionOutcome.Committed);
        fixture.Broker.OnPublish = (_, _) => Task.FromResult(new MessagePublicationResult(disposition, failure, "messaging.test"));
        MessagePumpResult result = await fixture.Publisher.PumpAsync();
        Assert.AreEqual(disposition, result.Attempts.Single().Result!.Disposition);
        Assert.AreEqual(1, result.Attempted);
        Assert.AreEqual(0, result.Confirmed);
        Assert.AreEqual(disposition == MessagePublicationDisposition.Rejected ? 1 : 0, result.Rejected);
        Assert.AreEqual(disposition == MessagePublicationDisposition.Unknown ? 1 : 0, result.Unknown);
        Assert.AreEqual(failure, fixture.Store.LastUpdate!.Result.Failure);
        if (failure == MessagePublicationFailure.Transient)
        {
            Assert.IsTrue(fixture.Store.LastUpdate.RetryDelay > TimeSpan.Zero);
            Assert.IsTrue(fixture.Store.LastUpdate.RetryDelay <= TimeSpan.FromSeconds(60));
        }
        else
        {
            Assert.AreEqual(TimeSpan.Zero, fixture.Store.LastUpdate.RetryDelay);
        }
        Assert.AreEqual(TransactionOutcome.Committed, result.Attempts.Single().SettlementCompletion!.Outcome);
    }

    [TestMethod]
    public async Task LostConfirmationRetriesTheExactImmutableEnvelopeAndAStaleFenceIsReportedSeparately()
    {
        await using var fixture = new PublicationUnitFixture();
        fixture.Script(Enumerable.Repeat(TransactionOutcome.Committed, 6).ToArray());
        EncodedMessage? first = null;
        fixture.Broker.OnPublish = (publication, _) =>
        {
            first = publication.Message;
            return Task.FromResult(new MessagePublicationResult(MessagePublicationDisposition.Unknown, MessagePublicationFailure.Transient));
        };
        Assert.AreEqual(1, (await fixture.Publisher.PumpAsync()).Unknown);
        fixture.Store.UpdateResult = false;
        fixture.Broker.OnPublish = (publication, _) =>
        {
            Assert.AreEqual(first!.Envelope.MessageId, publication.Message.Envelope.MessageId);
            Assert.AreEqual(first.Digest, publication.Message.Digest);
            CollectionAssert.AreEqual(first.CopyBytes(), publication.Message.CopyBytes());
            return Task.FromResult(new MessagePublicationResult(MessagePublicationDisposition.Confirmed));
        };
        MessagePublicationAttempt second = (await fixture.Publisher.PumpAsync()).Attempts.Single();
        Assert.IsTrue(second.Stale);
        Assert.IsFalse(second.UpdatePrepared);
        Assert.AreEqual(MessagePublicationDisposition.Confirmed, second.Result!.Disposition);
    }

    [TestMethod]
    public async Task MonotonicTimeoutAndStopKeepBorrowedBytesUntilActualNativeWorkAndCleanupSettle()
    {
        await using var fixture = new PublicationUnitFixture();
        fixture.Script(TransactionOutcome.Committed, TransactionOutcome.Committed, TransactionOutcome.Committed);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Broker.OnPublish = async (_, token) =>
        {
            using CancellationTokenRegistration registration = token.Register(() => cancelled.TrySetResult());
            entered.TrySetResult();
            await release.Task;
            token.ThrowIfCancellationRequested();
            return new(MessagePublicationDisposition.Confirmed);
        };
        Task<MessagePumpResult> pumping = fixture.Publisher.PumpAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fixture.Clock.SetUtcNow(DateTimeOffset.UnixEpoch.AddDays(365));
        Assert.IsFalse(cancelled.Task.IsCompleted);
        fixture.Clock.Advance(TimeSpan.FromSeconds(10));
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task stopping = fixture.Publisher.StopAsync();
        try
        {
            Assert.IsFalse(pumping.IsCompleted);
            Assert.IsFalse(stopping.IsCompleted);
            Assert.IsFalse(fixture.Resources.TryAcquireBytes(PublicationUnitFixture.ByteCapacity, out _));
        }
        finally
        {
            release.TrySetResult();
        }
        MessagePumpResult result = await pumping.WaitAsync(TimeSpan.FromSeconds(5));
        await stopping.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(1, result.Unknown);
        Assert.IsFalse(fixture.Store.SettlementToken.IsCancellationRequested);
        Assert.AreEqual(TransactionOutcome.Committed, result.Attempts.Single().SettlementCompletion!.Outcome);
        using IDisposable allBytes = await fixture.Resources.AcquireAsync(PublicationUnitFixture.ByteCapacity);
    }

    [TestMethod]
    [DataRow(TransactionOutcome.Unknown, MessagePublicationAdmissionDisposition.Prepared)]
    [DataRow(TransactionOutcome.NotCommitted, MessagePublicationAdmissionDisposition.Prepared)]
    [DataRow(TransactionOutcome.Committed, MessagePublicationAdmissionDisposition.AlreadyAdmitted)]
    [DataRow(TransactionOutcome.Committed, MessagePublicationAdmissionDisposition.Expired)]
    public async Task FiniteAttemptNeverInvokesWithoutANewKnownCommittedAdmission(TransactionOutcome outcome,
        MessagePublicationAdmissionDisposition disposition)
    {
        await using var fixture = new PublicationUnitFixture(finite: true);
        fixture.Store.AdmissionDisposition = disposition;
        fixture.Script(TransactionOutcome.Committed, TransactionOutcome.Committed, outcome);

        MessagePumpResult result = await fixture.Publisher.PumpAsync();

        MessagePublicationAttempt attempt = result.Attempts.Single();
        Assert.AreEqual(0, result.Attempted);
        Assert.AreEqual(0, result.Rejected);
        Assert.AreEqual(0, result.Confirmed);
        Assert.AreEqual(0, result.Unknown);
        Assert.AreEqual(outcome, attempt.AdmissionCompletion!.Outcome);
        Assert.AreEqual(disposition, attempt.AdmissionDisposition);
        Assert.AreEqual(1, fixture.Store.AdmissionCalls);
        Assert.AreEqual(0, fixture.Broker.Calls);
        Assert.IsNull(fixture.Store.LastFiniteUpdate);
        Assert.IsNull(fixture.Store.LastUpdate);
    }

    [TestMethod]
    public async Task FiniteAdmissionWhoseLocalBudgetElapsedRecordsNonInvocationRatherThanANativeOutcome()
    {
        await using var fixture = new PublicationUnitFixture(finite: true);
        fixture.Store.BeforeAdmissionReturn = () => fixture.Clock.Advance(TimeSpan.FromSeconds(5));
        fixture.Store.FiniteScheduling = MessagePublicationSchedulingDisposition.Expired;
        fixture.Script(TransactionOutcome.Committed, TransactionOutcome.Committed, TransactionOutcome.Committed, TransactionOutcome.Committed);

        MessagePublicationAttempt attempt = (await fixture.Publisher.PumpAsync()).Attempts.Single();

        Assert.AreEqual(MessagePublicationAdmissionDisposition.Prepared, attempt.AdmissionDisposition);
        Assert.AreEqual(TransactionOutcome.Committed, attempt.AdmissionCompletion!.Outcome);
        Assert.AreEqual(MessagePublicationNotInvokedReason.Expired, attempt.NotInvoked);
        Assert.AreEqual(MessagePublicationSchedulingDisposition.Expired, attempt.FiniteSettlement!.Scheduling);
        Assert.IsNull(attempt.Result);
        Assert.IsFalse(attempt.Published);
        Assert.AreEqual(0, fixture.Broker.Calls);
        Assert.AreEqual(MessagePublicationNotInvokedReason.Expired, fixture.Store.LastFiniteUpdate!.NotInvoked);
        Assert.IsNull(fixture.Store.LastFiniteUpdate.Result);
    }

    [TestMethod]
    public async Task FiniteDeadlineRequestsCancellationButJoinsTheNativeCallAndRetainsItsActualConfirmation()
    {
        await using var fixture = new PublicationUnitFixture(finite: true);
        fixture.Store.FiniteScheduling = MessagePublicationSchedulingDisposition.Expired;
        fixture.Script(TransactionOutcome.Committed, TransactionOutcome.Committed, TransactionOutcome.Committed, TransactionOutcome.Unknown);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Broker.OnPublish = async (_, token) =>
        {
            Assert.AreEqual(3, fixture.Transactions.CreatedTransactions.Count);
            Assert.IsTrue(fixture.Transactions.CreatedTransactions.All(owner => owner.DisposeRequested));
            using CancellationTokenRegistration registration = token.Register(() => cancelled.TrySetResult());
            entered.TrySetResult();
            await release.Task;
            return new(MessagePublicationDisposition.Confirmed);
        };
        Task<MessagePumpResult> pumping = fixture.Publisher.PumpAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            fixture.Clock.SetUtcNow(DateTimeOffset.UnixEpoch.AddDays(365));
            Assert.IsFalse(cancelled.Task.IsCompleted);
            fixture.Clock.Advance(TimeSpan.FromSeconds(5));
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(pumping.IsCompleted);
            Assert.IsFalse(fixture.Resources.TryAcquireBytes(PublicationUnitFixture.ByteCapacity, out _));
        }
        finally
        {
            release.TrySetResult();
        }

        MessagePublicationAttempt attempt = (await pumping.WaitAsync(TimeSpan.FromSeconds(5))).Attempts.Single();
        Assert.AreEqual(MessagePublicationDisposition.Confirmed, attempt.Result!.Disposition);
        Assert.AreEqual(MessagePublicationSchedulingDisposition.Expired, attempt.FiniteSettlement!.Scheduling);
        Assert.AreEqual(TransactionOutcome.Unknown, attempt.SettlementCompletion!.Outcome);
        Assert.IsNull(attempt.NotInvoked);
        Assert.AreEqual(MessagePublicationDisposition.Confirmed, fixture.Store.LastFiniteUpdate!.Result!.Disposition);
        using IDisposable allBytes = await fixture.Resources.AcquireAsync(PublicationUnitFixture.ByteCapacity);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FiniteSettlementPreservesOriginalBrokerConfirmationAndRecognizedAvailabilityFault(bool transient)
    {
        await using var fixture = new PublicationUnitFixture(finite: true);
        var fault = new SettlementDbException(transient);
        fixture.Store.FiniteSettlementFault = fault;
        fixture.Script(TransactionOutcome.Committed, TransactionOutcome.Committed, TransactionOutcome.Committed, TransactionOutcome.Committed);

        if (!transient)
        {
            SettlementDbException thrown = await Assert.ThrowsExactlyAsync<SettlementDbException>(() => fixture.Publisher.PumpAsync());
            Assert.AreSame(fault, thrown);
            return;
        }

        MessagePublicationAttempt attempt = (await fixture.Publisher.PumpAsync()).Attempts.Single();

        Assert.AreEqual(MessagePublicationDisposition.Confirmed, attempt.Result!.Disposition);
        Assert.AreEqual(MessagePublicationSchedulingDisposition.RecordUnavailable, attempt.FiniteSettlement!.Scheduling);
        Assert.AreEqual(MessagePublicationEvidenceDisposition.EvidenceUnavailable, attempt.FiniteSettlement.Evidence);
        Assert.AreSame(fault, attempt.SettlementFault);
        Assert.AreSame(fixture.Transactions.CreatedTransactions[^1].Completion, attempt.SettlementCompletion);
        Assert.AreEqual(TransactionOutcome.NotCommitted, attempt.SettlementCompletion!.Outcome);
    }

    [TestMethod]
    public async Task ProgrammingFaultsRemainOriginalAfterBestEffortUnknownSettlement()
    {
        await using var fixture = new PublicationUnitFixture();
        fixture.Script(TransactionOutcome.Committed, TransactionOutcome.Committed, TransactionOutcome.Committed);
        var original = new InvalidOperationException("application.publisher_fault");
        fixture.Broker.OnPublish = (_, _) => Task.FromException<MessagePublicationResult>(original);
        InvalidOperationException observed = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => fixture.Publisher.PumpAsync());
        Assert.AreSame(original, observed);
        Assert.AreEqual(MessagePublicationDisposition.Unknown, fixture.Store.LastUpdate!.Result.Disposition);
        Assert.IsTrue(fixture.Transactions.CreatedTransactions.All(owner => owner.Status == LocalTransactionStatus.Completed));
    }

    [TestMethod]
    public async Task WakeIsCoalescedAndStoppedPublisherHasNoNewDatabaseWork()
    {
        await using var fixture = new PublicationUnitFixture();
        fixture.Publisher.Wake();
        fixture.Publisher.Wake();
        await fixture.Publisher.WaitForWorkAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.Publisher.StopAsync();
        Assert.IsTrue((await fixture.Publisher.PumpAsync()).Unavailable);
        Assert.AreEqual(0, fixture.Transactions.CreatedTransactions.Count);
    }
    private sealed class SettlementDbException(bool transient) : DbException
    {
        public override bool IsTransient => transient;
    }
}
