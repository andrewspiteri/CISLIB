using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Messaging;

public sealed partial class PostgresMessageDeliveryExpiryTests
{
    /// <summary>Each owner validates the deployed version in its lock command before reading bytes or updating evidence.</summary>
    [TestMethod]
    public async Task FinitePublicationValidatesEachLockWithoutAnotherSchemaRoundTrip()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromMinutes(2))]);
        MessageStageReceipt receipt = await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessageReservation reservation = await ReserveCommittedAsync(fixture);
        var commands = new List<string>();
        fixture.Boundary.ExecuteReaderOverride = (command, behavior, token) =>
        {
            commands.Add(command.CommandText);
            return command.ExecuteReaderAsync(behavior, token);
        };
        fixture.Boundary.ExecuteScalarOverride = (command, token) =>
        {
            commands.Add(command.CommandText);
            return command.ExecuteScalarAsync(token);
        };

        await using (ILocalTransaction read = await fixture.Factory.BeginAsync("Messaging"))
        {
            MessagePublicationBodyRead body = await fixture.Store.ReadReservedPublicationAsync(read.Context, reservation);
            Assert.AreEqual(MessagePublicationBodyDisposition.Available, body.Disposition);
            Assert.AreEqual(reservation.Digest, body.Body!.Digest);
            Assert.AreEqual(TransactionOutcome.Committed, (await read.CommitAsync()).Outcome);
        }
        AssertLockAndFollowUp("FOR SHARE", null);
        MessagePublicationAdmission admission = await AdmitCommittedAsync(fixture, reservation);
        AssertLockAndFollowUp("FOR UPDATE", "UPDATE");
        MessagePublicationOutcomeResult result = await RecordCommittedAsync(fixture, admission, new(MessagePublicationDisposition.Confirmed));
        Assert.AreEqual(MessagePublicationSchedulingDisposition.Updated, result.Scheduling);
        Assert.AreEqual(MessagePublicationEvidenceDisposition.Recorded, result.Evidence);
        AssertLockAndFollowUp("FOR UPDATE", "UPDATE");
        Assert.IsTrue((await ReadAsync(fixture, fixture.Store, receipt)).DeliveryExpiry!.ConfirmationObserved);

        void AssertLockAndFollowUp(string mode, string? next)
        {
            Assert.HasCount(next is null ? 1 : 2, commands);
            StringAssert.Contains(commands[0], fixture.Table("schema_version"));
            StringAssert.Contains(commands[0], fixture.Table("outbox"));
            StringAssert.Contains(commands[0], mode);
            if (next is not null)
            {
                StringAssert.StartsWith(commands[1], next);
            }
            commands.Clear();
        }
    }

    /// <summary>A pre-expiry layout, wrong marker and missing marker all fail before the caller can use a reservation.</summary>
    /// <remarks>A real v2 table lacks the projected columns. Only that provider error is normalized.</remarks>
    [TestMethod]
    [DataRow("v2")]
    [DataRow("wrong-version")]
    [DataRow("missing-version")]
    [DataRow("missing-table")]
    public async Task FinitePublicationRejectsUnsupportedSchemasAndPreservesUnrelatedProviderErrors(string mode)
    {
        await using PostgresMessageFixture source = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromMinutes(2))]);
        await StageCommittedAsync(source, PostgresMessageFixture.Message());
        MessagePublicationAdmission admission = await AdmitCommittedAsync(source, await ReserveCommittedAsync(source));
        await using PostgresMessageFixture? legacy = mode == "v2" ? await PostgresMessageFixture.CreateAsync() : null;
        PostgresMessageFixture target = legacy ?? source;
        var store = new PostgreSqlMessagingStore(new()
        {
            Schema = target.Schema,
            SchemaVersion = PostgreSqlMessagingSchema.DeliveryExpiryVersion
        });
        if (mode == "wrong-version")
        {
            await target.SqlAsync($"""
                ALTER TABLE {target.Table("schema_version")} DROP CONSTRAINT schema_version_v3;
                UPDATE {target.Table("schema_version")} SET version=2;
                """);
        }
        if (mode == "missing-version")
        {
            await target.SqlAsync($"DELETE FROM {target.Table("schema_version")}");
        }
        if (mode == "missing-table")
        {
            await target.SqlAsync($"ALTER TABLE {target.Table("outbox")} RENAME TO unavailable_outbox");
        }

        foreach (var invoke in FiniteOperations(store, admission))
        {
            await using ILocalTransaction owner = await target.Factory.BeginAsync("Messaging");
            if (mode == "missing-table")
            {
                var failure = await Assert.ThrowsExactlyAsync<PostgresException>(() => invoke(owner.Context));
                Assert.AreEqual(PostgresErrorCodes.UndefinedTable, failure.SqlState);
            }
            else
            {
                var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => invoke(owner.Context));
                Assert.AreEqual("The selected messaging schema version is unsupported.", failure.Message);
                if (mode == "v2")
                {
                    var cause = Assert.IsInstanceOfType<PostgresException>(failure.InnerException);
                    Assert.AreEqual(PostgresErrorCodes.UndefinedColumn, cause.SqlState);
                }
                else
                {
                    Assert.IsNull(failure.InnerException);
                }
            }

            Assert.IsTrue(owner.Context.IsRollbackOnly);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);
        }
    }

    /// <summary>All finite paths must enforce the original transaction isolation before touching the database.</summary>
    [TestMethod]
    public async Task FinitePublicationRejectsUnsupportedIsolationBeforeDispatchingCommands()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromMinutes(2))]);
        await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessagePublicationAdmission admission = await AdmitCommittedAsync(fixture, await ReserveCommittedAsync(fixture));
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging",
            new LocalTransactionOptions { Isolation = TransactionIsolation.RepeatableRead });
        fixture.Boundary.ExecuteReaderOverride = (_, _, _) => throw new AssertFailedException("No lock should run.");
        fixture.Boundary.ExecuteScalarOverride = (_, _) => throw new AssertFailedException("No write should run.");
        foreach (var invoke in FiniteOperations(fixture.Store, admission))
        {
            await Assert.ThrowsExactlyAsync<NotSupportedException>(() => invoke(owner.Context));
            Assert.IsFalse(owner.Context.IsRollbackOnly);
        }
    }

    /// <summary>Returns the three independent store operations that must each protect the finite row.</summary>
    private static Func<ILocalTransactionContext, Task>[] FiniteOperations(PostgreSqlMessagingStore store, MessagePublicationAdmission admission)
        =>
        [
            context => store.ReadReservedPublicationAsync(context, admission.Reservation),
            context => store.TryAdmitPublicationAsync(context, admission.Reservation),
            context => store.RecordPublicationOutcomeAsync(context, new(admission, new(MessagePublicationDisposition.Confirmed)))
        ];

    /// <summary>A suspended schema and row lock must resume independently of the caller's synchronization context.</summary>
    [TestMethod]
    public async Task FinitePublicationResumesEachGuardWithoutPostingBackToTheCaller()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromMinutes(2))]);
        await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessagePublicationAdmission admission = await AdmitCommittedAsync(fixture, await ReserveCommittedAsync(fixture));
        foreach (var invoke in FiniteOperations(fixture.Store, admission))
        {
            await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
            var caller = new ExpiryCallerContext();
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            SynchronizationContext? suspendedOn = null;
            fixture.Boundary.ExecuteReaderOverride = async (command, behavior, token) =>
            {
                if (!release.Task.IsCompleted)
                {
                    suspendedOn = SynchronizationContext.Current;
                    await release.Task.WaitAsync(token).ConfigureAwait(false);
                }
                return await command.ExecuteReaderAsync(behavior, token).ConfigureAwait(false);
            };
            SynchronizationContext? previous = SynchronizationContext.Current;
            Task pending;
            try
            {
                SynchronizationContext.SetSynchronizationContext(caller);
                pending = invoke(owner.Context);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
                release.TrySetResult();
            }

            await pending.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreSame(caller, suspendedOn);
            Assert.AreEqual(0, caller.Posts);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        }
    }

    /// <summary>A missing source differs from a mismatched contract or a displaced lease, including during settlement.</summary>
    [TestMethod]
    public async Task FinitePublicationDistinguishesUnavailableAndConflictingPostLockRecords()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromMinutes(2))]);
        MessageStageReceipt receipt = await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessageReservation reservation = await ReserveCommittedAsync(fixture);
        MessagePublicationAdmission admission = await AdmitCommittedAsync(fixture, reservation);
        MessageDeliveryExpiry expiry = reservation.DeliveryExpiry!;
        var cases = new[]
        {
            (reservation with { RecordId = Guid.NewGuid() }, MessagePublicationAdmissionDisposition.ContentUnavailable),
            (reservation with { Owner = Guid.NewGuid() }, MessagePublicationAdmissionDisposition.StaleFence),
            (reservation with { Version = reservation.Version + 1 }, MessagePublicationAdmissionDisposition.StaleFence),
            (reservation with { DeliveryExpiry = expiry with { StoreAlias = "Other" } }, MessagePublicationAdmissionDisposition.Conflict),
            (reservation with { DeliveryExpiry = expiry with { Contract = new("other.event", 1) } }, MessagePublicationAdmissionDisposition.Conflict),
            (reservation with { Digest = new MessageDigest(new byte[32]) }, MessagePublicationAdmissionDisposition.Conflict)
        };

        foreach (var (candidate, expected) in cases)
        {
            bool missing = expected == MessagePublicationAdmissionDisposition.ContentUnavailable;
            await using (ILocalTransaction read = await fixture.Factory.BeginAsync("Messaging"))
            {
                MessagePublicationBodyRead body = await fixture.Store.ReadReservedPublicationAsync(read.Context, candidate);
                Assert.AreEqual(missing ? MessagePublicationBodyDisposition.ContentUnavailable : MessagePublicationBodyDisposition.StaleFence,
                    body.Disposition);
                Assert.IsNull(body.Body);
                Assert.AreEqual(TransactionOutcome.Committed, (await read.CommitAsync()).Outcome);
            }

            await using (ILocalTransaction attempt = await fixture.Factory.BeginAsync("Messaging"))
            {
                MessagePublicationAdmissionResult result = await fixture.Store.TryAdmitPublicationAsync(attempt.Context, candidate);
                Assert.AreEqual(expected, result.Disposition);
                Assert.IsNull(result.Admission);
                Assert.AreEqual(TransactionOutcome.Committed, (await attempt.CommitAsync()).Outcome);
            }

            MessagePublicationOutcomeResult outcome = await RecordCommittedAsync(fixture, admission with
            {
                Reservation = candidate
            },
                new(MessagePublicationDisposition.Confirmed));
            Assert.AreEqual(missing ? MessagePublicationSchedulingDisposition.RecordUnavailable : MessagePublicationSchedulingDisposition.StaleFence,
                outcome.Scheduling);
            Assert.AreEqual(missing ? MessagePublicationEvidenceDisposition.EvidenceUnavailable : MessagePublicationEvidenceDisposition.Conflict,
                outcome.Evidence);
        }

        MessageDeliveryExpiryInspection retained = (await ReadAsync(fixture, fixture.Store, receipt)).DeliveryExpiry!;
        Assert.IsFalse(retained.ConfirmationObserved);
        Assert.AreEqual(1L, retained.AdmissionSequence);
    }

    /// <summary>Invalid bytes and valid bytes from a different event cannot bypass the retained digest.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FinitePublicationChecksBodyIntegrityOnlyAfterTheLiveFence(bool validWire)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromMinutes(2))]);
        MessageStageReceipt receipt = await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessageReservation reservation = await ReserveCommittedAsync(fixture);
        byte[] replacement = validWire
            ? PostgresMessageFixture.Message(reservation.MessageId, value: 2).CopyBytes()
            : new byte[reservation.EncodedLength];
        Assert.HasCount(reservation.EncodedLength, replacement);
        await using var replace = fixture.Source.CreateCommand($"UPDATE {fixture.Table("outbox")} SET envelope=@bytes WHERE record_id=@id");
        replace.Parameters.AddWithValue("bytes", replacement);
        replace.Parameters.AddWithValue("id", receipt.RecordId);
        Assert.AreEqual(1, await replace.ExecuteNonQueryAsync());
        await using (ILocalTransaction stale = await fixture.Factory.BeginAsync("Messaging"))
        {
            MessagePublicationBodyRead refused = await fixture.Store.ReadReservedPublicationAsync(stale.Context,
                reservation with
                {
                    Owner = Guid.NewGuid()
                });
            Assert.AreEqual(MessagePublicationBodyDisposition.StaleFence, refused.Disposition);
            Assert.IsNull(refused.Body);
            Assert.AreEqual(TransactionOutcome.Committed, (await stale.CommitAsync()).Outcome);
        }

        await using ILocalTransaction reader = await fixture.Factory.BeginAsync("Messaging");
        var failure = await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => fixture.Store.ReadReservedPublicationAsync(reader.Context, reservation));
        Assert.AreEqual(validWire ? "Retained finite delivery body does not match its immutable reservation."
            : "Retained messaging envelope is corrupt.", failure.Message);
        Assert.IsTrue(reader.Context.IsRollbackOnly);
        Assert.AreEqual(TransactionOutcome.NotCommitted, (await reader.RollbackAsync()).Outcome);
        Assert.AreEqual(0L, (await ReadAsync(fixture, fixture.Store, receipt)).DeliveryExpiry!.AdmissionSequence);
    }
}
