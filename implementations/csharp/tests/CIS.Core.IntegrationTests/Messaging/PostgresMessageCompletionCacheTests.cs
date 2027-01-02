using System.Diagnostics;
using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Messaging;

/// <summary>Verifies statement separation using the actual commands sent by the store on a disposable schema.</summary>
[TestClass]
[DoNotParallelize]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
public sealed class PostgresMessageCompletionCacheTests
{
    private const long SplitBytes = 128 * 1024;

    /// <summary>A size observation belongs to one transaction. Reusing the store must never transfer it to a new owner.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OriginalCompletionSeparatesStatementIdentitiesAtTheHeapBoundaryAndAfterRollback(bool expirySchema)
    {
        using ActivityListener listener = Listen();
        var commands = new List<string>();
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(
            deliveryExpirySchema: expirySchema, observeCommand: commands.Add);
        await using (var login = await fixture.Source.OpenConnectionAsync())
        {
            Assert.IsTrue(await fixture.Store.ConfigureReceiptPlansAsync(login));
        }

        string small = await CompleteOriginalAsync(fixture, commands, "Seed");
        await GrowToAsync(fixture, SplitBytes);

        MessageProcessingAttempt attempt = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
        string grown;
        await using (ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging"))
        {
            MessageProcessingCompletion completion = await ClaimOriginalAsync(fixture, commands, owner.Context, attempt);
            Assert.AreEqual(SplitBytes, await HeapBytesAsync(fixture));

            // A second transaction without a claim uses the fallback text even while this owner has a large-table hint.
            await using (ILocalTransaction other = await fixture.Factory.BeginAsync("Messaging"))
            {
                var missing = new MessageProcessingCompletion(PostgresMessageFixture.Attempt(PostgresMessageFixture.Message()).Key, 1, 1);
                Assert.AreEqual(small, await CompletionTextAsync(fixture, commands, other.Context, missing, expected: false));
                Assert.AreEqual(TransactionOutcome.NotCommitted, (await other.RollbackAsync()).Outcome);
            }

            // The very same participant has no marker in a second store instance.
            var independent = new PostgreSqlMessagingStore(new()
            {
                Schema = fixture.Schema,
                SchemaVersion = expirySchema ? PostgreSqlMessagingSchema.DeliveryExpiryVersion : PostgreSqlMessagingSchema.Version
            });
            commands.Clear();
            Assert.IsFalse(await independent.CompleteProcessingAsync(owner.Context, completion with
            {
                ExpectedOrdinal = 2
            }));
            Assert.AreEqual(small, commands.Single());

            grown = await CompletionTextAsync(fixture, commands, owner.Context, completion);
            Assert.AreNotEqual(small, grown);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);
        }

        await using (ILocalTransaction retry = await fixture.Factory.BeginAsync("Messaging"))
        {
            MessageProcessingCompletion completion = await ClaimOriginalAsync(fixture, commands, retry.Context, attempt);
            Assert.AreEqual(grown, await CompletionTextAsync(fixture, commands, retry.Context, completion));
            Assert.AreEqual(TransactionOutcome.Committed, (await retry.CommitAsync()).Outcome);
        }

        // Only this fixture owns the schema, including the referencing outbox and rejection tables.
        await fixture.SqlAsync($"TRUNCATE TABLE {fixture.Table("processing")} CASCADE");
        Assert.AreEqual(0L, await HeapBytesAsync(fixture));
        Assert.AreEqual(small, await CompleteOriginalAsync(fixture, commands, "Fresh"));
    }

    /// <summary>Only a returned retry update acquires the claim and selects the corresponding completion statement.</summary>
    [TestMethod]
    public async Task SuppressedRetryUpdateLeavesTheScheduledHandoffAndCanBeRetriedOnTheGrownHeap()
    {
        using ActivityListener listener = Listen();
        var commands = new List<string>();
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(observeCommand: commands.Add);
        await using (var login = await fixture.Source.OpenConnectionAsync())
        {
            Assert.IsTrue(await fixture.Store.ConfigureReceiptPlansAsync(login));
        }

        string small = await CompleteOriginalAsync(fixture, commands, "Seed");
        MessageProcessingAttempt original = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
        MessageDispositionResult scheduled;
        await using (ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging"))
        {
            scheduled = await fixture.Store.SecureDispositionAsync(owner.Context,
                new(original, MessageProcessingDisposition.RetryScheduled, PostgresMessageFixture.Handoff(original), "messaging.test_failure"));
            Assert.AreEqual(MessageDispositionResultKind.Secured, scheduled.Disposition);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        }

        MessageProcessingAttempt retry = original with
        {
            DeliveryOrdinal = 2,
            Purpose = MessageRecordPurpose.Retry,
            HandoffRecordId = scheduled.HandoffRecordId
        };
        await fixture.SqlAsync($"""
            CREATE FUNCTION {fixture.Table("suppress_retry")}() RETURNS trigger LANGUAGE plpgsql
            AS $$ BEGIN RETURN NULL; END $$;
            CREATE TRIGGER suppress_retry BEFORE UPDATE OF state ON {fixture.Table("processing")}
            FOR EACH ROW WHEN (OLD.state=2 AND NEW.state=0) EXECUTE FUNCTION {fixture.Table("suppress_retry")}();
            """);
        await using (ILocalTransaction suppressed = await fixture.Factory.BeginAsync("Messaging"))
        {
            commands.Clear();
            MessageProcessingClaim failed = await fixture.Store.ClaimProcessingAsync(suppressed.Context, retry);
            Assert.AreEqual(MessageClaimDisposition.Corrupt, failed.Disposition);
            Assert.AreEqual(scheduled.Record, failed.Record);
            Assert.HasCount(4, commands, "Contract, locked receipt, handoff and suppressed update only.");
            Assert.AreEqual(scheduled.Record, await fixture.Store.ReadProcessingAsync(suppressed.Context, retry.Key));
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await suppressed.RollbackAsync()).Outcome);
        }

        await fixture.SqlAsync($"DROP TRIGGER suppress_retry ON {fixture.Table("processing")}");
        Assert.AreEqual(small, await CompleteRetryAsync(fixture, commands, retry, commit: false));
        await GrowToAsync(fixture, SplitBytes);
        string grown = await CompleteOriginalAsync(fixture, commands, "Grown");
        Assert.AreNotEqual(small, grown);
        Assert.AreEqual(grown, await CompleteRetryAsync(fixture, commands, retry, commit: true));

        await using ILocalTransaction observer = await fixture.Factory.BeginAsync("Messaging");
        MessageProcessingClaim duplicate = await fixture.Store.ClaimProcessingAsync(observer.Context, retry);
        Assert.AreEqual(MessageClaimDisposition.HandledDuplicate, duplicate.Disposition);
        Assert.AreEqual(scheduled.HandoffRecordId, duplicate.Record!.HandoffRecordId);
        Assert.AreEqual(2, duplicate.Record.DeliveryOrdinal);
        Assert.AreEqual(scheduled.Record!.Version + 2, duplicate.Record.Version);
        Assert.AreEqual(TransactionOutcome.Committed, (await observer.CommitAsync()).Outcome);
    }

    private static async Task<string> CompleteRetryAsync(PostgresMessageFixture fixture, List<string> commands,
        MessageProcessingAttempt retry, bool commit)
    {
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        commands.Clear();
        MessageProcessingClaim claim = await fixture.Store.ClaimProcessingAsync(owner.Context, retry);
        Assert.AreEqual(MessageClaimDisposition.Acquired, claim.Disposition);
        Assert.HasCount(5, commands, "Contract, locked receipt, handoff, update and reread only.");
        var completion = new MessageProcessingCompletion(retry.Key, claim.Record!.Version, retry.DeliveryOrdinal);
        string text = await CompletionTextAsync(fixture, commands, owner.Context, completion);
        if (commit)
        {
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        }
        else
        {
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);
        }

        return text;
    }

    private static async Task<string> CompleteOriginalAsync(PostgresMessageFixture fixture, List<string> commands, string subscription)
    {
        MessageProcessingAttempt attempt = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message(), subscription);
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessageProcessingCompletion completion = await ClaimOriginalAsync(fixture, commands, owner.Context, attempt);
        string text = await CompletionTextAsync(fixture, commands, owner.Context, completion);
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        return text;
    }

    private static async Task<MessageProcessingCompletion> ClaimOriginalAsync(PostgresMessageFixture fixture, List<string> commands,
        ILocalTransactionContext context, MessageProcessingAttempt attempt)
    {
        commands.Clear();
        MessageProcessingClaim claim = await fixture.Store.ClaimProcessingAsync(context, attempt);
        Assert.AreEqual(MessageClaimDisposition.Acquired, claim.Disposition);
        Assert.HasCount(1, commands);
        return new(attempt.Key, claim.Record!.Version, attempt.DeliveryOrdinal);
    }

    private static async Task<string> CompletionTextAsync(PostgresMessageFixture fixture, List<string> commands,
        ILocalTransactionContext context, MessageProcessingCompletion completion, bool expected = true)
    {
        commands.Clear();
        Assert.AreEqual(expected, await fixture.Store.CompleteProcessingAsync(context, completion));
        Assert.HasCount(1, commands);
        return commands.Single();
    }

    /// <summary>Stop immediately after allocating the target page so the next claim still fits that page.</summary>
    private static async Task GrowToAsync(PostgresMessageFixture fixture, long bytes)
    {
        string table = fixture.Table("processing");
        await fixture.SqlAsync($"""
            DO $growth$
            BEGIN
                FOR n IN 1..1024 LOOP
                    EXIT WHEN pg_relation_size('{table}'::regclass) >= {bytes};
                    INSERT INTO {table}
                        (record_id,application,environment,subscription,message_id,digest,envelope,provenance,ordinal,state,version)
                    SELECT gen_random_uuid(),application,environment,'History-'||n,message_id,digest,envelope,provenance,ordinal,state,version
                    FROM {table} WHERE subscription='Seed';
                END LOOP;
            END $growth$;
            """);
        Assert.AreEqual(bytes, await HeapBytesAsync(fixture));
    }

    private static async Task<long> HeapBytesAsync(PostgresMessageFixture fixture)
    {
        await using var observation = fixture.Source.CreateCommand($"SELECT pg_relation_size('{fixture.Table("processing")}'::regclass)");
        return (long)(await observation.ExecuteScalarAsync())!;
    }

    private static ActivityListener Listen()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Npgsql",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }
}
