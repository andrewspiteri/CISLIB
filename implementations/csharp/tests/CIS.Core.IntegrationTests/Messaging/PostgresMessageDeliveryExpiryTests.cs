using System.Data.Common;
using CIS.Messaging;
using CIS.Messaging.Hosting;
using CIS.Messaging.PostgreSql;
using CIS.Security;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Messaging;

[TestClass]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
[DoNotParallelize]
public sealed partial class PostgresMessageDeliveryExpiryTests
{
    private const string Application = PostgresMessageFixture.Application;
    private const string Environment = PostgresMessageFixture.EnvironmentName;
    private const string Route = "CountryEvents";

    [TestMethod]
    public async Task OriginalCommitAcrossDeadlinePreservesBusinessAndFiniteCleanupReleasesOnlyCommittedBytes()
    {
        EncodedMessage finite = PostgresMessageFixture.Message();
        EncodedMessage legacy = PostgresMessageFixture.Message();
        long capacity = finite.Length + legacy.Length;
        var legacyPolicy = new MessageRetentionPolicy();
        TimeSpan window = TimeSpan.FromMilliseconds(300);
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(legacyPolicy, capacity,
            deliveryExpirySchema: true, expiryBindings: [Binding(window)]);

        MessageStageReceipt legacyReceipt = await StageCommittedAsync(fixture, legacy, "LegacyEvents");
        Assert.IsNull(legacyReceipt.DeliveryExpiry);
        MessageStageReceipt finiteReceipt;
        await using (ILocalTransaction original = await fixture.Factory.BeginAsync("Messaging"))
        {
            finiteReceipt = await fixture.Store.StageAsync(original.Context, PostgresMessageFixture.Outgoing(finite));
            MessageDeliveryExpiry captured = finiteReceipt.DeliveryExpiry!;
            Assert.IsNotNull(captured);
            Assert.AreEqual(window, captured.DeadlineUtc - captured.DatabaseRecordedAtUtc);
            Assert.AreNotEqual(finite.Envelope.CreatedAtUtc, captured.DatabaseRecordedAtUtc);
            Assert.IsNull(captured.MetadataDeadlineUtc);

            await fixture.InsertBusinessAsync(original.Context, finiteReceipt.MessageId);
            await fixture.WaitForDatabaseTimeAsync(captured.DeadlineUtc);
            Assert.AreEqual(0L, await fixture.CountAsync("business_record"));
            Assert.AreEqual(TransactionOutcome.Committed, (await original.CommitAsync()).Outcome);
        }

        var policyRemoved = new PostgreSqlMessagingStore(new()
        {
            Schema = fixture.Schema,
            SchemaVersion = PostgreSqlMessagingSchema.DeliveryExpiryVersion,
            MaximumRetainedEnvelopeBytes = capacity
        });
        Assert.AreEqual(1L, await fixture.CountAsync("business_record"));
        await using (ILocalTransaction reserve = await fixture.Factory.BeginAsync("Messaging"))
        {
            MessageReservation selected = (await policyRemoved.ReserveForPublicationAsync(reserve.Context,
                new MessageReservationRequest(Application, Environment, Guid.NewGuid()) { StoreAlias = "Messaging" })).Single();
            Assert.AreEqual(legacyReceipt.RecordId, selected.RecordId);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await reserve.RollbackAsync()).Outcome);
        }

        MessageDeliveryExpiryInspection beforeCleanup = (await ReadAsync(fixture, policyRemoved, finiteReceipt)).DeliveryExpiry!;
        Assert.IsTrue(beforeCleanup.DeadlineElapsed);
        Assert.IsTrue(beforeCleanup.PayloadCleanupDue);
        Assert.AreEqual(0L, beforeCleanup.AdmissionSequence);

        await using (ILocalTransaction rollback = await fixture.Factory.BeginAsync("Messaging"))
        {
            MessageExpiryMaintenanceCounts candidate = (await policyRemoved.MaintainAsync(rollback.Context,
                new(Application, Environment, legacyPolicy))).DeliveryExpiry!;
            Assert.AreEqual(1, candidate.AffectedRecords);
            Assert.AreEqual(1, candidate.PayloadsCleared);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await rollback.RollbackAsync()).Outcome);
        }
        Assert.AreEqual(capacity, await RetainedBytesAsync(fixture));
        Assert.IsTrue((await ReadAsync(fixture, policyRemoved, finiteReceipt)).DeliveryExpiry!.HasPayload);

        MessageMaintenanceCounts committedCleanup = await MaintainCommittedAsync(fixture, policyRemoved);
        Assert.AreEqual(new MessageExpiryMaintenanceCounts(1, 1, 1, 0), committedCleanup.DeliveryExpiry);
        Assert.AreEqual((long)legacy.Length, await RetainedBytesAsync(fixture));
        MessageInspectionRecord record = await ReadAsync(fixture, policyRemoved, finiteReceipt);
        Assert.AreEqual("outbox.expired", record.State);
        Assert.IsFalse(record.DeliveryExpiry!.HasPayload);
        Assert.IsNotNull(record.DeliveryExpiry.PayloadRemovedAtUtc);
        Assert.AreEqual(beforeCleanup.DeadlineUtc, record.DeliveryExpiry.DeadlineUtc);
        Assert.IsNull((await ReadAsync(fixture, policyRemoved, legacyReceipt)).DeliveryExpiry);
        Assert.AreEqual(new MessageExpiryMaintenanceCounts(0, 0, 0, 0), (await MaintainCommittedAsync(fixture, policyRemoved)).DeliveryExpiry);
        Assert.AreEqual((long)legacy.Length, await RetainedBytesAsync(fixture));
        await using ILocalTransaction observation = await fixture.Factory.BeginAsync("Messaging");
        MessageExpiryBacklogObservation backlog = (await policyRemoved.ObserveAsync(observation.Context,
            new(Application, Environment))).DeliveryExpiry!;
        Assert.AreEqual(0, backlog.Payload.DueCount);
        Assert.IsNotNull(backlog.LastSuccessfulMaintenanceAtUtc);
    }

    [TestMethod]
    public async Task LegacyPortsCannotExposeFiniteBodiesAndRepeatedUnknownAdmissionDoesNotAllocateAnotherAttempt()
    {
        TimeSpan window = TimeSpan.FromSeconds(5);
        TimeSpan metadata = TimeSpan.FromMilliseconds(300);
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(window, metadata)]);
        MessageStageReceipt receipt = await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        Assert.AreEqual(receipt.DeliveryExpiry!.DeadlineUtc + metadata, receipt.DeliveryExpiry.MetadataDeadlineUtc);

        await using (ILocalTransaction legacy = await fixture.Factory.BeginAsync("Messaging"))
        {
            Assert.IsEmpty(await fixture.Store.ReserveAsync(legacy.Context, new(Application, Environment, Guid.NewGuid())));
        }
        MessageReservation reservation = await ReserveCommittedAsync(fixture);
        Assert.AreEqual(receipt.RecordId, reservation.RecordId);
        Assert.AreEqual(receipt.DeliveryExpiry, reservation.DeliveryExpiry);
        Assert.IsTrue(reservation.ExpiresAtUtc <= receipt.DeliveryExpiry.DeadlineUtc);

        await using (ILocalTransaction read = await fixture.Factory.BeginAsync("Messaging"))
        {
            Assert.IsNull(await fixture.Store.ReadReservedMessageAsync(read.Context, reservation));
            MessagePublicationBodyRead body = await fixture.Store.ReadReservedPublicationAsync(read.Context, reservation);
            Assert.AreEqual(MessagePublicationBodyDisposition.Available, body.Disposition);
            Assert.AreEqual(reservation.Digest, body.Body!.Digest);
            Assert.IsFalse(await fixture.Store.RecordPublicationAsync(read.Context,
                new(reservation, new(MessagePublicationDisposition.Confirmed))));
        }

        MessagePublicationAdmission attempt;
        await using (ILocalTransaction original = await fixture.Factory.BeginAsync("Messaging"))
        {
            MessagePublicationAdmissionResult staged = await fixture.Store.TryAdmitPublicationAsync(original.Context, reservation);
            Assert.AreEqual(MessagePublicationAdmissionDisposition.Prepared, staged.Disposition);
            attempt = staged.Admission!;
            int before = fixture.Boundary.ConfirmedNativeCommits;
            fixture.Boundary.FailAfterNextCommit();
            Assert.AreEqual(TransactionOutcome.Unknown, (await original.CommitAsync()).Outcome);
            Assert.AreEqual(before + 1, fixture.Boundary.ConfirmedNativeCommits, "Only the acknowledgement was simulated as lost.");
        }

        await using (ILocalTransaction repeat = await fixture.Factory.BeginAsync("Messaging"))
        {
            MessagePublicationAdmissionResult duplicate = await fixture.Store.TryAdmitPublicationAsync(repeat.Context, reservation);
            Assert.AreEqual(MessagePublicationAdmissionDisposition.AlreadyAdmitted, duplicate.Disposition);
            Assert.AreEqual(attempt, duplicate.Admission);
        }
        Assert.AreEqual(1L, (await ReadAsync(fixture, fixture.Store, receipt)).DeliveryExpiry!.AdmissionSequence);

        await fixture.WaitForDatabaseTimeAsync(receipt.DeliveryExpiry.MetadataDeadlineUtc!.Value);
        Assert.AreEqual(new MessageExpiryMaintenanceCounts(1, 1, 1, 1), (await MaintainCommittedAsync(fixture, fixture.Store)).DeliveryExpiry);
        await using ILocalTransaction late = await fixture.Factory.BeginAsync("Messaging");
        MessagePublicationOutcomeResult result = await fixture.Store.RecordPublicationOutcomeAsync(late.Context,
            new(attempt, new(MessagePublicationDisposition.Confirmed)));
        Assert.AreEqual(MessagePublicationSchedulingDisposition.RecordUnavailable, result.Scheduling);
        Assert.AreEqual(MessagePublicationEvidenceDisposition.EvidenceUnavailable, result.Evidence);
        Assert.AreEqual(MessageSubmissionObservation.NotFound, await fixture.Store.ReadSubmissionAsync(late.Context, receipt));
        Assert.AreEqual(0L, await fixture.CountAsync("outbox"));
    }

    /// <summary>A body read which waited beyond its deadline must never expose the retained envelope.</summary>
    [TestMethod]
    public async Task BodyReadWaitsForShareLockAndRefusesTheEnvelopeAtExpiry()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromSeconds(3))]);
        MessageStageReceipt receipt = await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessageReservation reservation = await ReserveCommittedAsync(fixture);

        await using ILocalTransaction reader = await fixture.Factory.BeginAsync("Messaging");
        MessagePublicationBodyRead body = await CrossDeadlineUnderLockAsync(fixture, receipt, reader.Context,
            () => fixture.Store.ReadReservedPublicationAsync(reader.Context, reservation));
        Assert.AreEqual(MessagePublicationBodyDisposition.Expired, body.Disposition);
        Assert.IsNull(body.Body);
        Assert.AreEqual(TransactionOutcome.Committed, (await reader.CommitAsync()).Outcome);
        Assert.IsTrue((await ReadAsync(fixture, fixture.Store, receipt)).DeliveryExpiry!.HasPayload);
    }

    [TestMethod]
    public async Task AdmissionWaitsOnNativeRowLockAndSamplesTimeOnlyAfterThatWait()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromSeconds(3))]);
        MessageStageReceipt receipt = await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessageReservation reservation = await ReserveCommittedAsync(fixture);

        await using ILocalTransaction contender = await fixture.Factory.BeginAsync("Messaging");
        MessagePublicationAdmissionResult refused = await CrossDeadlineUnderLockAsync(fixture, receipt, contender.Context,
            () => fixture.Store.TryAdmitPublicationAsync(contender.Context, reservation));
        Assert.AreEqual(MessagePublicationAdmissionDisposition.Expired, refused.Disposition);
        Assert.IsNull(refused.Admission);
        Assert.AreEqual(TransactionOutcome.Committed, (await contender.CommitAsync()).Outcome);
        MessageDeliveryExpiryInspection retained = (await ReadAsync(fixture, fixture.Store, receipt)).DeliveryExpiry!;
        Assert.AreEqual(0L, retained.AdmissionSequence);
        Assert.IsTrue(retained.ExpiryRecordedAtUtc >= receipt.DeliveryExpiry!.DeadlineUtc);
    }

    /// <summary>Neither waiting for the locked row nor recording an expired attempt may require the caller's context to resume.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AdmissionWaitsForNativeExpiryWorkWithoutPostingBackToTheCaller(bool delayExpiryWrite)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromSeconds(3))]);
        MessageStageReceipt receipt = await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessageReservation reservation = await ReserveCommittedAsync(fixture);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging", limit.Token);
        var caller = new ExpiryCallerContext();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SynchronizationContext? suspendedOn = null;

        // Only the chosen provider operation suspends. The guarded lock and expiry write use the real owner.
        fixture.Boundary.ExecuteScalarOverride = (command, token) =>
            delayExpiryWrite && command.CommandText.StartsWith("UPDATE ", StringComparison.Ordinal)
                ? DelayAsync(() => command.ExecuteScalarAsync(token), token)
                : Task.FromResult(command.ExecuteScalar());
        fixture.Boundary.ExecuteReaderOverride = (command, behavior, token) =>
            delayExpiryWrite
                ? Task.FromResult(command.ExecuteReader(behavior))
                : DelayAsync(() => command.ExecuteReaderAsync(behavior, token), token);

        await fixture.WaitForDatabaseTimeAsync(receipt.DeliveryExpiry!.DeadlineUtc);
        SynchronizationContext? previous = SynchronizationContext.Current;
        Task<MessagePublicationAdmissionResult> pending;
        try
        {
            SynchronizationContext.SetSynchronizationContext(caller);
            pending = fixture.Store.TryAdmitPublicationAsync(owner.Context, reservation, limit.Token);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
            release.TrySetResult();
        }

        Assert.AreEqual(MessagePublicationAdmissionDisposition.Expired, (await pending).Disposition);
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        Assert.AreSame(caller, suspendedOn);
        Assert.AreEqual(0, caller.Posts);

        async Task<T> DelayAsync<T>(Func<Task<T>> execute, CancellationToken token)
        {
            suspendedOn = SynchronizationContext.Current;
            await release.Task.WaitAsync(token).ConfigureAwait(false);
            return await execute().ConfigureAwait(false);
        }
    }

    /// <summary>Records callbacks without blocking them, so an accidental capture fails deterministically instead of deadlocking.</summary>
    private sealed class ExpiryCallerContext : SynchronizationContext
    {
        private int posts;

        internal int Posts => Volatile.Read(ref posts);

        public override void Post(SendOrPostCallback callback, object? state)
        {
            Interlocked.Increment(ref posts);
            base.Post(callback, state);
        }
    }

    /// <summary>A broker result which waits beyond the cutoff is retained as evidence without reopening publication.</summary>
    [TestMethod]
    public async Task SettlementWaitingPastExpiryRetainsTheConfirmationWithoutUpdatingScheduling()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromSeconds(3))]);
        MessageStageReceipt receipt = await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessagePublicationAdmission admission = await AdmitCommittedAsync(fixture, await ReserveCommittedAsync(fixture));
        var update = new MessagePublicationOutcomeUpdate(admission, new(MessagePublicationDisposition.Confirmed));

        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessagePublicationOutcomeResult settlement = await CrossDeadlineUnderLockAsync(fixture, receipt, owner.Context,
            () => fixture.Store.RecordPublicationOutcomeAsync(owner.Context, update));
        Assert.AreEqual(MessagePublicationSchedulingDisposition.Expired, settlement.Scheduling);
        Assert.AreEqual(MessagePublicationEvidenceDisposition.Recorded, settlement.Evidence);
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        MessageDeliveryExpiryInspection retained = (await ReadAsync(fixture, fixture.Store, receipt)).DeliveryExpiry!;
        Assert.IsTrue(retained.ConfirmationObserved);
        Assert.IsTrue(retained.ExpiryRecordedAtUtc >= receipt.DeliveryExpiry!.DeadlineUtc);
        Assert.AreEqual(receipt.DeliveryExpiry.DeadlineUtc, retained.DeadlineUtc);
    }

    /// <summary>Proves the decision actually waited in PostgreSQL before releasing the row at its database deadline.</summary>
    private static async Task<T> CrossDeadlineUnderLockAsync<T>(PostgresMessageFixture fixture, MessageStageReceipt receipt,
        ILocalTransactionContext contender, Func<Task<T>> decide)
    {
        await using ILocalTransaction blocker = await fixture.Factory.BeginAsync("Messaging");
        await blocker.Context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            await using DbCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"SELECT record_id FROM {fixture.Table("outbox")} WHERE record_id=@id FOR UPDATE";
            DbParameter id = command.CreateParameter();
            id.ParameterName = "id";
            id.Value = receipt.RecordId;
            command.Parameters.Add(id);
            Assert.AreEqual(receipt.RecordId, (Guid)(await command.ExecuteScalarAsync(token))!);
        });

        int backend = await fixture.BackendAsync(contender);
        Task<T> pending = decide();
        try
        {
            await fixture.WaitForLockAsync(backend);
            Assert.IsFalse(pending.IsCompleted);
            await fixture.WaitForDatabaseTimeAsync(receipt.DeliveryExpiry!.DeadlineUtc);
        }
        finally
        {
            await blocker.RollbackAsync();
        }

        return await pending.WaitAsync(TimeSpan.FromSeconds(10));
    }

    /// <summary>Missing rows, mismatched identities and a displaced lease cannot expose a body or authorize publication.</summary>
    [TestMethod]
    public async Task APostLockObservationMustStillMatchTheRetainedIdentityAndReservationOwner()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromMinutes(1))]);
        MessageStageReceipt receipt = await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessageReservation reservation = await ReserveCommittedAsync(fixture);
        var cases = new[]
        {
            (reservation with { RecordId = Guid.NewGuid() }, MessagePublicationBodyDisposition.ContentUnavailable,
                MessagePublicationAdmissionDisposition.ContentUnavailable),
            (reservation with { MessageId = Guid.NewGuid() }, MessagePublicationBodyDisposition.StaleFence,
                MessagePublicationAdmissionDisposition.Conflict),
            (reservation with { Owner = Guid.NewGuid() }, MessagePublicationBodyDisposition.StaleFence,
                MessagePublicationAdmissionDisposition.StaleFence)
        };
        foreach (var (claim, expectedBody, expectedAdmission) in cases)
        {
            await using (ILocalTransaction read = await fixture.Factory.BeginAsync("Messaging"))
            {
                MessagePublicationBodyRead body = await fixture.Store.ReadReservedPublicationAsync(read.Context, claim);
                Assert.AreEqual(expectedBody, body.Disposition);
                Assert.IsNull(body.Body);
                Assert.AreEqual(TransactionOutcome.Committed, (await read.CommitAsync()).Outcome);
            }

            await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
            MessagePublicationAdmissionResult result = await fixture.Store.TryAdmitPublicationAsync(owner.Context, claim);
            Assert.AreEqual(expectedAdmission, result.Disposition);
            Assert.IsNull(result.Admission);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        }

        Assert.AreEqual(0L, (await ReadAsync(fixture, fixture.Store, receipt)).DeliveryExpiry!.AdmissionSequence);
        Assert.AreEqual(1L, (await AdmitCommittedAsync(fixture, reservation)).Sequence);
    }

    /// <summary>Only the genuine admission can settle its reservation. Later evidence cannot reverse a confirmed publication.</summary>
    [TestMethod]
    public async Task SettlementChecksTheAdmissionTimestampAndPreservesConfirmationAcrossDuplicateAndConflictingResults()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromMinutes(1))]);
        MessageStageReceipt receipt = await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessageReservation reservation = await ReserveCommittedAsync(fixture);
        MessagePublicationAdmission admission = await AdmitCommittedAsync(fixture, reservation);
        var confirmation = new MessagePublicationResult(MessagePublicationDisposition.Confirmed);
        MessagePublicationOutcomeResult forged = await RecordCommittedAsync(fixture,
            admission with
            {
                AdmittedAtUtc = admission.AdmittedAtUtc.AddMicroseconds(-1)
            }, confirmation);
        Assert.AreEqual(MessagePublicationSchedulingDisposition.StaleFence, forged.Scheduling);
        Assert.AreEqual(MessagePublicationEvidenceDisposition.Conflict, forged.Evidence);
        Assert.IsFalse((await ReadAsync(fixture, fixture.Store, receipt)).DeliveryExpiry!.ConfirmationObserved);

        MessagePublicationOutcomeResult accepted = await RecordCommittedAsync(fixture, admission, confirmation);
        Assert.AreEqual(MessagePublicationSchedulingDisposition.Updated, accepted.Scheduling);
        Assert.AreEqual(MessagePublicationEvidenceDisposition.Recorded, accepted.Evidence);
        var repeats = new[]
        {
            (confirmation, MessagePublicationEvidenceDisposition.AlreadyRecorded),
            (new MessagePublicationResult(MessagePublicationDisposition.Unknown, MessagePublicationFailure.Transient),
                MessagePublicationEvidenceDisposition.SummaryOnly),
            (new MessagePublicationResult(MessagePublicationDisposition.Rejected, MessagePublicationFailure.Transient),
                MessagePublicationEvidenceDisposition.Conflict)
        };
        foreach (var (evidence, expected) in repeats)
        {
            MessagePublicationOutcomeResult repeat = await RecordCommittedAsync(fixture, admission, evidence);
            Assert.AreEqual(MessagePublicationSchedulingDisposition.Closed, repeat.Scheduling);
            Assert.AreEqual(expected, repeat.Evidence);
        }

        await using ILocalTransaction next = await fixture.Factory.BeginAsync("Messaging");
        MessagePublicationAdmissionResult closed = await fixture.Store.TryAdmitPublicationAsync(next.Context,
            reservation with
            {
                Owner = Guid.NewGuid()
            });
        Assert.AreEqual(MessagePublicationAdmissionDisposition.AlreadyConfirmed, closed.Disposition);
        Assert.IsNull(closed.Admission);
        Assert.AreEqual(TransactionOutcome.Committed, (await next.CommitAsync()).Outcome);
        MessageDeliveryExpiryInspection retained = (await ReadAsync(fixture, fixture.Store, receipt)).DeliveryExpiry!;
        Assert.AreEqual(MessagePublicationDisposition.Confirmed, retained.LastPublication);
        Assert.IsTrue(retained.ConfirmationObserved);
        Assert.AreEqual(admission.Sequence, retained.AdmissionSequence);
    }

    /// <summary>A cancelled publication releases its lease once. Repeating the reason cannot reschedule it or replace that evidence.</summary>
    [TestMethod]
    public async Task SettlementChecksTheRetainedReasonWhenThePublisherWasNeverInvoked()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromMinutes(1))]);
        MessageStageReceipt receipt = await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessagePublicationAdmission admission = await AdmitCommittedAsync(fixture, await ReserveCommittedAsync(fixture));
        var cases = new[]
        {
            (MessagePublicationNotInvokedReason.Cancelled, MessagePublicationSchedulingDisposition.Updated,
                MessagePublicationEvidenceDisposition.Recorded),
            (MessagePublicationNotInvokedReason.Cancelled, MessagePublicationSchedulingDisposition.StaleFence,
                MessagePublicationEvidenceDisposition.AlreadyRecorded),
            (MessagePublicationNotInvokedReason.StaleFence, MessagePublicationSchedulingDisposition.StaleFence,
                MessagePublicationEvidenceDisposition.Conflict)
        };
        foreach (var (reason, scheduling, evidence) in cases)
        {
            await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
            MessagePublicationOutcomeResult result = await fixture.Store.RecordPublicationOutcomeAsync(owner.Context,
                new(admission, null, NotInvoked: reason));
            Assert.AreEqual(scheduling, result.Scheduling);
            Assert.AreEqual(evidence, result.Evidence);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        }

        MessageDeliveryExpiryInspection retained = (await ReadAsync(fixture, fixture.Store, receipt)).DeliveryExpiry!;
        Assert.IsFalse(retained.ConfirmationObserved);
        Assert.AreEqual(admission.Sequence, retained.AdmissionSequence);
        Assert.AreEqual(receipt.DeliveryExpiry!.DeadlineUtc, retained.DeadlineUtc);
    }

    [TestMethod]
    public async Task DisplacedAndLateEvidenceCannotChangeSchedulingOrRenewTheOriginalCutoff()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromSeconds(5))]);
        MessageStageReceipt receipt = await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessageReservation original = await ReserveCommittedAsync(fixture, TimeSpan.FromMilliseconds(700));
        MessagePublicationAdmission first = await AdmitCommittedAsync(fixture, original);
        await fixture.WaitForDatabaseTimeAsync(original.ExpiresAtUtc);

        MessageReservation takeover = await ReserveCommittedAsync(fixture);
        Assert.AreEqual(original.RecordId, takeover.RecordId);
        Assert.AreEqual(original.Digest, takeover.Digest);
        Assert.AreEqual(original.DeliveryExpiry!.DeadlineUtc, takeover.DeliveryExpiry!.DeadlineUtc);
        MessagePublicationAdmission second = await AdmitCommittedAsync(fixture, takeover);
        Assert.AreEqual(first.Sequence + 1, second.Sequence);

        MessagePublicationOutcomeResult rejected = await RecordCommittedAsync(fixture, second,
            new(MessagePublicationDisposition.Rejected, MessagePublicationFailure.Transient));
        Assert.AreEqual(MessagePublicationSchedulingDisposition.Updated, rejected.Scheduling);
        Assert.AreEqual(MessagePublicationEvidenceDisposition.Recorded, rejected.Evidence);

        MessagePublicationOutcomeResult confirmed = await RecordCommittedAsync(fixture, first, new(MessagePublicationDisposition.Confirmed));
        Assert.AreEqual(MessagePublicationSchedulingDisposition.StaleFence, confirmed.Scheduling);
        Assert.AreEqual(MessagePublicationEvidenceDisposition.SummaryOnly, confirmed.Evidence);
        await using (ILocalTransaction noRetry = await fixture.Factory.BeginAsync("Messaging"))
        {
            Assert.IsEmpty(await fixture.Store.ReserveForPublicationAsync(noRetry.Context,
                new MessageReservationRequest(Application, Environment, Guid.NewGuid()) { StoreAlias = "Messaging" }));
        }

        await fixture.WaitForDatabaseTimeAsync(receipt.DeliveryExpiry!.DeadlineUtc);
        MessageMaintenanceCounts cleanup = await MaintainCommittedAsync(fixture, fixture.Store);
        Assert.AreEqual(1, cleanup.DeliveryExpiry!.PayloadsCleared);
        MessageDeliveryExpiryInspection retained = (await ReadAsync(fixture, fixture.Store, receipt)).DeliveryExpiry!;
        Assert.IsTrue(retained.ConfirmationObserved);
        Assert.IsTrue(retained.UncertaintyOrIncompleteObserved, "Takeover displaced an admitted attempt before its outcome was known.");
        Assert.AreEqual(MessagePublicationDisposition.Rejected, retained.LastPublication);
        Assert.IsFalse(retained.HasPayload);
        Assert.AreEqual(receipt.DeliveryExpiry.DeadlineUtc, retained.DeadlineUtc);
    }

    [TestMethod]
    public async Task MigrationKeepsLegacyIdentityPayloadAndTimestampAndFencesV2Store()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync();
        MessageStageReceipt receipt = await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessageReservation before = (await fixture.ReserveCommittedAsync()).Single();
        Assert.IsNull(before.DeliveryExpiry);

        await using (ILocalTransaction migration = await fixture.Factory.BeginAsync("Messaging"))
        {
            await PostgreSqlMessagingSchema.MigrateDeliveryExpiryAsync(migration.Context, fixture.Schema);
            Assert.AreEqual(TransactionOutcome.Committed, (await migration.CommitAsync()).Outcome);
        }

        await using (ILocalTransaction oldWorker = await fixture.Factory.BeginAsync("Messaging"))
        {
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => fixture.Store.ReadReservedMessageAsync(oldWorker.Context, before));
        }

        var upgraded = new PostgreSqlMessagingStore(new()
        {
            Schema = fixture.Schema,
            SchemaVersion = PostgreSqlMessagingSchema.DeliveryExpiryVersion,
            DeliveryExpiryBindings = [Binding(TimeSpan.FromSeconds(1))]
        });
        await using ILocalTransaction read = await fixture.Factory.BeginAsync("Messaging");
        MessagePublicationBodyRead retained = await upgraded.ReadReservedPublicationAsync(read.Context, before);
        Assert.AreEqual(MessagePublicationBodyDisposition.Available, retained.Disposition);
        Assert.AreEqual(before.Digest, retained.Body!.Digest);
        Assert.AreEqual(MessageSubmissionObservation.Found, await upgraded.ReadSubmissionAsync(read.Context, receipt));
        Assert.IsNull((await upgraded.InspectAsync(read.Context, new(Application, Environment))).Single().DeliveryExpiry);

        await using NpgsqlConnection native = await fixture.Source.OpenConnectionAsync();
        await using var timestamp = new NpgsqlCommand($"SELECT created_at FROM {fixture.Table("outbox")} WHERE record_id=@id", native);
        timestamp.Parameters.AddWithValue("id", receipt.RecordId);
        Assert.AreEqual(before.CreatedAtUtc.UtcDateTime, (DateTime)(await timestamp.ExecuteScalarAsync())!);
    }

    [TestMethod]
    public async Task FiniteAndLegacyMaintenanceShareOnePhysicalBatchBound()
    {
        var legacyPolicy = new MessageRetentionPolicy(publishedPayloadRetention: TimeSpan.FromMilliseconds(1));
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(legacyPolicy, deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromTicks(10))]);
        await StageCommittedAsync(fixture, PostgresMessageFixture.Message(), "LegacyEvents");
        await fixture.PublishConfirmedAsync((await fixture.ReserveCommittedAsync()).Single());
        await using (ILocalTransaction rows = await fixture.Factory.BeginAsync("Messaging"))
        {
            for (int index = 0; index < 257; index++)
            {
                MessageStageReceipt receipt = await fixture.Store.StageAsync(rows.Context,
                    PostgresMessageFixture.Outgoing(PostgresMessageFixture.Message(value: index)));
                Assert.IsNotNull(receipt.DeliveryExpiry);
            }
            Assert.AreEqual(TransactionOutcome.Committed, (await rows.CommitAsync()).Outcome);
        }

        MessageMaintenanceCounts first = await MaintainCommittedAsync(fixture, fixture.Store);
        MessageMaintenanceCounts second = await MaintainCommittedAsync(fixture, fixture.Store);
        Assert.AreEqual(256, first.PayloadsCleared + first.DeliveryExpiry!.AffectedRecords);
        Assert.AreEqual(2, second.PayloadsCleared + second.DeliveryExpiry!.AffectedRecords);
        Assert.AreEqual(1, first.PayloadsCleared + second.PayloadsCleared);
        Assert.AreEqual(257, first.DeliveryExpiry.PayloadsCleared + second.DeliveryExpiry.PayloadsCleared);
        Assert.AreEqual(258L, await fixture.CountAsync("outbox"), "Only payloads are removed under the two indefinite metadata choices.");
    }

    [TestMethod]
    public async Task StandaloneMaintenanceAuthorizesAndCleansTheSelectedStoreWithoutBrokerServices()
    {
        const string storeAlias = "ExpiryStore";
        LocalApplicationIdentity identity = LocalApplicationIdentity.Capture();
        var codec = new DispositionIntegrationCodec();
        var binding = new MessageDeliveryExpiryBinding(identity.Application, identity.Environment, storeAlias, Route,
            codec.Contract, new("event-window", 1, TimeSpan.FromTicks(10)), "fixture-deployment");
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [binding]);

        await using (ILocalTransaction original = await fixture.Factory.BeginAsync("Messaging"))
        {
            MessageStageReceipt staged = await fixture.Store.StageAsync(original.Context, new(Guid.NewGuid(),
                identity.Application, identity.Environment, new(Route), PostgresMessageFixture.Message()));
            Assert.IsNotNull(staged.DeliveryExpiry);
            Assert.AreEqual(TransactionOutcome.Committed, (await original.CommitAsync()).Outcome);
        }

        var authority = new DispositionIntegrationAuthority();
        var services = new ServiceCollection();
        services.ConfigureCisMessaging(new MessagingOptions
        {
            StoreAlias = storeAlias,
            DeliveryExpiryBindings = [binding],
            DeliveryExpiryMaintenance = new(TimeSpan.FromSeconds(1), 1, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)),
            MaintenanceCapabilities = ["fixture.maintain"]
        });
        services.AddCisMessageRoute(new MessageRouteDefinition<int>(Route, MessageKind.Event, codec,
            allowNoSubscribers: true, allowsFiniteDeliveryExpiry: true));
        services.AddCisMessageStore(new(storeAlias, "Messaging"));
        services.AddSingleton<IMessagingStore>(fixture.Store);
        services.AddSingleton<ILocalTransactionFactory>(fixture.Factory);
        services.AddSingleton<ICallerContextAccessor>(authority);
        services.AddSingleton<ICapabilityAuthorizer>(authority);
        services.AddSingleton<ISecurityAuditSink>(authority);
        services.AddCisMessagingExpiryAdministration();
        Assert.IsFalse(services.Any(descriptor => descriptor.ServiceType == typeof(IMessageTransport)
            || descriptor.ServiceType == typeof(IMessagePublisher)));

        await using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        IMessageAdministration administration = scope.ServiceProvider.GetRequiredService<IMessageAdministration>();
        MessageAdminMaintenanceResult result = await administration.MaintainAsync();
        Assert.AreEqual(MessageAdministrationDisposition.Executed, result.Disposition);
        Assert.AreEqual(TransactionOutcome.Committed, result.Completion!.Outcome);
        Assert.AreEqual(new MessageExpiryMaintenanceCounts(1, 1, 1, 0), result.ConfirmedCounts!.DeliveryExpiry);
        Assert.AreEqual(new CapabilityTarget(identity.Application, identity.Environment, "messaging.store", storeAlias),
            authority.LastAudit!.Target);
        CollectionAssert.AreEqual(new[] { "fixture.maintain" }, authority.LastAudit.Capabilities.ToArray());
        Assert.AreEqual(SecurityOperationOutcome.Completed, authority.LastAudit.Outcome);
    }

    private static MessageDeliveryExpiryBinding Binding(TimeSpan window, TimeSpan? metadata = null)
        => new(Application, Environment, "Messaging", Route, new("country.updated", 1), new("country-window", 1, window, metadata), "deployment-v1");

    private static async Task<MessageStageReceipt> StageCommittedAsync(PostgresMessageFixture fixture, EncodedMessage message, string route = Route)
    {
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessageStageReceipt receipt = await fixture.Store.StageAsync(owner.Context, PostgresMessageFixture.Outgoing(message, route));
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        return receipt;
    }

    private static async Task<MessageReservation> ReserveCommittedAsync(PostgresMessageFixture fixture, TimeSpan? lease = null)
    {
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessageReservation receipt = (await fixture.Store.ReserveForPublicationAsync(owner.Context,
            new MessageReservationRequest(Application, Environment, Guid.NewGuid(), Duration: lease) { StoreAlias = "Messaging" })).Single();
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        return receipt;
    }

    private static async Task<MessagePublicationAdmission> AdmitCommittedAsync(PostgresMessageFixture fixture, MessageReservation reservation)
    {
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessagePublicationAdmissionResult result = await fixture.Store.TryAdmitPublicationAsync(owner.Context, reservation);
        Assert.AreEqual(MessagePublicationAdmissionDisposition.Prepared, result.Disposition);
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        return result.Admission!;
    }

    private static async Task<MessagePublicationOutcomeResult> RecordCommittedAsync(PostgresMessageFixture fixture,
        MessagePublicationAdmission admission, MessagePublicationResult nativeEvidence)
    {
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessagePublicationOutcomeResult result = await fixture.Store.RecordPublicationOutcomeAsync(owner.Context, new(admission, nativeEvidence));
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        return result;
    }

    private static async Task<MessageInspectionRecord> ReadAsync(PostgresMessageFixture fixture, PostgreSqlMessagingStore store,
        MessageStageReceipt receipt)
    {
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        Assert.AreEqual(MessageSubmissionObservation.Found, await store.ReadSubmissionAsync(owner.Context, receipt));
        IReadOnlyList<MessageInspectionRecord> rows = await store.InspectAsync(owner.Context, new(Application, Environment));
        return rows.Single(row => row.RecordId == receipt.RecordId);
    }

    private static async Task<MessageMaintenanceCounts> MaintainCommittedAsync(PostgresMessageFixture fixture, PostgreSqlMessagingStore store)
    {
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessageMaintenanceCounts counts = await store.MaintainAsync(owner.Context, new(Application, Environment, fixture.Policy));
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        return counts;
    }

    private static async Task<long> RetainedBytesAsync(PostgresMessageFixture fixture)
    {
        await using NpgsqlConnection connection = await fixture.Source.OpenConnectionAsync();
        await using var command = new NpgsqlCommand($"SELECT retained_bytes FROM {fixture.Table("storage_budget")} WHERE application=@app AND environment=@env",
            connection);
        command.Parameters.AddWithValue("app", Application);
        command.Parameters.AddWithValue("env", Environment);
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
