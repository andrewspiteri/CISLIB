using CIS.Operations;
using CIS.Operations.PostgreSql;
using CIS.Security;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Operations;

public sealed partial class PostgresAtomicOperationTests
{
    [TestMethod]
    [DataRow("expired")]
    [DataRow("version")]
    [DataRow("malformed")]
    public async Task RetainedExactKeyKeepsPrecedenceWithoutNewEffects(string condition)
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, _) =>
        {
            await using var scope = client.CreateScope();
            var service = scope.ServiceProvider.GetRequiredKeyedService<
                PostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>>("Debit");
            var admission = await service.PrepareAsync(PostgresOperationFixture.Request(key: "retained"),
                input => new(new(0, input.Amount), OperationDecision<DebitReceipt>.Succeed(new(Guid.NewGuid(), input.Amount)),
                    Outgoing: new(input.Amount)));
            Assert.IsNotNull(admission.Prepared);
            await using var proposal = admission.Prepared;
            await using var owner = await client.Factory.BeginAsync("Ledger");
            var applied = await proposal.ApplyAsync(owner.Context);
            Assert.AreEqual(OperationExecutionDisposition.Prepared, applied.Execution.Disposition);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);

            if (condition == "expired")
            {
                Assert.AreEqual(TimeSpan.FromTicks(10), applied.Times!.ResultExpiresAtUtc - applied.Times.RecordedAtUtc);
            }
            else
            {
                await admin.ExecuteAsync(condition == "version"
                    ? $"UPDATE {admin.JournalTable} SET result_version=2"
                    : $"UPDATE {admin.JournalTable} SET result_payload=decode('00','hex')");
            }

            var lookup = await scope.ServiceProvider.GetRequiredService<IDurableOperationService>()
                .GetResultAsync<DebitReceipt>(new("Debit", "alpha", "retained"));
            Assert.AreEqual(condition == "expired" ? OperationLookupDisposition.ResultExpired : OperationLookupDisposition.Incompatible,
                lookup.Disposition);
            await using var lookups = new LookupMeasurements(scope.ServiceProvider);
            foreach (int amount in new[] { 10, 11 })
            {
                var classified = await service.ClassifyOriginalAsync(PostgresOperationFixture.Request(amount, "retained"));
                var disposition = amount != 10 ? PostgreSqlOriginalDisposition.KeyConflict
                    : condition == "expired" ? PostgreSqlOriginalDisposition.ResultExpired : PostgreSqlOriginalDisposition.Incompatible;
                Assert.AreEqual(disposition, classified.Disposition);
                lookups.Expect(disposition == PostgreSqlOriginalDisposition.ResultExpired ? "result_expired" : "incompatible");
                Assert.IsNull(classified.Decision);
                Assert.IsNull(classified.Reference);

                await using var retry = await PrepareAsync(scope, "retained", expected: 1, amount: amount);
                await using var replay = await client.Factory.BeginAsync("Ledger");
                var again = await retry.ApplyAsync(replay.Context);
                var expected = amount != 10 ? OperationExecutionDisposition.KeyConflict
                    : condition == "expired" ? OperationExecutionDisposition.ResultExpired : OperationExecutionDisposition.Incompatible;
                Assert.AreEqual(expected, again.Execution.Disposition);
                Assert.IsNull(again.Receipt);
                await replay.RollbackAsync();
            }
            await CountsAsync(admin, 1, 0, 1, 1);
        }, retention: condition == "expired" ? new(TimeSpan.FromTicks(1)) : null);
    }

    [TestMethod]
    public async Task ClassificationDoesNotDiscloseOnRevocationOrAssumeAbsenceOnReadFailure()
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, _) =>
        {
            await using var scope = client.CreateScope();
            var provider = scope.ServiceProvider;
            var service = provider.GetRequiredKeyedService<PostgreSqlAtomicOperation<DebitInput, CounterUpdate, DebitReceipt, int>>("Debit");
            var request = PostgresOperationFixture.Request(key: "protected");
            await using var intent = await PrepareAsync(scope, "protected");
            await using var owner = await client.Factory.BeginAsync("Ledger");
            var original = await intent.ApplyAsync(owner.Context);
            Assert.AreEqual(OperationExecutionDisposition.Prepared, original.Execution.Disposition);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);

            var boundary = client.CommitBoundary!;
            boundary.ExecuteReaderOverride = (command, behavior, token) =>
            {
                command.CommandText = "DO $$ BEGIN RAISE EXCEPTION 'read unavailable' USING ERRCODE='40001'; END $$";
                return command.ExecuteReaderAsync(behavior, token);
            };
            var unavailable = await service.ClassifyOriginalAsync(request);
            Assert.AreEqual(PostgreSqlOriginalDisposition.Unavailable, unavailable.Disposition);
            Assert.IsNull(unavailable.Decision);
            Assert.IsNotNull(unavailable.ReadScopeCompletion);

            boundary.ExecuteReaderOverride = async (command, behavior, token) =>
            {
                var reader = await command.ExecuteReaderAsync(behavior, token);
                client.Authorizer.Allowed = false;
                return reader;
            };
            var denied = await service.ClassifyOriginalAsync(request);
            Assert.AreEqual(PostgreSqlOriginalDisposition.Denied, denied.Disposition);
            Assert.IsNotNull(denied.ReadScopeCompletion);
            Assert.IsNull(denied.Reference);
            Assert.IsNull(denied.Decision);
            client.Authorizer.Allowed = true;

            using var cancellation = new CancellationTokenSource();
            boundary.ExecuteReaderOverride = async (command, behavior, token) =>
            {
                var reader = await command.ExecuteReaderAsync(behavior, token);
                cancellation.Cancel();
                return reader;
            };
            await Assert.ThrowsAsync<OperationCanceledException>(() => service.ClassifyOriginalAsync(request, cancellation.Token));

            boundary.ExecuteReaderOverride = null;
            using var cancelOnDecode = new CancellationTokenSource();
            client.Codec.OnDecode = cancelOnDecode.Cancel;
            await Assert.ThrowsAsync<OperationCanceledException>(() => service.ClassifyOriginalAsync(request, cancelOnDecode.Token));

            var caller = (OperationFixtureCaller)provider.GetRequiredService<ICallerContextAccessor>();
            client.Codec.OnDecode = () => caller.Current = new OperationFixtureCaller(true).Current;
            var changed = await service.ClassifyOriginalAsync(request);
            Assert.AreEqual(PostgreSqlOriginalDisposition.Denied, changed.Disposition);
            Assert.IsNull(changed.Decision);
            client.Codec.OnDecode = null;

            var replay = await service.ClassifyOriginalAsync(request);
            Assert.AreEqual(PostgreSqlOriginalDisposition.Replayed, replay.Disposition);
            Assert.AreEqual(original.Execution.Decision!.Value, replay.Decision!.Value);
            Assert.AreEqual(1, boundary.CommitInvocations);
            await CountsAsync(admin, 1, 1, 1, 1);
        }, boundary: true, phased: true);
    }

    [TestMethod]
    public async Task CancellationWhileWaitingForTheClaimSettlesBeforeReleasingAdmission()
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, _) =>
        {
            await using var scope = client.CreateScope();
            await using var first = await PrepareAsync(scope, "blocked");
            await using var next = await PrepareAsync(scope, "blocked");
            await using var observer = await admin.Source.OpenConnectionAsync();
            await using var holder = await client.Factory.BeginAsync("Ledger");
            await using var waiter = await client.Factory.BeginAsync("Ledger");
            int blocking = await PostgresOperationFixture.PidAsync(holder.Context);
            int waiting = await PostgresOperationFixture.PidAsync(waiter.Context);
            Assert.AreEqual(OperationExecutionDisposition.Prepared, (await first.ApplyAsync(holder.Context)).Execution.Disposition);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var write = next.ApplyAsync(waiter.Context, timeout.Token);
            var disposal = next.DisposeAsync().AsTask();
            try
            {
                await PostgresOperationFixture.ConfirmBlockedAsync(observer, waiting, blocking);
                Assert.IsFalse(disposal.IsCompleted);
                await timeout.CancelAsync();
                await Assert.ThrowsAsync<OperationCanceledException>(() => write);
                await disposal;
                Assert.IsTrue(waiter.Context.IsRollbackOnly);
                Assert.AreEqual(TransactionOutcome.NotCommitted, (await waiter.CommitAsync()).Outcome);
            }
            finally
            {
                await holder.RollbackAsync();
                await disposal;
            }
            await CountsAsync(admin, 0, 0, 0, 0);
        });
    }

    [TestMethod]
    [TestCategory("PerformanceObservation")]
    public async Task DiagnosticWriteCountsStayBoundedWithUnrelatedHistory()
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, _) =>
        {
            await using var scope = client.CreateScope();
            for (int i = 0; i <= 100; i++)
            {
                await using var seed = await PrepareAsync(scope, $"other-{i:D4}", expected: i, requested: "beta");
                await using var writer = await client.Factory.BeginAsync("Ledger");
                Assert.AreEqual(OperationExecutionDisposition.Prepared, (await seed.ApplyAsync(writer.Context)).Execution.Disposition);
                Assert.AreEqual(TransactionOutcome.Committed, (await writer.CommitAsync()).Outcome);

                if (i is 0 or 100)
                {
                    await using var target = await PrepareAsync(scope, "probe");
                    await using var owner = await client.Factory.BeginAsync("Ledger");
                    // Pooled backends can have unflushed counts. Sample the delta on the same connection in this transaction.
                    var before = await ReadTableCountersAsync(owner.Context, admin.Schema);
                    Assert.AreEqual(OperationExecutionDisposition.Prepared, (await target.ApplyAsync(owner.Context)).Execution.Disposition);
                    var after = await ReadTableCountersAsync(owner.Context, admin.Schema);
                    foreach (var (table, counters) in after)
                    {
                        var delta = counters.Zip(before[table], (end, start) => end - start).ToArray();
                        if (delta.Any(value => value != 0))
                        {
                            Console.WriteLine($"history={i + 1} {table} " + string.Join(" ", delta));
                        }
                    }

                    Assert.AreEqual(4L, after.Values.Sum(row => row[0]) - before.Values.Sum(row => row[0]));
                    Assert.AreEqual(3L, after.Values.Sum(row => row[1]) - before.Values.Sum(row => row[1]));
                    Assert.AreEqual(before.Values.Sum(row => row[2]), after.Values.Sum(row => row[2]));
                    await owner.RollbackAsync();
                }
            }

            await CountsAsync(admin, 101, 101, 101, 101);
        });
    }

    // These two diagnostic statements are outside the timed owner and dispatch sample.
    private static async Task<Dictionary<string, long[]>> ReadTableCountersAsync(ILocalTransactionContext context, string schema)
    {
        var values = new Dictionary<string, long[]>(StringComparer.Ordinal);
        await context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                SELECT CASE WHEN schemaname='{schema}' THEN 'operations.' ELSE 'messaging.' END || relname,
                    n_tup_ins, n_tup_upd, n_tup_del, seq_tup_read, idx_tup_fetch, n_tup_hot_upd
                FROM pg_catalog.pg_stat_xact_user_tables WHERE schemaname IN ('{schema}', '{schema}_m')
                ORDER BY 1
                """;
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                values.Add(reader.GetString(0), Enumerable.Range(1, 6).Select(reader.GetInt64).ToArray());
            }
        });
        return values;
    }
}
