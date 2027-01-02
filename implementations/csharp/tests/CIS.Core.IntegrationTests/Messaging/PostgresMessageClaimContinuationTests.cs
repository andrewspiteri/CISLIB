using System.Data;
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
public sealed class PostgresMessageClaimContinuationTests
{
    /// <summary>Check startup admission, the configured command timeout and asynchronous return to a host caller.</summary>
    [TestMethod]
    public async Task ReceiptPlanCapabilityUsesTheStoreTimeoutWithoutCapturingTheCaller()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync();
        const int timeout = 7;
        var store = new PostgreSqlMessagingStore(new()
        {
            Schema = fixture.Schema,
            CommandTimeoutSeconds = timeout
        });
        var missing = await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => store.ConfigureReceiptPlansAsync(null!));
        Assert.AreEqual("connection", missing.ParamName);

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using DbConnection connection = await fixture.Boundary.OpenConnectionAsync(limit.Token);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var caller = new TrackingCallerContext();
        int calls = 0;
        fixture.Boundary.ExecuteScalarOverride = async (command, token) =>
        {
            calls++;
            Assert.AreSame(caller, SynchronizationContext.Current);
            Assert.AreEqual(timeout, command.CommandTimeout);
            Assert.AreEqual(limit.Token, token);
            await release.Task.WaitAsync(token).ConfigureAwait(false);
            return await command.ExecuteScalarAsync(token).ConfigureAwait(false);
        };

        SynchronizationContext? previous = SynchronizationContext.Current;
        Task<bool> pending;
        bool suspended;
        try
        {
            SynchronizationContext.SetSynchronizationContext(caller);
            pending = store.ConfigureReceiptPlansAsync(connection, limit.Token);
            suspended = !pending.IsCompleted;
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
            release.TrySetResult();
        }

        Assert.IsTrue(await pending);
        Assert.IsTrue(suspended);
        Assert.AreEqual(1, calls);
        Assert.AreEqual(0, caller.PostCount);
        Assert.AreEqual(ConnectionState.Open, connection.State);
    }

    [TestMethod]
    [DataRow("budget")]
    [DataRow("insert")]
    [DataRow("initialized")]
    [DataRow("conflict")]
    [DataRow("completion")]
    [DataRow("retry-update")]
    [DataRow("retry-read")]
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
        if (phase is "retry-update" or "retry-read")
        {
            await using ILocalTransaction original = await fixture.Factory.BeginAsync("Messaging");
            MessageDispositionResult scheduled = await fixture.Store.SecureDispositionAsync(original.Context,
                new(attempt, MessageProcessingDisposition.RetryScheduled, PostgresMessageFixture.Handoff(attempt), "messaging.test_failure"));
            Assert.AreEqual(MessageDispositionResultKind.Secured, scheduled.Disposition);
            Assert.AreEqual(TransactionOutcome.Committed, (await original.CommitAsync()).Outcome);

            attempt = attempt with
            {
                DeliveryOrdinal = 2,
                Purpose = MessageRecordPurpose.Retry,
                HandoffRecordId = scheduled.HandoffRecordId
            };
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
        {
            if (!IsDelayedReader(command.CommandText))
            {
                return Task.FromResult(command.ExecuteReader(behavior));
            }

            // Separate waiting for the UPDATE command from waiting for its first RETURNING row.
            if (phase == "retry-read")
            {
                return Task.FromResult<DbDataReader>(new DelayedRead(command.ExecuteReader(behavior), entered, release.Task));
            }

            return DelayReaderAsync(command, behavior, token);
        };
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
            "retry-update" or "retry-read" => sql.Contains($"UPDATE {table} SET state=0", StringComparison.Ordinal),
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

    /// <summary>Hold the first asynchronous read until the caller has actually suspended. Keep the provider's real row.</summary>
    private sealed class DelayedRead(DbDataReader reader, TaskCompletionSource<SynchronizationContext?> entered, Task release)
        : DbDataReader
    {
        public override async Task<bool> ReadAsync(CancellationToken cancellationToken)
        {
            entered.TrySetResult(SynchronizationContext.Current);
            await release.WaitAsync(cancellationToken).ConfigureAwait(false);
            return await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }

        public override object this[int ordinal] => reader[ordinal];
        public override object this[string name] => reader[name];
        public override int Depth => reader.Depth;
        public override int FieldCount => reader.FieldCount;
        public override bool HasRows => reader.HasRows;
        public override bool IsClosed => reader.IsClosed;
        public override int RecordsAffected => reader.RecordsAffected;
        public override bool NextResult() => reader.NextResult();
        public override bool Read() => reader.Read();
        public override void Close() => reader.Close();
        public override ValueTask DisposeAsync() => reader.DisposeAsync();
        public override System.Collections.IEnumerator GetEnumerator() => reader.GetEnumerator();
        public override string GetName(int ordinal) => reader.GetName(ordinal);
        public override int GetOrdinal(string name) => reader.GetOrdinal(name);
        public override object GetValue(int ordinal) => reader.GetValue(ordinal);
        public override int GetValues(object[] values) => reader.GetValues(values);
        public override bool IsDBNull(int ordinal) => reader.IsDBNull(ordinal);
        public override Type GetFieldType(int ordinal) => reader.GetFieldType(ordinal);
        public override string GetDataTypeName(int ordinal) => reader.GetDataTypeName(ordinal);
        public override bool GetBoolean(int ordinal) => reader.GetBoolean(ordinal);
        public override byte GetByte(int ordinal) => reader.GetByte(ordinal);
        public override char GetChar(int ordinal) => reader.GetChar(ordinal);
        public override DateTime GetDateTime(int ordinal) => reader.GetDateTime(ordinal);
        public override decimal GetDecimal(int ordinal) => reader.GetDecimal(ordinal);
        public override double GetDouble(int ordinal) => reader.GetDouble(ordinal);
        public override float GetFloat(int ordinal) => reader.GetFloat(ordinal);
        public override Guid GetGuid(int ordinal) => reader.GetGuid(ordinal);
        public override short GetInt16(int ordinal) => reader.GetInt16(ordinal);
        public override int GetInt32(int ordinal) => reader.GetInt32(ordinal);
        public override long GetInt64(int ordinal) => reader.GetInt64(ordinal);
        public override string GetString(int ordinal) => reader.GetString(ordinal);
        public override long GetBytes(int ordinal, long offset, byte[]? buffer, int start, int count) =>
            reader.GetBytes(ordinal, offset, buffer, start, count);
        public override long GetChars(int ordinal, long offset, char[]? buffer, int start, int count) =>
            reader.GetChars(ordinal, offset, buffer, start, count);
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
