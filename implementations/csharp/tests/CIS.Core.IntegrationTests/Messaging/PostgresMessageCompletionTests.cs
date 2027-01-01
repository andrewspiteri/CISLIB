using CIS.Messaging;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Messaging;

/// <summary>Exercises the fresh no-reply path and the generic anchored path against the same v3 owner checks.</summary>
[TestClass]
[DoNotParallelize]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
public sealed class PostgresMessageCompletionTests
{
    /// <summary>A fresh no-reply update must leave the empty anchors alone. A retry retains its verified handoff.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OriginalAndRetryRequireTheSameFencesAndSecureExactlyOnce(bool retry)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true);
        MessageProcessingAttempt attempt = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message()) with
        {
            OperationBinding = new(new(PostgresMessageFixture.Application, PostgresMessageFixture.EnvironmentName, "scope:MT", "Update", "original-key"),
                new(PostgresMessageFixture.Application, PostgresMessageFixture.EnvironmentName, "country", "MT"))
        };
        if (retry)
        {
            await using ILocalTransaction handoff = await fixture.Factory.BeginAsync("Messaging");
            MessageDispositionResult scheduled = await fixture.Store.SecureDispositionAsync(handoff.Context,
                new(attempt, MessageProcessingDisposition.RetryScheduled, PostgresMessageFixture.Handoff(attempt), "messaging.test_failure"));
            Assert.AreEqual(TransactionOutcome.Committed, (await handoff.CommitAsync()).Outcome);
            attempt = attempt with
            {
                Purpose = MessageRecordPurpose.Retry,
                DeliveryOrdinal = 2,
                HandoffRecordId = scheduled.HandoffRecordId
            };
        }

        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessageProcessingClaim claim = await fixture.Store.ClaimProcessingAsync(owner.Context, attempt);
        Assert.AreEqual(MessageClaimDisposition.Acquired, claim.Disposition);
        var completion = new MessageProcessingCompletion(attempt.Key, claim.Record!.Version, attempt.DeliveryOrdinal, OperationBinding: attempt.OperationBinding);
        Assert.IsFalse(await fixture.Store.CompleteProcessingAsync(owner.Context, completion with
        {
            OperationBinding = null
        }));
        Assert.IsFalse(await fixture.Store.CompleteProcessingAsync(owner.Context, completion with
        {
            Generation = 1
        }));
        Assert.IsFalse(await fixture.Store.CompleteProcessingAsync(owner.Context, completion with
        {
            ExpectedOrdinal = attempt.DeliveryOrdinal + 1
        }));
        Assert.IsFalse(await fixture.Store.CompleteProcessingAsync(owner.Context, completion with
        {
            ExpectedVersion = completion.ExpectedVersion + 1
        }));
        Assert.IsFalse(await fixture.Store.CompleteProcessingAsync(owner.Context, completion with
        {
            ReplyRecordId = Guid.NewGuid()
        }));

        List<string> commands = [];
        fixture.Boundary.ExecuteReaderOverride = (command, behavior, token) =>
        {
            Assert.AreEqual(retry, command.Parameters.Contains("reply"));
            commands.Add(command.CommandText);
            return command.ExecuteReaderAsync(behavior, token);
        };
        Assert.IsTrue(await fixture.Store.CompleteProcessingAsync(owner.Context, completion));
        fixture.Boundary.ExecuteReaderOverride = null;
        string update = commands.Single();
        Assert.AreEqual(retry, update.Contains(fixture.Table("outbox"), StringComparison.Ordinal));
        Assert.AreEqual(retry, update.Contains("@reply", StringComparison.Ordinal));
        Assert.IsFalse(await fixture.Store.CompleteProcessingAsync(owner.Context, completion));
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);

        await using ILocalTransaction repeated = await fixture.Factory.BeginAsync("Messaging");
        MessageProcessingClaim replay = await fixture.Store.ClaimProcessingAsync(repeated.Context, attempt);
        Assert.AreEqual(MessageClaimDisposition.HandledDuplicate, replay.Disposition);
        Assert.AreEqual(attempt.HandoffRecordId, replay.Record!.HandoffRecordId);
        Assert.IsNull(replay.Record.ReplyRecordId);
        Assert.AreEqual(attempt.OperationBinding, replay.Record.OperationBinding);
        Assert.AreEqual(attempt.Message.Digest, replay.Record.Digest);
        Assert.AreEqual(claim.Record.Version + 1, replay.Record.Version);
        Assert.AreEqual(TransactionOutcome.Committed, (await repeated.CommitAsync()).Outcome);
    }

    /// <summary>Cancellation at either native command rolls back the owner and leaves the original delivery claimable.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CancellationAtClaimOrCompletionReleasesTheOriginal(bool afterHandler)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true);
        MessageProcessingAttempt attempt = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        if (afterHandler)
        {
            MessageProcessingClaim claim = await fixture.Store.ClaimProcessingAsync(owner.Context, attempt);
            Assert.AreEqual(MessageClaimDisposition.Acquired, claim.Disposition);
            await fixture.InsertBusinessAsync(owner.Context, attempt.Key.MessageId);
        }

        using var stop = new CancellationTokenSource();
        fixture.Boundary.ExecuteReaderOverride = (command, behavior, token) =>
        {
            stop.Cancel();
            return command.ExecuteReaderAsync(behavior, token);
        };
        if (afterHandler)
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                fixture.Store.CompleteProcessingAsync(owner.Context, new(attempt.Key, 1, 1), stop.Token));
        }
        else
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                fixture.Store.ClaimProcessingAsync(owner.Context, attempt, stop.Token));
        }

        fixture.Boundary.ExecuteReaderOverride = null;
        Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);
        Assert.AreEqual(0L, await fixture.CountAsync("processing"));
        Assert.AreEqual(0L, await fixture.CountAsync("business_record"));
        await using ILocalTransaction repeated = await fixture.Factory.BeginAsync("Messaging");
        Assert.AreEqual(MessageClaimDisposition.Acquired, (await fixture.Store.ClaimProcessingAsync(repeated.Context, attempt)).Disposition);
        Assert.IsTrue(await fixture.Store.CompleteProcessingAsync(repeated.Context, new(attempt.Key, 1, 1)));
        Assert.AreEqual(TransactionOutcome.Committed, (await repeated.CommitAsync()).Outcome);
    }

    /// <summary>A changed owner row after handler entry must never acquire a false receipt or silently lose an anchor.</summary>
    [TestMethod]
    [DataRow("reply_id")]
    [DataRow("handoff_id")]
    [DataRow("claim_xid")]
    public async Task UnexpectedFreshOwnerStateRefusesCompletionAndRollsBackEffects(string column)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true);
        MessageProcessingAttempt attempt = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessageProcessingClaim claim = await fixture.Store.ClaimProcessingAsync(owner.Context, attempt);
        Assert.AreEqual(MessageClaimDisposition.Acquired, claim.Disposition);
        await fixture.InsertBusinessAsync(owner.Context, attempt.Key.MessageId);
        MessageOutgoingRecord staged = PostgresMessageFixture.Outgoing(PostgresMessageFixture.Message());
        await fixture.Store.StageAsync(owner.Context, staged);

        await owner.Context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            string mutation = column == "claim_xid" ? "claim_xid='1'::xid8" : $"{column}='{staged.RecordId}'";
            command.CommandText = $"UPDATE {fixture.Table("processing")} SET {mutation} WHERE message_id='{attempt.Key.MessageId}'";
            Assert.AreEqual(1, await command.ExecuteNonQueryAsync(token));
        });

        MessageProcessingRecord? before = await fixture.Store.ReadProcessingAsync(owner.Context, attempt.Key);
        Assert.IsFalse(await fixture.Store.CompleteProcessingAsync(owner.Context, new(attempt.Key, claim.Record!.Version, 1)));
        Assert.AreEqual(before, await fixture.Store.ReadProcessingAsync(owner.Context, attempt.Key));
        Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);
        Assert.AreEqual(0L, await fixture.CountAsync("processing"));
        Assert.AreEqual(0L, await fixture.CountAsync("business_record"));
        Assert.AreEqual(0L, await fixture.CountAsync("outbox"));
    }
}
