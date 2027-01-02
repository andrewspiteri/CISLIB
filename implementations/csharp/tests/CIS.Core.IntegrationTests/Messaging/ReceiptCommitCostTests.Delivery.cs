using CIS.Messaging;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Messaging;

public sealed partial class ReceiptCommitCostTests
{
    private sealed record Delivery(MessageProcessingAttempt Attempt, MessageOutgoingRecord? Reply = null);

    private static Delivery[] Originals(int count) => Enumerable.Range(0, count)
        .Select(_ => new Delivery(PostgresMessageFixture.Attempt(PostgresMessageFixture.Message()))).ToArray();

    /// <summary>Bind every request to a distinct operation and its exact response before timing.</summary>
    private static Delivery Request()
    {
        EncodedMessage request = MessageWire.Encode(new(Guid.NewGuid(), MessageKind.Request, new("country.updated", 1),
            "producer", PostgresMessageFixture.EnvironmentName, DateTimeOffset.UnixEpoch, "1"u8.ToArray(),
            requestAttemptId: Guid.NewGuid(), replyRoute: new("producer", PostgresMessageFixture.EnvironmentName, Guid.NewGuid())));
        MessageProcessingAttempt attempt = PostgresMessageFixture.Attempt(request);
        MessageProcessingKey key = attempt.Key;
        attempt = attempt with
        {
            OperationBinding = new(new(key.Application, key.Environment, "scope:MT", "Update", key.MessageId.ToString("N")),
                new(key.Application, key.Environment, "country", "MT"))
        };
        EncodedMessage response = MessageWire.Encode(new(Guid.NewGuid(), MessageKind.Reply, new("country.reply", 1),
            key.Application, key.Environment, DateTimeOffset.UnixEpoch, "null"u8.ToArray(),
            requestAttemptId: request.Envelope.RequestAttemptId, inReplyToMessageId: key.MessageId));
        return new(attempt, new(Guid.NewGuid(), key.Application, key.Environment, new("CountryEvents", request.Envelope.ReplyRoute),
            response, MessageRecordPurpose.Reply, ProcessingKey: key));
    }

    private sealed partial class Session
    {
        /// <summary>Secure each real retry and its handoff in an independent committed owner outside the timed batch.</summary>
        internal async Task<Delivery[]> ScheduleAsync(int count)
        {
            Delivery[] deliveries = Originals(count);
            for (int i = 0; i < deliveries.Length; i++)
            {
                MessageProcessingAttempt attempt = deliveries[i].Attempt;
                await using var owner = await factory.BeginAsync("Messaging", token);
                await EnterAsync(owner.Context);
                var handoff = PostgresMessageFixture.Handoff(attempt);
                var result = await fixture.Store.SecureDispositionAsync(owner.Context,
                    new(attempt, MessageProcessingDisposition.RetryScheduled, handoff, "messaging.test_failure"), token);
                Assert.AreEqual(MessageDispositionResultKind.Secured, result.Disposition);
                Assert.AreEqual(handoff.RecordId, result.HandoffRecordId);
                Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync(token)).Outcome);

                deliveries[i] = new(attempt with
                {
                    DeliveryOrdinal = 2,
                    Purpose = MessageRecordPurpose.Retry,
                    HandoffRecordId = handoff.RecordId
                });
            }

            return deliveries;
        }
    }

    /// <summary>Read committed rows on a different connector. Check identities, exact bytes, protection, atomicity and duplicates.</summary>
    private static async Task ReconcileAsync(PostgresMessageFixture fixture, List<Delivery> orders, int synthetic,
        DateTime started, CancellationToken token)
    {
        var pending = orders.ToDictionary(item => item.Attempt.Key.MessageId);
        Assert.AreEqual((long)orders.Count + synthetic, await fixture.CountAsync("processing"));
        Assert.AreEqual((long)orders.Count, await fixture.CountAsync("business_record"));
        Assert.AreEqual(orders.LongCount(d => d.Reply is not null || d.Attempt.HandoffRecordId.HasValue),
            await fixture.CountAsync("outbox"));

        await using (var command = fixture.Source.CreateCommand($"""
            SELECT p.message_id, p.envelope, p.digest,
                b.value=1 AND p.claim_xid=b.native_xid AND p.state=1 AND p.generation=0
                AND p.payload_expires - INTERVAL '1 hour' BETWEEN @started AND statement_timestamp()
                AND p.protection_expires - INTERVAL '2 hours' BETWEEN @started AND statement_timestamp(),
                o.record_id, o.envelope, o.digest, o.purpose,
                o.original_message_id=p.message_id AND o.subscription=p.subscription AND o.ordinal=p.ordinal
                    AND o.generation=p.generation AND (p.reply_id IS NULL OR o.staged_xid=p.claim_xid)
            FROM {fixture.Table("processing")} p
            JOIN {fixture.Table("business_record")} b USING (message_id,subscription)
            LEFT JOIN {fixture.Table("outbox")} o ON o.record_id=coalesce(p.reply_id,p.handoff_id)
            """))
        {
            command.Parameters.AddWithValue("started", started);
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                Assert.IsTrue(pending.Remove(reader.GetGuid(0), out Delivery? item));
                Assert.IsNotNull(item);
                CollectionAssert.AreEqual(item.Attempt.Message.CopyBytes(), reader.GetFieldValue<byte[]>(1));
                CollectionAssert.AreEqual(item.Attempt.Message.Digest.CopyBytes(), reader.GetFieldValue<byte[]>(2));
                Assert.IsTrue(reader.GetBoolean(3));
                if ((item.Reply?.RecordId ?? item.Attempt.HandoffRecordId) is Guid id)
                {
                    EncodedMessage outgoing = item.Reply?.Message ?? item.Attempt.Message;
                    Assert.AreEqual(id, reader.GetGuid(4));
                    CollectionAssert.AreEqual(outgoing.CopyBytes(), reader.GetFieldValue<byte[]>(5));
                    CollectionAssert.AreEqual(outgoing.Digest.CopyBytes(), reader.GetFieldValue<byte[]>(6));
                    Assert.AreEqual((short)(item.Reply?.Purpose ?? MessageRecordPurpose.Retry), reader.GetInt16(7));
                    Assert.IsTrue(reader.GetBoolean(8));
                }
                else
                {
                    Assert.IsTrue(reader.IsDBNull(4));
                }
            }
        }

        Assert.IsEmpty(pending);
        await using var replay = await fixture.Factory.BeginAsync("Messaging", token);
        foreach (Delivery item in orders)
        {
            MessageProcessingClaim duplicate = await fixture.Store.ClaimProcessingAsync(replay.Context, item.Attempt, token);
            Assert.AreEqual(MessageClaimDisposition.HandledDuplicate, duplicate.Disposition);
            Assert.IsNotNull(duplicate.Record);
            Assert.AreEqual(MessageProcessingDisposition.Handled, duplicate.Record.Disposition);
            Assert.AreEqual(item.Attempt.HandoffRecordId.HasValue ? 4L : 2L, duplicate.Record.Version);
            Assert.AreEqual(item.Attempt.DeliveryOrdinal, duplicate.Record.DeliveryOrdinal);
            Assert.AreEqual(item.Attempt.OperationBinding, duplicate.Record.OperationBinding);
            Assert.AreEqual(item.Attempt.HandoffRecordId, duplicate.Record.HandoffRecordId);
            Assert.AreEqual(item.Reply?.RecordId, duplicate.Record.ReplyRecordId);
        }

        Assert.AreEqual(TransactionOutcome.Committed, (await replay.CommitAsync(token)).Outcome);
    }
}
