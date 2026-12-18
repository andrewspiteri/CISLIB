using System.Data;
using System.Data.Common;
using CIS.Messaging;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Messaging;

[TestClass]
[DoNotParallelize]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
public sealed class PostgresMessageClaimContinuationTests
{
    [TestMethod]
    [DataRow("budget")]
    [DataRow("insert")]
    [DataRow("initialized")]
    [DataRow("conflict")]
    [DataRow("completion")]
    public async Task InboxParticipationDoesNotCaptureTheCallerContext(string phase)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync();
        MessageProcessingAttempt attempt = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
        if (phase is "budget" or "initialized")
        {
            await fixture.SqlAsync($"DELETE FROM {fixture.Table("storage_budget")}");
        }
        if (phase == "conflict")
        {
            await using ILocalTransaction original = await fixture.Factory.BeginAsync("Messaging");
            MessageProcessingClaim originalClaim = await fixture.Store.ClaimProcessingAsync(original.Context, attempt);
            Assert.AreEqual(MessageClaimDisposition.Acquired, originalClaim.Disposition);
            Assert.IsTrue(await fixture.Store.CompleteProcessingAsync(original.Context, new(attempt.Key, originalClaim.Record!.Version, 1)));
            Assert.AreEqual(TransactionOutcome.Committed, (await original.CommitAsync()).Outcome);
        }

        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        long version = 0;
        if (phase == "completion")
        {
            MessageProcessingClaim claim = await fixture.Store.ClaimProcessingAsync(owner.Context, attempt);
            Assert.AreEqual(MessageClaimDisposition.Acquired, claim.Disposition);
            version = claim.Record!.Version;
        }

        string table = fixture.Table("processing");
        int inserts = 0;
        var entered = new TaskCompletionSource<SynchronizationContext?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Boundary.ExecuteScalarOverride = (command, token) =>
            phase == "budget" && command.CommandText.StartsWith("SELECT maximum_bytes", StringComparison.Ordinal)
                ? DelayScalarAsync(command, token)
                : Task.FromResult(command.ExecuteScalar());
        fixture.Boundary.ExecuteReaderOverride = (command, behavior, token) =>
            IsDelayedReader(command.CommandText)
                ? DelayReaderAsync(command, behavior, token)
                : Task.FromResult(command.ExecuteReader(behavior));
        var caller = new TrackingCallerContext();
        SynchronizationContext? previous = SynchronizationContext.Current;
        Task pending;
        try
        {
            SynchronizationContext.SetSynchronizationContext(caller);
            pending = phase == "completion"
                ? fixture.Store.CompleteProcessingAsync(owner.Context, new(attempt.Key, version, 1))
                : fixture.Store.ClaimProcessingAsync(owner.Context, attempt);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
        try
        {
            Assert.AreSame(caller, await entered.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.IsFalse(pending.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
        }
        await pending.WaitAsync(TimeSpan.FromSeconds(10));
        if (pending is Task<MessageProcessingClaim> claimResult)
        {
            Assert.AreEqual(phase == "conflict" ? MessageClaimDisposition.HandledDuplicate : MessageClaimDisposition.Acquired,
                (await claimResult).Disposition);
        }
        else
        {
            Assert.IsTrue(await (Task<bool>)pending);
        }
        Assert.AreEqual(0, caller.PostCount);

        bool IsDelayedReader(string sql) => phase switch
        {
            "insert" => sql.Contains($"INSERT INTO {table}", StringComparison.Ordinal),
            "initialized" => sql.Contains($"INSERT INTO {table}", StringComparison.Ordinal) && ++inserts == 2,
            "conflict" => sql.Contains(table, StringComparison.Ordinal) && sql.EndsWith("FOR UPDATE", StringComparison.Ordinal),
            "completion" => sql.Contains($"UPDATE {table}", StringComparison.Ordinal),
            _ => false
        };

        async Task<object?> DelayScalarAsync(DbCommand command, CancellationToken token)
        {
            entered.TrySetResult(SynchronizationContext.Current);
            await release.Task.WaitAsync(token).ConfigureAwait(false);
            return await command.ExecuteScalarAsync(token).ConfigureAwait(false);
        }

        async Task<DbDataReader> DelayReaderAsync(DbCommand command, CommandBehavior behavior, CancellationToken token)
        {
            entered.TrySetResult(SynchronizationContext.Current);
            await release.Task.WaitAsync(token).ConfigureAwait(false);
            return await command.ExecuteReaderAsync(behavior, token).ConfigureAwait(false);
        }
    }

    private sealed class TrackingCallerContext : SynchronizationContext
    {
        private int posts;
        public int PostCount => Volatile.Read(ref posts);

        public override void Post(SendOrPostCallback callback, object? state)
        {
            Interlocked.Increment(ref posts);
            ThreadPool.UnsafeQueueUserWorkItem(_ => callback(state), null);
        }
    }
}
