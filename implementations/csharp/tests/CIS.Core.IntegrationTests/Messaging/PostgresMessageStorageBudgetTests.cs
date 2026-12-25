using System.Data.Common;
using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Messaging;

[TestClass]
[DoNotParallelize]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
public sealed class PostgresMessageStorageBudgetTests
{
    [TestMethod]
    [DataRow(null, null)]
    [DataRow(4096, 4096)]
    [DataRow(null, 4096)]
    [DataRow(4096, null)]
    [DataRow(4096, 8192)]
    public async Task ExistingOwnerValidatesExactModeWithoutAttemptingAnotherInsert(int? persisted, int? configured)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(capacity: persisted);
        await fixture.SqlAsync($"""
            CREATE FUNCTION "{fixture.Schema}".reject_budget_insert() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'A deployed budget owner must not cause another INSERT';
            END;
            $$;
            CREATE TRIGGER reject_budget_insert BEFORE INSERT ON {fixture.Table("storage_budget")}
                FOR EACH STATEMENT EXECUTE FUNCTION "{fixture.Schema}".reject_budget_insert();
            """);
        PostgreSqlMessagingStore store = Store(fixture, configured);
        MessageOutgoingRecord record = PostgresMessageFixture.Outgoing(PostgresMessageFixture.Message());

        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        if (persisted == configured)
        {
            MessageStageReceipt receipt = await store.StageAsync(owner.Context, record);
            Assert.AreEqual(record.Message.Envelope.MessageId, receipt.MessageId);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        }
        else
        {
            await AssertModeMismatchAsync(store.StageAsync(owner.Context, record), owner);
        }

        Assert.AreEqual(1L, await fixture.CountAsync("storage_budget"));
        Assert.AreEqual(persisted == configured ? 1L : 0L, await fixture.CountAsync("outbox"));
    }

    [TestMethod]
    [DataRow(null, null, true)]
    [DataRow(4096, 4096, true)]
    [DataRow(null, 4096, true)]
    [DataRow(4096, null, true)]
    [DataRow(4096, null, false)]
    public async Task ConcurrentFirstUseValidatesTheCommittedWinnerOrEstablishesAfterRollback(
        int? firstMode, int? secondMode, bool firstCommits)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync();
        PostgreSqlMessagingStore firstStore = Store(fixture, firstMode);
        PostgreSqlMessagingStore secondStore = Store(fixture, secondMode);
        MessageOutgoingRecord firstRecord = PostgresMessageFixture.Outgoing(PostgresMessageFixture.Message()) with
        {
            Environment = "new-environment"
        };
        MessageOutgoingRecord secondRecord = PostgresMessageFixture.Outgoing(PostgresMessageFixture.Message()) with
        {
            Environment = firstRecord.Environment
        };
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using ILocalTransaction second = await fixture.Factory.BeginAsync("Messaging", limit.Token);
        await using ILocalTransaction first = await fixture.Factory.BeginAsync("Messaging", limit.Token);
        await firstStore.StageAsync(first.Context, firstRecord, limit.Token);
        Assert.AreEqual(1L, await fixture.CountAsync("storage_budget"), "The first use remains private until its owner commits.");
        Assert.AreEqual(0L, await fixture.CountAsync("outbox"));

        int secondBackend = await fixture.BackendAsync(second.Context);
        Task<MessageStageReceipt> waiting = secondStore.StageAsync(second.Context, secondRecord, limit.Token);
        await fixture.WaitForLockAsync(secondBackend);
        Assert.IsFalse(waiting.IsCompleted);

        TransactionCompletion completion = firstCommits ? await first.CommitAsync() : await first.RollbackAsync();
        Assert.AreEqual(firstCommits ? TransactionOutcome.Committed : TransactionOutcome.NotCommitted, completion.Outcome);
        bool secondCommits = !firstCommits || firstMode == secondMode;
        if (secondCommits)
        {
            Assert.AreEqual(secondRecord.Message.Envelope.MessageId, (await waiting).MessageId);
            Assert.AreEqual(TransactionOutcome.Committed, (await second.CommitAsync()).Outcome);
        }
        else
        {
            await AssertModeMismatchAsync(waiting, second);
        }

        long expectedOutbox = (firstCommits ? 1L : 0L) + (secondCommits ? 1L : 0L);
        Assert.AreEqual(2L, await fixture.CountAsync("storage_budget"), "The new environment owns its separate persisted mode.");
        Assert.AreEqual(expectedOutbox, await fixture.CountAsync("outbox"));
    }

    [TestMethod]
    public async Task UnlimitedModeRejectsAMissingBudgetWhenTheInsertIsSuppressed()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync();
        await SuppressBudgetInsertAsync(fixture);
        MessageOutgoingRecord record = PostgresMessageFixture.Outgoing(PostgresMessageFixture.Message()) with
        {
            Application = "other-application"
        };

        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        await AssertModeMismatchAsync(fixture.Store.StageAsync(owner.Context, record), owner);
        Assert.AreEqual(1L, await fixture.CountAsync("storage_budget"));
        Assert.AreEqual(0L, await fixture.CountAsync("outbox"));
    }

    [TestMethod]
    [DataRow(1, false)]
    [DataRow(2, false)]
    [DataRow(3, true)]
    public async Task BudgetQueriesUseExpectedRoundTripsWithoutPostingToTheCallerContext(int delayedQuery, bool suppressInsert)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync();
        if (suppressInsert)
        {
            await SuppressBudgetInsertAsync(fixture);
        }

        MessageOutgoingRecord record = PostgresMessageFixture.Outgoing(PostgresMessageFixture.Message());
        if (delayedQuery > 1)
        {
            record = record with
            {
                Environment = "new-environment"
            };
        }

        string budgetTable = fixture.Table("storage_budget");
        var releaseQuery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callerContext = new ObservedCallerContext();
        int budgetQueries = 0;
        // Steady state is one guarded reader. First use adds the insert and a new statement snapshot.
        fixture.Boundary.ExecuteReaderOverride = (command, behavior, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (command.CommandText.Contains(budgetTable, StringComparison.Ordinal)
                && Interlocked.Increment(ref budgetQueries) == delayedQuery)
            {
                return ReadAfterReleaseAsync(command, behavior, releaseQuery.Task, cancellationToken);
            }

            return Task.FromResult(command.ExecuteReader(behavior));
        };
        fixture.Boundary.ExecuteScalarOverride = (command, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (command.CommandText.Contains(budgetTable, StringComparison.Ordinal)
                && Interlocked.Increment(ref budgetQueries) == delayedQuery)
            {
                return ExecuteAfterReleaseAsync(command, releaseQuery.Task, cancellationToken);
            }

            return Task.FromResult(command.ExecuteScalar());
        };

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging", limit.Token);
        Task<MessageStageReceipt> staging;
        SynchronizationContext? previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(callerContext);
            staging = fixture.Store.StageAsync(owner.Context, record, limit.Token);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        try
        {
            Assert.AreEqual(delayedQuery, Volatile.Read(ref budgetQueries));
            Assert.IsFalse(staging.IsCompleted);
        }
        finally
        {
            releaseQuery.TrySetResult();
        }

        if (suppressInsert)
        {
            await AssertModeMismatchAsync(staging, owner);
        }
        else
        {
            Assert.AreEqual(record.Message.Envelope.MessageId, (await staging).MessageId);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        }

        Assert.AreEqual(0, callerContext.Posts);
        Assert.AreEqual(delayedQuery == 1 ? 1 : 3, Volatile.Read(ref budgetQueries));
    }

    private static Task SuppressBudgetInsertAsync(PostgresMessageFixture fixture) => fixture.SqlAsync($"""
        CREATE FUNCTION "{fixture.Schema}".suppress_budget_insert() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RETURN NULL;
        END;
        $$;
        CREATE TRIGGER suppress_budget_insert BEFORE INSERT ON {fixture.Table("storage_budget")}
            FOR EACH ROW EXECUTE FUNCTION "{fixture.Schema}".suppress_budget_insert();
        """);

    private static async Task<DbDataReader> ReadAfterReleaseAsync(DbCommand command, System.Data.CommandBehavior behavior,
        Task release, CancellationToken token)
    {
        await release.WaitAsync(token).ConfigureAwait(false);
        return await command.ExecuteReaderAsync(behavior, token).ConfigureAwait(false);
    }

    private static async Task<object?> ExecuteAfterReleaseAsync(DbCommand command, Task release, CancellationToken token)
    {
        await release.WaitAsync(token).ConfigureAwait(false);
        return await command.ExecuteScalarAsync(token).ConfigureAwait(false);
    }

    private static PostgreSqlMessagingStore Store(PostgresMessageFixture fixture, long? capacity) => new(new()
    {
        Schema = fixture.Schema,
        Retention = fixture.Policy,
        MaximumRetainedEnvelopeBytes = capacity
    });

    private static async Task AssertModeMismatchAsync(Task<MessageStageReceipt> attempt, ILocalTransaction owner)
    {
        InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => attempt);
        StringAssert.Contains(error.Message, "immutable deployed mode");
        Assert.IsTrue(owner.Context.IsRollbackOnly);
        Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.CommitAsync()).Outcome);
    }

    private sealed class ObservedCallerContext : SynchronizationContext
    {
        private int posts;

        internal int Posts => Volatile.Read(ref posts);

        public override void Post(SendOrPostCallback callback, object? state)
        {
            Interlocked.Increment(ref posts);
            base.Post(callback, state);
        }
    }
}
