using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using CIS.Messaging.PostgreSql;
using CIS.Tests.IntegrationTests.Infrastructure.Containers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Messaging;

public sealed partial class ReceiptCompletionPlanTests
{
    /// <summary>Test late growth on both connectors of one pool, retaining history until a measured cleanup.</summary>
    /// <remarks>Each case owns a PostgreSQL service. The initial statistics cover eight retained synthetic rows.
    /// The original two ReceiptCompletionPlan cases independently exercise zero and one sampled row.
    /// Run with TestCategory=ReceiptPlanMatrix. Inspect boundedAtScale even when collection passed.</remarks>
    [TestMethod]
    [TestCategory("ReceiptPlanMatrix")]
    [DataRow(false, "auto", 128)]
    [DataRow(false, "force_generic_plan", 128)]
    [DataRow(true, "auto", 1344)]
    [DataRow(true, "force_generic_plan", 1344)]
    public async Task ProfilePooledHistoryAsync(bool expiry, string mode, int width)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Npgsql",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        await using var database = await OwnedPostgresService.CreateDedicatedAsync(statistics: true);
        await using var fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: expiry, database: database);
        await using var admin = await fixture.Source.OpenConnectionAsync(limit.Token);
        var observations = new List<object>();
        var study = new Study(fixture, admin, mode, limit.Token);
        var result = await study.RunPoolAsync(observations, width, expiry, database);
        await using var binary = File.OpenRead(typeof(PostgreSqlMessagingStore).Assembly.Location);
        TestContext.WriteLine("CIS_RECEIPT_MATRIX {0}", JsonSerializer.Serialize(new
        {
            core = Convert.ToHexStringLower(await SHA256.HashDataAsync(binary, limit.Token)),
            server = database.ServerVersion,
            schemaVersion = expiry ? PostgreSqlMessagingSchema.DeliveryExpiryVersion : PostgreSqlMessagingSchema.Version,
            mode,
            width,
            initialSample = 8,
            poolSize = 2,
            maxAutoPrepare = 128,
            minUsages = 2,
            boundedAtScale = result.Bounded,
            result.ReuseBlocks,
            result.Replacements,
            observations
        }));
    }

    private sealed partial class Study
    {
        /// <summary>Warm before the boundary, then keep both prepared sessions through abrupt growth and churn.</summary>
        internal async Task<(bool Bounded, int[] ReuseBlocks, int[] Replacements)> RunPoolAsync(
            List<object> observations, int width, bool expiry, OwnedPostgresService database)
        {
            string schema = fixture.Schema;
            await ExecuteAsync($"""
                CREATE EXTENSION IF NOT EXISTS pg_stat_statements;
                CREATE ROLE {Writer} NOLOGIN;
                {GrantReaderWriter(schema)}
                """);
            await ReceiptPlanSelection.ConfigureAsync(fixture.Store, admin, Writer, token);
            Assert.AreEqual(8192, await ExecuteAsync("SELECT current_setting('block_size')::integer"));
            await AddRowsAsync(8, width);
            await ExecuteAsync($"ANALYZE {schema}.processing, {schema}.outbox");
            await using var pool = new Worker(fixture, mode, token, poolSize: 2);
            await ObserveAsync(pool, "small-cold", 8, observations, rounds: 2);
            await ObserveAsync(pool, "small-warm", 8, observations);

            int rows = 8;
            bool bounded = true;
            foreach (int pages in new[] { 15, 16, 17 })
            {
                rows = await GrowPagesAsync(pages, rows, width);
                // Simultaneous inserts can each allocate a new page. Keep both connectors leased but
                // serialize these three short observations so the setup can hit the next page exactly.
                bool point = await ObserveAsync(pool, $"pages-{pages}", rows, observations, rounds: 1, concurrent: false);
                if (pages >= 16)
                {
                    bounded &= point;
                }
            }

            await AddRowsAsync(2200 - rows, width);
            bounded &= await ObserveAsync(pool, "abrupt", 2200, observations);
            await ExecuteAsync($"UPDATE {schema}.processing SET version=version+1, updated_at=clock_timestamp() WHERE protection_expires IS NULL");
            bounded &= await ObserveAsync(pool, "churn", 2200, observations);

            const int large = 12000;
            await AddRowsAsync(large - 2200, width);
            bounded &= await ObserveAsync(pool, "later-growth", large, observations);
            await using (var fresh = new Worker(fixture, mode, token, poolSize: 2))
            {
                bounded &= await ObserveAsync(fresh, "fresh-cold", large, observations, rounds: 2);
                bounded &= await ObserveAsync(fresh, "fresh-warm", large, observations);
            }

            // Only synthetic history is eligible for this physical retention model. Leave live rows at the tail.
            int removed = (int)(await ExecuteAsync($"""
                WITH expired AS (
                    DELETE FROM {schema}.processing WHERE provenance='synthetic'
                    AND protection_expires < transaction_timestamp() RETURNING record_id
                )
                SELECT count(*)::integer FROM expired
                """))!;
            Assert.IsTrue(removed > 0 && removed < large);
            rows = large - removed;
            bounded &= await ObserveAsync(pool, "deleted", rows, observations);
            await ExecuteAsync($"VACUUM (TRUNCATE FALSE) {schema}.processing");
            int[] reused = await pool.ReuseBlocksAsync();
            bounded &= await ObserveAsync(pool, "reused", rows, observations);
            await ExecuteAsync($"ANALYZE {schema}.processing, {schema}.outbox");
            bounded &= await ObserveAsync(pool, "sampled", rows, observations);
            int[] replaced = await pool.TurnOverAsync();
            bounded &= await ObserveAsync(pool, "evicted", rows, observations);
            bounded &= await RestoreAsync(database, expiry, observations, rows);
            Assert.HasCount(16, observations);
            return (bounded, reused, replaced);
        }

        private static string GrantReaderWriter(string schema) => $"""
            GRANT USAGE ON SCHEMA {schema} TO {Writer};
            GRANT SELECT ON {schema}.schema_version, {schema}.storage_budget, {schema}.outbox TO {Writer};
            GRANT SELECT, INSERT, UPDATE ON {schema}.processing TO {Writer};
            """;

        /// <summary>Collect combined counters for the batch, then separately sample actual plans on both backends.</summary>
        private async Task<bool> ObserveAsync(Worker worker, string phase, int rows, List<object> observations,
            int rounds = 6, bool concurrent = true)
        {
            string schema = fixture.Schema;
            int pairs = rounds * 2;
            var relation = await RelationAsync(ExecuteAsync, schema);
            await ExecuteAsync("SELECT pg_stat_statements_reset()");
            worker.Commands.Clear();
            for (int i = 0; i < rounds; i++)
            {
                await worker.RoundAsync(concurrent);
            }

            var costs = await CountersAsync(ExecuteAsync, schema, pairs, startup: false);
            var commands = CommandShapes(worker.Commands, schema, pairs);
            var samples = await worker.CapturePoolAsync(concurrent);
            bool point = samples.All(sample => sample.Bounded);
            Assert.AreEqual(true, await ExecuteAsync($"""
                SELECT count(*)={rows} AND bool_and(state=1 AND version>=2 AND provenance='synthetic'
                    AND reply_id IS NULL AND handoff_id IS NULL)
                    AND (SELECT count(*)=1 AND bool_and(maximum_bytes IS NULL AND retained_bytes=0)
                         FROM {schema}.storage_budget)
                FROM {schema}.processing
                """));
            observations.Add(new
            {
                phase,
                rows,
                pairs,
                concurrent,
                relation,
                after = await RelationAsync(ExecuteAsync, schema),
                costs,
                commands,
                sessions = samples.Select(sample => new { backend = sample.Backend, bounded = sample.Bounded, plan = sample.Evidence }),
                bounded = point
            });
            return point;
        }
    }
}
