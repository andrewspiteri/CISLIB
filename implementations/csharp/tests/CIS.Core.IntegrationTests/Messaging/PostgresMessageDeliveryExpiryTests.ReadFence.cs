using System.Data;
using CIS.Messaging;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Messaging;

public sealed partial class PostgresMessageDeliveryExpiryTests
{
    /// <summary>A rejected caller must receive no payload from PostgreSQL, even if the public result discards it.</summary>
    /// <example>A lease extended by one .NET tick rounds to the stored microsecond but is a different fence.</example>
    [TestMethod]
    public async Task RejectedFiniteReadsNeverTransferTheEncodedEnvelope()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(1))]);
        EncodedMessage message = PostgresMessageFixture.Message();
        await StageCommittedAsync(fixture, message);
        MessageReservation item = await ReserveCommittedAsync(fixture);
        MessageDeliveryExpiry expiry = item.DeliveryExpiry!;
        var later = new MessageDeliveryExpiry(expiry.PolicyId, expiry.PolicyVersion, expiry.PolicyFingerprint,
            expiry.ConfigurationRevision, expiry.Window, expiry.ExpiryMetadataRetention, expiry.DatabaseRecordedAtUtc.AddSeconds(1),
            expiry.DeadlineUtc.AddSeconds(1), expiry.MetadataDeadlineUtc!.Value.AddSeconds(1))
        {
            StoreAlias = expiry.StoreAlias,
            Contract = expiry.Contract
        };
        var changed = new MessageDeliveryExpiry(expiry.PolicyId, expiry.PolicyVersion, expiry.PolicyFingerprint,
            "deployment-v2", expiry.Window, expiry.ExpiryMetadataRetention, expiry.DatabaseRecordedAtUtc,
            expiry.DeadlineUtc, expiry.MetadataDeadlineUtc)
        {
            StoreAlias = expiry.StoreAlias,
            Contract = expiry.Contract
        };
        MessageReservation[] stale =
        [
            item with { MessageId = Guid.NewGuid() },
            item with { Destination = new("Different") },
            item with { Destination = new(Route, new(Application, Environment, Guid.NewGuid())) },
            item with { Owner = Guid.NewGuid() },
            item with { Version = item.Version + 1 },
            item with { ExpiresAtUtc = item.ExpiresAtUtc.AddTicks(1) },
            item with { ExpiresAtUtc = item.ExpiresAtUtc.AddSeconds(1) },
            item with { ExpiresAtUtc = DateTimeOffset.MinValue },
            item with { ExpiresAtUtc = DateTimeOffset.MaxValue },
            item with { Digest = new MessageDigest(new byte[32]) },
            item with { EncodedLength = item.EncodedLength + 1 },
            item with { Purpose = MessageRecordPurpose.Retry },
            item with { TargetSubscription = "Other" },
            item with { ProcessingKey = new(Application, Environment, "Other", item.MessageId) },
            item with { DeliveryOrdinal = 2 },
            item with { Generation = 1 },
            item with { DeliveryExpiry = later },
            item with { DeliveryExpiry = changed },
            item with { DeliveryExpiry = expiry with { StoreAlias = "Other" } },
            item with { DeliveryExpiry = expiry with { StoreAlias = null } },
            item with { DeliveryExpiry = expiry with { StoreAlias = "bad\0claim" } },
            item with { DeliveryExpiry = expiry with { StoreAlias = "bad\ud800claim" } },
            item with { DeliveryExpiry = expiry with { StoreAlias = new string('a', 65) } },
            item with { DeliveryExpiry = expiry with { Contract = null } },
            item with { DeliveryExpiry = expiry with { Contract = new("country.updated", 2) } },
            item with { DeliveryExpiry = expiry with { Contract = new("other.event", 1) } }
        ];
        var payloads = ObserveReturnedBytes(fixture);
        foreach (MessageReservation candidate in stale)
        {
            await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
            MessagePublicationBodyRead read = await fixture.Store.ReadReservedPublicationAsync(owner.Context, candidate);
            Assert.AreEqual(MessagePublicationBodyDisposition.StaleFence, read.Disposition);
            Assert.IsNull(read.Body);
            Assert.IsEmpty(payloads);
            Assert.IsTrue((await owner.RollbackAsync()).RollbackConfirmed);
        }

        await using ILocalTransaction active = await fixture.Factory.BeginAsync("Messaging");
        MessagePublicationBodyRead body = await fixture.Store.ReadReservedPublicationAsync(active.Context, item);
        Assert.AreEqual(MessagePublicationBodyDisposition.Available, body.Disposition);
        CollectionAssert.AreEqual(message.CopyBytes(), payloads.Single());
        Assert.IsTrue((await active.RollbackAsync()).RollbackConfirmed);
    }

    /// <summary>Injects a corrupt result length after SQL eligibility without changing the database constraints.</summary>
    [TestMethod]
    [DataRow(0)]
    [DataRow(int.MaxValue)]
    public async Task ReadRejectsACorruptLengthBeforeDecodingAnEligibleEnvelope(int length)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromMinutes(2))]);
        await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessageReservation item = await ReserveCommittedAsync(fixture);
        var observed = ObserveReturnedBytes(fixture, length);
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => fixture.Store.ReadReservedPublicationAsync(owner.Context, item));
        Assert.AreEqual("Retained messaging envelope length is corrupt.", error.Message);
        Assert.HasCount(1, observed);
        Assert.IsTrue(owner.Context.IsRollbackOnly);
        Assert.IsTrue((await owner.RollbackAsync()).RollbackConfirmed);
    }

    /// <summary>The inclusive storage bounds remain representable. Mismatched metadata still fails the immutable fence.</summary>
    /// <example>A result claiming the maximum size for a smaller envelope must return no body without faulting the owner.</example>
    [TestMethod]
    [DataRow(1)]
    [DataRow(MessagingLimits.MaximumSupportedPayloadBytes + MessagingLimits.MaximumMetadataBytes)]
    public async Task ReadDistinguishesLegalLengthBoundariesFromCorruptLengths(int length)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromMinutes(2))]);
        await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessageReservation item = await ReserveCommittedAsync(fixture);
        Assert.AreNotEqual(length, item.EncodedLength);
        var observed = ObserveReturnedBytes(fixture, length);
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessagePublicationBodyRead result = await fixture.Store.ReadReservedPublicationAsync(owner.Context, item);
        Assert.AreEqual(MessagePublicationBodyDisposition.StaleFence, result.Disposition);
        Assert.IsNull(result.Body);
        Assert.HasCount(1, observed);
        Assert.IsFalse(owner.Context.IsRollbackOnly);
        Assert.IsTrue((await owner.RollbackAsync()).RollbackConfirmed);
    }

    /// <summary>Missing eligible content never produces a usable read, even when the remaining metadata is correct.</summary>
    [TestMethod]
    public async Task MissingBodyAfterEligibilityReturnsContentUnavailable()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromMinutes(2))]);
        await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessageReservation item = await ReserveCommittedAsync(fixture);
        var observed = ObserveReturnedBytes(fixture, omitEnvelope: true);
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessagePublicationBodyRead result = await fixture.Store.ReadReservedPublicationAsync(owner.Context, item);
        Assert.AreEqual(MessagePublicationBodyDisposition.ContentUnavailable, result.Disposition);
        Assert.IsNull(result.Body);
        Assert.IsEmpty(observed);
        Assert.IsTrue((await owner.RollbackAsync()).RollbackConfirmed);
    }

    /// <summary>A pending confirmation must settle before the reader projects the envelope.</summary>
    /// <example>Commit suppresses the bytes. Rollback leaves the same protected reservation readable.</example>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ReadWaitsForSettlementBeforeInspectingTheLockedTuple(bool commit)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromMinutes(2))]);
        EncodedMessage message = PostgresMessageFixture.Message();
        await StageCommittedAsync(fixture, message);
        MessageReservation item = await ReserveCommittedAsync(fixture);
        MessagePublicationAdmission admission = await AdmitCommittedAsync(fixture, item);
        await using ILocalTransaction settlement = await fixture.Factory.BeginAsync("Messaging");
        var update = new MessagePublicationOutcomeUpdate(admission, new(MessagePublicationDisposition.Confirmed));
        var prepared = await fixture.Store.RecordPublicationOutcomeAsync(settlement.Context, update);
        Assert.AreEqual(MessagePublicationSchedulingDisposition.Updated, prepared.Scheduling);

        await using ILocalTransaction reader = await fixture.Factory.BeginAsync("Messaging");
        int backend = await fixture.BackendAsync(reader.Context);
        var payloads = ObserveReturnedBytes(fixture);
        Task<MessagePublicationBodyRead> pending = fixture.Store.ReadReservedPublicationAsync(reader.Context, item);
        try
        {
            await fixture.WaitForLockAsync(backend);
            Assert.IsFalse(pending.IsCompleted);
            Assert.IsEmpty(payloads);
        }
        finally
        {
            if (commit)
            {
                Assert.AreEqual(TransactionOutcome.Committed, (await settlement.CommitAsync()).Outcome);
            }
            else
            {
                Assert.IsTrue((await settlement.RollbackAsync()).RollbackConfirmed);
            }
        }

        MessagePublicationBodyRead observed = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        if (commit)
        {
            Assert.AreEqual(MessagePublicationBodyDisposition.StaleFence, observed.Disposition);
            Assert.IsNull(observed.Body);
            Assert.IsEmpty(payloads);
        }
        else
        {
            Assert.AreEqual(MessagePublicationBodyDisposition.Available, observed.Disposition);
            CollectionAssert.AreEqual(message.CopyBytes(), payloads.Single());
        }
        Assert.IsTrue((await reader.RollbackAsync()).RollbackConfirmed);
    }

    /// <summary>The clock sampled after the share lock controls whether PostgreSQL can send the body.</summary>
    [TestMethod]
    public async Task FiniteReadThatWaitsAcrossExpiryReturnsNoBytes()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [Binding(TimeSpan.FromSeconds(2))]);
        MessageStageReceipt receipt = await StageCommittedAsync(fixture, PostgresMessageFixture.Message());
        MessageReservation item = await ReserveCommittedAsync(fixture);
        var payloads = ObserveReturnedBytes(fixture);
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessagePublicationBodyRead body = await CrossDeadlineUnderLockAsync(fixture, receipt, owner.Context,
            () => fixture.Store.ReadReservedPublicationAsync(owner.Context, item));
        Assert.AreEqual(MessagePublicationBodyDisposition.Expired, body.Disposition);
        Assert.IsNull(body.Body);
        Assert.IsEmpty(payloads);
        Assert.IsTrue((await owner.RollbackAsync()).RollbackConfirmed);
    }

    /// <summary>Inspect the native result before the store reads it. Only the envelope can exceed a 32-byte digest.</summary>
    /// <remarks>Each intercepted command executes once on its real transaction. The copied result keeps the database clock and locks intact.</remarks>
    private static List<byte[]> ObserveReturnedBytes(PostgresMessageFixture fixture, int? corruptLength = null, bool omitEnvelope = false)
    {
        var payloads = new List<byte[]>();
        fixture.Boundary.ExecuteReaderOverride = async (command, behavior, token) =>
        {
            await using var native = await command.ExecuteReaderAsync(behavior, token);
            var results = new DataTable();
            for (int i = 0; i < native.FieldCount; i++)
            {
                var column = results.Columns.Add(native.GetName(i), native.GetFieldType(i));
                if (column.DataType == typeof(DateTime))
                {
                    column.DateTimeMode = DataSetDateTime.Utc;
                }
            }

            while (await native.ReadAsync(token))
            {
                var values = new object[native.FieldCount];
                native.GetValues(values);
                if (corruptLength is { } length)
                {
                    values[native.GetOrdinal("encoded_length")] = length;
                }
                if (omitEnvelope)
                {
                    values[native.GetOrdinal("eligible_envelope")] = DBNull.Value;
                }
                payloads.AddRange(values.OfType<byte[]>().Where(bytes => bytes.Length > 32));
                results.Rows.Add(values);
            }
            return results.CreateDataReader();
        };
        return payloads;
    }
}
