using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Tests.IntegrationTests.Infrastructure.Containers;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using CIS.Transactions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Messaging;

/// <summary>Measure committed receipt, handler and reply work on identical stock and candidate binaries.</summary>
/// <remarks>
/// Run TestCategory=ReceiptCommitCost with the service settings on each revision. Each case emits one
/// CIS_RECEIPT_COMMIT observation. Success proves reconciliation. Check the plans and paired costs separately.
/// This isolated receiver study has no broker or financial workload.
/// </remarks>
[TestClass]
[DoNotParallelize]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
[TestCategory("PerformanceObservation")]
[TestCategory("ReceiptCommitCost")]
public sealed partial class ReceiptCommitCostTests
{
    private const string Writer = "receipt_receiver";
    private const int Population = 2200;

    public TestContext TestContext { get; set; } = null!;

    /// <summary>Grow a tiny store under a prepared connector, then run ordinary, retry and request traffic on a fresh one.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReconcileCommittedReceiptsAndObserveCost(bool expirySchema)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        CancellationToken token = limit.Token;
        await using OwnedPostgresService database = await OwnedPostgresService.CreateDedicatedAsync(statistics: true);
        var retention = new MessageRetentionPolicy(publishedPayloadRetention: TimeSpan.FromHours(1),
            inboxProtectionRetention: TimeSpan.FromHours(2), supportedRedriveHorizon: TimeSpan.FromHours(1),
            maximumDeliveryAge: TimeSpan.FromHours(1));
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(retention,
            deliveryExpirySchema: expirySchema, database: database);
        string schema = fixture.Schema;
        await fixture.SqlAsync($"""
            CREATE EXTENSION IF NOT EXISTS pg_stat_statements;
            CREATE ROLE {Writer} NOLOGIN;
            REVOKE ALL ON SCHEMA {schema} FROM PUBLIC;
            GRANT USAGE ON SCHEMA {schema} TO {Writer};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA {schema} TO {Writer};
            GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA {schema} TO {Writer};
            REVOKE EXECUTE ON ALL FUNCTIONS IN SCHEMA {schema} FROM PUBLIC;
            GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA {schema} TO {Writer};
            ANALYZE {schema}.processing, {schema}.outbox
            """);

        await using (var preflight = await fixture.Source.OpenConnectionAsync(token))
        {
            await ReceiptPlanSelection.ConfigureAsync(fixture.Store, preflight, Writer, token);
        }

        var orders = new List<Delivery>();
        var windows = new List<object>();
        await using var clock = fixture.Source.CreateCommand("SELECT clock_timestamp()");
        DateTime started = (DateTime)(await clock.ExecuteScalarAsync(token))!;
        await using var old = new Session(fixture, token);
        await MeasureAsync(old, "tiny", Originals(16));
        int synthetic = Population - orders.Count;
        await fixture.SqlAsync($"""
            INSERT INTO {schema}.processing
                (record_id,application,environment,subscription,message_id,digest,envelope,provenance,ordinal,state,version)
            SELECT gen_random_uuid(),application,environment,'History-'||n,message_id,digest,envelope,provenance,ordinal,state,version
            FROM (SELECT * FROM {schema}.processing ORDER BY message_id LIMIT 1) AS seed
            CROSS JOIN generate_series(1,{synthetic}) AS history(n)
            """);
        await MeasureAsync(old, "reused", Originals(64));

        // Matching normal statistics before the new connector prepares. No refresh during a window.
        await fixture.SqlAsync($"ANALYZE {schema}.processing, {schema}.outbox");
        await using var fresh = new Session(fixture, token);
        await MeasureAsync(fresh, "indexed", Originals(96));
        Assert.AreNotEqual(old.Backend, fresh.Backend);
        await MeasureAsync(fresh, "retry", await fresh.ScheduleAsync(32));
        await MeasureAsync(fresh, "reply", Enumerable.Range(0, 32).Select(_ => Request()).ToArray());
        await MeasureAsync(fresh, "indexed-repeat", Originals(96));
        await ReconcileAsync(fixture, orders, synthetic, started, token);

        await using var binary = File.OpenRead(typeof(PostgreSqlMessagingStore).Assembly.Location);
        TestContext.WriteLine("CIS_RECEIPT_COMMIT {0}", JsonSerializer.Serialize(new
        {
            core = Convert.ToHexStringLower(await SHA256.HashDataAsync(binary, token)),
            server = database.ServerVersion,
            expirySchema,
            synthetic,
            committed = orders.Count,
            retrySetupCommits = orders.Count(o => o.Attempt.HandoffRecordId.HasValue),
            replies = orders.Count(o => o.Reply is not null),
            maxAutoPrepare = 128,
            minUsages = 2,
            windows
        }));

        async Task MeasureAsync(Session session, string phase, Delivery[] batch)
        {
            var before = await HeapAsync(fixture, token);
            await fixture.SqlAsync("SELECT pg_stat_statements_reset()");
            var times = new Timing[batch.Length];
            long server = await CpuMicrosAsync(database, token);
            using var process = Process.GetCurrentProcess();
            TimeSpan cpu = process.TotalProcessorTime;
            long allocated = GC.GetTotalAllocatedBytes();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < batch.Length; i++)
            {
                times[i] = await session.CommitAsync(batch[i]);
            }

            TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
            long allocatedBytes = GC.GetTotalAllocatedBytes() - allocated;
            process.Refresh();
            double processCpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            double containerCpuMs = (await CpuMicrosAsync(database, token) - server) / 1000d;
            JsonElement sql = await StatementsAsync(fixture, phase, batch.Length, token);
            object plan = await session.SamplePlanAsync();
            orders.AddRange(batch);
            windows.Add(new
            {
                phase,
                backend = session.Backend,
                before,
                count = batch.Length,
                elapsedMs = elapsed.TotalMilliseconds,
                processCpuMs,
                containerCpuMs,
                allocatedBytes,
                first = times[0],
                steady = Summarize(times[1..]),
                sql,
                plan
            });
        }
    }

    /// <summary>Use one resettable pool per physical session. Fail the trial if the backend changes.</summary>
    private sealed partial class Session : IAsyncDisposable
    {
        private readonly PostgresMessageFixture fixture;
        private readonly NpgsqlDataSource source;
        private readonly ServiceProvider services;
        private readonly ILocalTransactionFactory factory;
        private readonly CancellationToken token;

        internal Session(PostgresMessageFixture fixture, CancellationToken token)
        {
            this.fixture = fixture;
            this.token = token;
            var options = new NpgsqlConnectionStringBuilder(fixture.ConnectionString)
            {
                MaxPoolSize = 1,
                MaxAutoPrepare = 128,
                AutoPrepareMinUsages = 2
            };
            source = NpgsqlDataSource.Create(options.ConnectionString);
            var collection = new ServiceCollection();
            collection.AddCisAdoNetDatabase("Messaging", _ => source, new()
            {
                SupportedIsolationLevels = [TransactionIsolation.ReadCommitted]
            });
            services = collection.BuildServiceProvider();
            factory = services.GetRequiredService<ILocalTransactionFactory>();
        }

        internal int? Backend
        {
            get; private set;
        }

        public async ValueTask DisposeAsync()
        {
            await services.DisposeAsync();
            await source.DisposeAsync();
        }

        private Task EnterAsync(ILocalTransactionContext context, string diagnosticSetup = "")
            => context.UseAdoNetAsync(async (connection, transaction, ct) =>
            {
                int backend = ((NpgsqlConnection)connection).ProcessID;
                Backend ??= backend;
                Assert.AreEqual(Backend.Value, backend);
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = diagnosticSetup + $"SET LOCAL ROLE {Writer}";
                await command.ExecuteNonQueryAsync(ct);
            }, token);

        /// <summary>Include owner acquisition, local test role, same-owner business effect, commit and disposal in total time.</summary>
        internal async Task<Timing> CommitAsync(Delivery delivery)
        {
            long start = Stopwatch.GetTimestamp();
            long acquired;
            long ready;
            long claimed;
            long staged;
            long completed;
            long committed;
            await using (ILocalTransaction owner = await factory.BeginAsync("Messaging", token))
            {
                acquired = Stopwatch.GetTimestamp();
                await EnterAsync(owner.Context);
                ready = Stopwatch.GetTimestamp();
                MessageProcessingCompletion completion = await ClaimAsync(owner.Context, delivery);
                claimed = Stopwatch.GetTimestamp();
                await fixture.InsertBusinessAsync(owner.Context, delivery.Attempt.Key.MessageId);
                if (delivery.Reply is { } reply)
                {
                    await fixture.Store.StageAsync(owner.Context, reply, token);
                }

                staged = Stopwatch.GetTimestamp();
                Assert.IsTrue(await fixture.Store.CompleteProcessingAsync(owner.Context, completion, token));
                completed = Stopwatch.GetTimestamp();
                Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync(token)).Outcome);
                committed = Stopwatch.GetTimestamp();
            }

            return new(Ms(start, acquired), Ms(acquired, ready), Ms(ready, claimed), Ms(claimed, staged),
                Ms(staged, completed), Ms(ready, completed), Ms(completed, committed), Stopwatch.GetElapsedTime(start).TotalMilliseconds);

            static double Ms(long from, long to) => Stopwatch.GetElapsedTime(from, to).TotalMilliseconds;
        }

        private async Task<MessageProcessingCompletion> ClaimAsync(ILocalTransactionContext context, Delivery delivery)
        {
            MessageProcessingAttempt attempt = delivery.Attempt;
            MessageProcessingClaim claim = await fixture.Store.ClaimProcessingAsync(context, attempt, token);
            Assert.AreEqual(MessageClaimDisposition.Acquired, claim.Disposition);
            Assert.IsNotNull(claim.Record);
            Assert.AreEqual(attempt.HandoffRecordId.HasValue ? 3L : 1L, claim.Record.Version);
            return new(attempt.Key, claim.Record.Version, attempt.DeliveryOrdinal, attempt.Generation,
                delivery.Reply?.RecordId, attempt.OperationBinding);
        }
    }
}
