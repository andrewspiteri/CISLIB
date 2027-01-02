using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Tests.IntegrationTests.Infrastructure.Containers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Messaging;

/// <summary>Observe real claim and completion work as a pooled connection outlives receipt table growth.</summary>
/// <remarks>
/// Run the same files on both revisions with service-tests.runsettings and TestCategory=ReceiptCompletionPlan.
/// Each case emits one CIS_RECEIPT_PLAN JSON line. Require a passing test and boundedAtScale=true
/// for a candidate. Collection also succeeds on the original revision so an adverse plan stays visible.
/// The diagnostic generic mode applies only to its private connections. Timings are PostgreSQL totals.
/// </remarks>
[TestClass]
[DoNotParallelize]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
[TestCategory("PerformanceObservation")]
public sealed partial class ReceiptCompletionPlanTests
{
    private const string Writer = "processing_writer";
    private const string ClaimMarker = "claimed.*, deployment.installed, deployment.matches";

    public TestContext TestContext { get; set; } = null!;

    /// <summary>Compare the initial physical connector to a new one without refreshing populated tables.</summary>
    /// <param name="tinyStatistics">Also sample one committed receipt before allowing the table to grow.</param>
    [TestMethod]
    [TestCategory("ReceiptCompletionPlan")]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ProfileNativeReceiptGrowthAsync(bool tinyStatistics)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Npgsql",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        await using OwnedPostgresService database = await OwnedPostgresService.CreateDedicatedAsync(statistics: true);
        var observations = new List<object>();
        bool bounded = true;

        foreach (string mode in new[] { "auto", "force_generic_plan" })
        {
            await using var fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true, database: database);
            await using var admin = await fixture.Source.OpenConnectionAsync(limit.Token);
            var study = new Study(fixture, admin, mode, limit.Token);
            bounded &= await study.RunAsync(observations, tinyStatistics);
        }

        Assert.HasCount(18, observations);
        await using var binary = File.OpenRead(typeof(PostgreSqlMessagingStore).Assembly.Location);
        string core = Convert.ToHexStringLower(await SHA256.HashDataAsync(binary, limit.Token));
        TestContext.WriteLine("CIS_RECEIPT_PLAN {0}", JsonSerializer.Serialize(new
        {
            core,
            tinyStatistics,
            server = database.ServerVersion,
            maxAutoPrepare = 128,
            minUsages = 2,
            boundedAtScale = bounded,
            observations
        }));
    }

    /// <summary>Own the private cluster counters separately from the runtime transactions.</summary>
    private sealed partial class Study(PostgresMessageFixture fixture, NpgsqlConnection admin, string mode, CancellationToken token)
    {
        private async Task<object?> ExecuteAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, admin);
            return await command.ExecuteScalarAsync(token);
        }

        internal async Task<bool> RunAsync(List<object> observations, bool tinyStatistics)
        {
            string schema = fixture.Schema;
            // Prepare the same empty statistics as the reference trial, before the first runtime session.
            // Remove the fixture's pre-seeded budget so the first claim exercises capacity initialization.
            await ExecuteAsync($"""
                CREATE EXTENSION IF NOT EXISTS pg_stat_statements;
                DELETE FROM {schema}.storage_budget;
                ANALYZE {schema}.processing, {schema}.outbox;
                """);

            if (mode == "auto")
            {
                await ExecuteAsync($"CREATE ROLE {Writer} NOLOGIN");
            }

            await ExecuteAsync($"""
                GRANT USAGE ON SCHEMA {schema} TO {Writer};
                GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA {schema} TO {Writer};
                """);
            await ReceiptPlanSelection.ConfigureAsync(fixture.Store, admin, Writer, token);

            await using var pooled = new Worker(fixture, mode, token);
            await ExecuteAsync("SELECT pg_stat_statements_reset()");
            await pooled.PairAsync(commit: true);
            var startup = await CountersAsync(ExecuteAsync, schema, pairs: 1, startup: true);
            await ExecuteAsync(Outgoing(schema, 1));
            if (tinyStatistics)
            {
                // Invalidate only at one row. Do not refresh plans during growth or after updates.
                await ExecuteAsync($"ANALYZE {schema}.processing, {schema}.outbox");
            }

            bool bounded = true;
            await MeasureAsync(pooled, "tiny", 1, 8);
            int previous = 1;

            foreach (int rows in new[] { 40, 200, 2200 })
            {
                await ExecuteAsync(Outgoing(schema, rows - previous) + $"""
                    INSERT INTO {schema}.processing
                        (record_id,application,environment,subscription,message_id,digest,envelope,provenance,ordinal,state,version)
                    SELECT gen_random_uuid(),'{PostgresMessageFixture.Application}','{PostgresMessageFixture.EnvironmentName}',
                           'Countries',gen_random_uuid(),decode(repeat('00',32),'hex'),decode(repeat('ab',900),'hex'),
                           'synthetic',1,1,2
                    FROM generate_series(1,{rows - previous})
                    """);
                await MeasureAsync(pooled, "growth", rows, 16);
                previous = rows;
                if (rows == 40)
                {
                    previous = await GrowToBoundaryAsync(schema, previous);
                    await MeasureAsync(pooled, "boundary", previous, 16);
                }
            }

            await using (var fresh = new Worker(fixture, mode, token))
            {
                await MeasureAsync(fresh, "fresh", previous, 16);
                Assert.AreNotEqual(pooled.Backend, fresh.Backend);
                await MeasureAsync(fresh, "warm", previous, 64);
            }

            await ExecuteAsync($"""
                UPDATE {schema}.processing SET version=version+1, updated_at=clock_timestamp()
                WHERE provenance='synthetic'
                """);
            await MeasureAsync(pooled, "churn", previous, 16);
            await MeasureAsync(pooled, "churn-repeat", previous, 16);
            return bounded;

            async Task MeasureAsync(Worker worker, string phase, int rows, int pairs)
            {
                var relation = await RelationAsync(ExecuteAsync, schema);
                await ExecuteAsync("SELECT pg_stat_statements_reset()");
                worker.Commands.Clear();
                for (int i = 0; i < pairs; i++)
                {
                    await worker.PairAsync();
                }

                var costs = await CountersAsync(ExecuteAsync, schema, pairs, startup: false);
                var commands = CommandShapes(worker.Commands, schema, pairs);
                var plan = await worker.CaptureAsync();
                if (rows >= 200 || phase == "boundary")
                {
                    bounded &= plan.Bounded;
                }

                Assert.AreEqual(true, await ExecuteAsync($"""
                    SELECT count(*)={rows} AND bool_and(state=1 AND version>=2 AND reply_id IS NULL AND handoff_id IS NULL)
                      AND (SELECT count(*) FROM {schema}.outbox)={rows}
                      AND (SELECT count(*)=1 AND bool_and(maximum_bytes IS NULL AND retained_bytes=0)
                           FROM {schema}.storage_budget)
                    FROM {schema}.processing
                    """));
                observations.Add(new
                {
                    mode,
                    phase,
                    rows,
                    pairs,
                    reused = worker == pooled,
                    backend = worker.Backend,
                    relation,
                    costs,
                    commands,
                    plan = plan.Evidence,
                    bounded = plan.Bounded,
                    startup = phase == "tiny" ? startup : (JsonElement?)null
                });
            }
        }

        /// <summary>Exercise the first large-table plan exactly at 128 KiB without a statistics refresh.</summary>
        private async Task<int> GrowToBoundaryAsync(string schema, int previous)
        {
            await ExecuteAsync($"""
                DO $grow$
                BEGIN
                    FOR i IN 1..160 LOOP
                        EXIT WHEN pg_relation_size('{schema}.processing'::regclass) >= 131072;
                        INSERT INTO {schema}.processing
                            (record_id,application,environment,subscription,message_id,digest,envelope,provenance,ordinal,state,version)
                        SELECT gen_random_uuid(),application,environment,subscription,gen_random_uuid(),
                               digest,envelope,provenance,ordinal,state,version
                        FROM {schema}.processing WHERE provenance='synthetic' LIMIT 1;
                    END LOOP;
                END $grow$;
                """);

            Assert.AreEqual(131072L, (long)(await ExecuteAsync($"SELECT pg_relation_size('{schema}.processing'::regclass)"))!);
            int rows = (int)(await ExecuteAsync($"SELECT count(*)::integer FROM {schema}.processing"))!;
            Assert.IsTrue(rows > previous && rows < 200);
            await ExecuteAsync(Outgoing(schema, rows - previous));
            return rows;
        }

        // Match outbox growth and retained row width without staging business messages or using a broker.
        private static string Outgoing(string schema, int count) => $"""
            INSERT INTO {schema}.outbox
                (record_id,application,environment,message_id,route_alias,purpose,digest,envelope,encoded_length,ordinal,
                 created_at,expiry_policy_id,expiry_policy_version,expiry_policy_fingerprint,expiry_configuration_revision,
                 expiry_store_alias,expiry_contract_name,expiry_contract_version,expiry_window_micros,expiry_deadline)
            SELECT gen_random_uuid(),'{PostgresMessageFixture.Application}','{PostgresMessageFixture.EnvironmentName}',
                   gen_random_uuid(),'test',0,decode(repeat('00',32),'hex'),decode(repeat('ab',900),'hex'),900,1,
                   transaction_timestamp(),'finite',1,decode(repeat('00',32),'hex'),'rev','test','event',1,120000000,
                   transaction_timestamp()+interval '120 seconds'
            FROM generate_series(1,{count});
            """;
    }
}
