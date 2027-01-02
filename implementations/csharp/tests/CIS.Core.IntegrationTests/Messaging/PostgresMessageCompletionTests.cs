using System.Data.Common;
using CIS.Messaging;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Messaging;

/// <summary>Exercises the conditional success update independently of claim and terminal reply arbitration.</summary>
[TestClass]
[DoNotParallelize]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
public sealed class PostgresMessageCompletionTests
{
    /// <summary>A warmed connection must still match every identity and delivery field after the table grows.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OriginalCompletionRequiresEveryKeyAndDeliveryFieldAfterGrowth(bool expirySchema)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: expirySchema);
        await using (var login = await fixture.Source.OpenConnectionAsync())
        {
            Assert.IsTrue(await fixture.Store.ConfigureReceiptPlansAsync(login));
        }

        await PopulateHistoryAsync(fixture);

        MessageProcessingAttempt attempt = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
        MessageProcessingKey key = attempt.Key;
        MessageProcessingAttempt sibling = PostgresMessageFixture.Attempt(attempt.Message, "Neighbors");
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessageProcessingRecord original = await ClaimAsync(fixture, owner.Context, attempt);
        MessageProcessingRecord independent = await ClaimAsync(fixture, owner.Context, sibling);

        var exact = new MessageProcessingCompletion(key, original.Version, original.DeliveryOrdinal);
        MessageProcessingCompletion[] mismatches =
        [
            exact with { Key = new("other-service", key.Environment, key.Subscription, key.MessageId) },
            exact with { Key = new(key.Application, "other-environment", key.Subscription, key.MessageId) },
            exact with { Key = new(key.Application, key.Environment, "Other", key.MessageId) },
            exact with { Key = new(key.Application, key.Environment, key.Subscription, Guid.NewGuid()) },
            exact with { ExpectedOrdinal = 2 },
            exact with { Generation = 1 },
            exact with { ExpectedVersion = original.Version + 1 },
            exact with { OperationBinding = Binding(key, "MT") }
        ];
        foreach (MessageProcessingCompletion mismatch in mismatches)
        {
            Assert.IsFalse(await fixture.Store.CompleteProcessingAsync(owner.Context, mismatch), mismatch.ToString());
        }

        Assert.AreEqual(original, await fixture.Store.ReadProcessingAsync(owner.Context, key));
        Assert.IsTrue(await fixture.Store.CompleteProcessingAsync(owner.Context, exact));
        Assert.IsFalse(await fixture.Store.CompleteProcessingAsync(owner.Context, exact with
        {
            ExpectedVersion = original.Version + 1
        }),
            "The same owner and current version cannot complete an already handled receipt.");
        Assert.AreEqual(independent, await fixture.Store.ReadProcessingAsync(owner.Context, sibling.Key));
        Assert.IsTrue(await fixture.Store.CompleteProcessingAsync(owner.Context, exact with
        {
            Key = sibling.Key
        }));
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        Assert.AreEqual(2203L, await fixture.CountAsync("processing"));
    }

    /// <summary>Isolates claim and staging transaction ownership from state, binding, version and reply linkage.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MatchingReadyReceiptCannotSubstituteForTheNativeOwnerOrExceedTheVersionLimit(bool expirySchema)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: expirySchema);
        MessageProcessingAttempt request = Request();
        MessageOutgoingRecord reply = Reply(request);
        MessageProcessingRecord original;
        await using (ILocalTransaction previous = await fixture.Factory.BeginAsync("Messaging"))
        {
            original = await ClaimAsync(fixture, previous.Context, request);
            await fixture.Store.StageAsync(previous.Context, reply);
            // Deliberately leave an invalid committed Ready row. A real dispatcher must complete or roll back.
            Assert.AreEqual(TransactionOutcome.Committed, (await previous.CommitAsync()).Outcome);
        }

        await using ILocalTransaction other = await fixture.Factory.BeginAsync("Messaging");
        var completion = new MessageProcessingCompletion(request.Key, original.Version, 1, OperationBinding: request.OperationBinding);
        Assert.IsFalse(await fixture.Store.CompleteProcessingAsync(other.Context, completion));
        Assert.AreEqual(original, await fixture.Store.ReadProcessingAsync(other.Context, request.Key));

        // Change just the claim owner in this rollback-only experiment. The reply is still foreign.
        await ChangeOneRowAsync(other.Context, $"UPDATE {fixture.Table("processing")} SET claim_xid=pg_current_xact_id()");
        Assert.IsFalse(await fixture.Store.CompleteProcessingAsync(other.Context, completion with
        {
            ReplyRecordId = reply.RecordId
        }));
        Assert.AreEqual(original, await fixture.Store.ReadProcessingAsync(other.Context, request.Key));

        await ChangeOneRowAsync(other.Context, $"UPDATE {fixture.Table("processing")} SET version=9223372036854775807");
        Assert.IsFalse(await fixture.Store.CompleteProcessingAsync(other.Context, completion with
        {
            ExpectedVersion = long.MaxValue
        }));
        Assert.AreEqual(original with
        {
            Version = long.MaxValue
        }, await fixture.Store.ReadProcessingAsync(other.Context, request.Key));
        Assert.AreEqual(TransactionOutcome.NotCommitted, (await other.RollbackAsync()).Outcome);
    }

    /// <summary>Only the exact bound reply commits with the business effect, and a duplicate sees the retained result.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BoundReplyAndBusinessEffectRollbackTogetherAndReplayTheCommittedResult(bool expirySchema)
    {
        var retention = new MessageRetentionPolicy(publishedPayloadRetention: TimeSpan.FromHours(1),
            inboxProtectionRetention: TimeSpan.FromHours(2), supportedRedriveHorizon: TimeSpan.FromHours(1),
            maximumDeliveryAge: TimeSpan.FromHours(1));
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(retention, deliveryExpirySchema: expirySchema);
        MessageProcessingAttempt request = Request();
        MessageProcessingKey key = request.Key;
        MessageOutgoingRecord reply = Reply(request);
        var exact = new MessageProcessingCompletion(key, 1, 1, ReplyRecordId: reply.RecordId, OperationBinding: request.OperationBinding);
        await using (ILocalTransaction first = await fixture.Factory.BeginAsync("Messaging"))
        {
            MessageProcessingRecord original = await ClaimAsync(fixture, first.Context, request);
            await fixture.InsertBusinessAsync(first.Context, key.MessageId);
            await fixture.Store.StageAsync(first.Context, reply);

            MessageProcessingAttempt sibling = request with
            {
                Key = new(key.Application, key.Environment, "Neighbors", key.MessageId)
            };
            await ClaimAsync(fixture, first.Context, sibling);
            MessageOutgoingRecord unrelated = Reply(sibling);
            await fixture.Store.StageAsync(first.Context, unrelated);
            Assert.IsFalse(await fixture.Store.CompleteProcessingAsync(first.Context, exact with
            {
                ReplyRecordId = unrelated.RecordId
            }));
            Assert.IsFalse(await fixture.Store.CompleteProcessingAsync(first.Context, exact with
            {
                OperationBinding = null
            }));
            Assert.IsFalse(await fixture.Store.CompleteProcessingAsync(first.Context, exact with
            {
                OperationBinding = Binding(key, "IT")
            }));
            Assert.AreEqual(original, await fixture.Store.ReadProcessingAsync(first.Context, key));

            Assert.IsTrue(await fixture.Store.CompleteProcessingAsync(first.Context, exact));
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await first.RollbackAsync()).Outcome);
        }

        Assert.AreEqual(0L, await fixture.CountAsync("processing"));
        Assert.AreEqual(0L, await fixture.CountAsync("business_record"));
        Assert.AreEqual(0L, await fixture.CountAsync("outbox"));

        DateTime before;
        DateTime after;
        await using (ILocalTransaction retry = await fixture.Factory.BeginAsync("Messaging"))
        {
            await ClaimAsync(fixture, retry.Context, request);
            await fixture.InsertBusinessAsync(retry.Context, key.MessageId);
            await fixture.Store.StageAsync(retry.Context, reply);
            before = await DatabaseClockAsync(retry.Context);
            Assert.IsTrue(await fixture.Store.CompleteProcessingAsync(retry.Context, exact));
            after = await DatabaseClockAsync(retry.Context);
            Assert.AreEqual(TransactionOutcome.Committed, (await retry.CommitAsync()).Outcome);
        }

        await using ILocalTransaction duplicate = await fixture.Factory.BeginAsync("Messaging");
        MessageProcessingClaim replay = await fixture.Store.ClaimProcessingAsync(duplicate.Context, request);
        Assert.AreEqual(MessageClaimDisposition.HandledDuplicate, replay.Disposition);
        Assert.IsNotNull(replay.Record);
        Assert.AreEqual(MessageProcessingDisposition.Handled, replay.Record.Disposition);
        Assert.AreEqual(2L, replay.Record.Version);
        Assert.AreEqual(reply.RecordId, replay.Record.ReplyRecordId);
        Assert.AreEqual(request.OperationBinding, replay.Record.OperationBinding);
        Assert.AreEqual(request.Message.Digest, replay.Record.Digest);
        Assert.AreEqual(TransactionOutcome.Committed, (await duplicate.CommitAsync()).Outcome);

        Assert.AreEqual(1L, await fixture.CountAsync("processing"));
        Assert.AreEqual(1L, await fixture.CountAsync("business_record"));
        Assert.AreEqual(1L, await fixture.CountAsync("outbox"));
        await using var observation = fixture.Source.CreateCommand($"""
            SELECT p.claim_xid=b.native_xid AND p.claim_xid=o.staged_xid
                AND p.updated_at BETWEEN @before AND @after
                AND p.payload_expires - INTERVAL '1 hour' BETWEEN @before AND @after
                AND p.protection_expires - INTERVAL '2 hours' BETWEEN @before AND @after
            FROM {fixture.Table("processing")} AS p
            JOIN {fixture.Table("business_record")} AS b USING (message_id,subscription)
            JOIN {fixture.Table("outbox")} AS o ON o.record_id=p.reply_id
            """);
        observation.Parameters.AddWithValue("before", before);
        observation.Parameters.AddWithValue("after", after);
        Assert.IsTrue(await observation.ExecuteScalarAsync() is true);
    }

    /// <summary>Bracket all three independent clock_timestamp calls without assuming column evaluation order.</summary>
    private static Task<DateTime> DatabaseClockAsync(ILocalTransactionContext context)
        => context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            await using DbCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT clock_timestamp()";
            return Assert.IsInstanceOfType<DateTime>(await command.ExecuteScalarAsync(token));
        });

    /// <summary>Complete one ordinary delivery, then expand its history with independent subscriptions in one statement.</summary>
    private static async Task PopulateHistoryAsync(PostgresMessageFixture fixture)
    {
        MessageProcessingAttempt seed = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessageProcessingRecord original = await ClaimAsync(fixture, owner.Context, seed);
        Assert.IsTrue(await fixture.Store.CompleteProcessingAsync(owner.Context, new(seed.Key, original.Version, 1)));
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);

        await fixture.SqlAsync($"""
            INSERT INTO {fixture.Table("processing")}
                (record_id,application,environment,subscription,message_id,digest,envelope,provenance,ordinal,state,version)
            SELECT gen_random_uuid(),application,environment,'History-'||n,message_id,digest,envelope,provenance,ordinal,state,version
            FROM {fixture.Table("processing")} CROSS JOIN generate_series(1,2200) AS history(n)
            """);
    }

    private static async Task<MessageProcessingRecord> ClaimAsync(PostgresMessageFixture fixture, ILocalTransactionContext context,
        MessageProcessingAttempt attempt)
    {
        MessageProcessingClaim claim = await fixture.Store.ClaimProcessingAsync(context, attempt);
        Assert.AreEqual(MessageClaimDisposition.Acquired, claim.Disposition);
        Assert.IsNotNull(claim.Record);
        return claim.Record;
    }

    private static Task ChangeOneRowAsync(ILocalTransactionContext context, string sql)
        => context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            await using DbCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            Assert.AreEqual(1, await command.ExecuteNonQueryAsync(token));
        });

    private static MessageOperationBinding Binding(MessageProcessingKey key, string resource)
        => new(new(key.Application, key.Environment, "scope:MT", "Update", "original-key"),
            new(key.Application, key.Environment, "country", resource));

    private static MessageProcessingAttempt Request()
    {
        EncodedMessage request = MessageWire.Encode(new(Guid.NewGuid(), MessageKind.Request, new("country.updated", 1),
            "producer", PostgresMessageFixture.EnvironmentName, DateTimeOffset.UnixEpoch, "1"u8.ToArray(),
            requestAttemptId: Guid.NewGuid(), replyRoute: new("producer", PostgresMessageFixture.EnvironmentName, Guid.NewGuid())));
        MessageProcessingAttempt attempt = PostgresMessageFixture.Attempt(request);
        return attempt with
        {
            OperationBinding = Binding(attempt.Key, "MT")
        };
    }

    private static MessageOutgoingRecord Reply(MessageProcessingAttempt request)
    {
        MessageProcessingKey key = request.Key;
        EncodedMessage reply = MessageWire.Encode(new(Guid.NewGuid(), MessageKind.Reply, new("country.reply", 1),
            key.Application, key.Environment, DateTimeOffset.UnixEpoch, "null"u8.ToArray(),
            requestAttemptId: request.Message.Envelope.RequestAttemptId, inReplyToMessageId: key.MessageId));
        return new(Guid.NewGuid(), key.Application, key.Environment, new("CountryEvents", request.Message.Envelope.ReplyRoute),
            reply, MessageRecordPurpose.Reply, ProcessingKey: key);
    }
}
