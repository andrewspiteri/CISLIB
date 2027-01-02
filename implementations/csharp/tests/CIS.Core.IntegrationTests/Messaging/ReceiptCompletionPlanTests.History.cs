using CIS.Tests.IntegrationTests.Infrastructure.Containers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Messaging;

public sealed partial class ReceiptCompletionPlanTests
{
    private sealed partial class Study
    {
        /// <summary>Model physical history without creating a real financial event or synthetic provider outcome.</summary>
        private string History(int count, int width, bool expires) => $"""
            INSERT INTO {fixture.Table("processing")}
                (record_id,application,environment,subscription,message_id,digest,envelope,provenance,ordinal,state,
                 version,protection_expires)
            SELECT gen_random_uuid(),'{PostgresMessageFixture.Application}','{PostgresMessageFixture.EnvironmentName}',
                   'Countries',gen_random_uuid(),decode(repeat('00',32),'hex'),decode(repeat('ab',{width}),'hex'),
                   'synthetic',1,1,2,{(expires ? "transaction_timestamp()-interval '1 hour'" : "NULL")}
            FROM generate_series(1,{count});
            """;

        private async Task AddRowsAsync(int count, int width)
        {
            Assert.IsGreaterThan(0, count);
            await ExecuteAsync(History(count, width, expires: count == 8) + OrdinaryOutbox(count));
        }

        // Ordinary event-shaped rows are supported by both schemas. No handoff references are synthesized.
        private string OrdinaryOutbox(int count) => $"""
            INSERT INTO {fixture.Table("outbox")}
                (record_id,application,environment,message_id,route_alias,purpose,digest,envelope,encoded_length,ordinal)
            SELECT gen_random_uuid(),'{PostgresMessageFixture.Application}','{PostgresMessageFixture.EnvironmentName}',
                   gen_random_uuid(),'test',0,decode(repeat('00',32),'hex'),decode(repeat('ab',900),'hex'),900,1
            FROM generate_series(1,{count});
            """;

        /// <summary>Stop immediately after allocating the first tuple on the requested heap page.</summary>
        private async Task<int> GrowPagesAsync(int pages, int previous, int width)
        {
            string table = fixture.Table("processing");
            long bytes = pages * 8192L;
            await ExecuteAsync($"""
                DO $grow$
                BEGIN
                    FOR i IN 1..1024 LOOP
                        EXIT WHEN pg_relation_size('{table}'::regclass) >= {bytes};
                        {History(1, width, expires: true)}
                    END LOOP;
                END $grow$;
                """);

            Assert.AreEqual(bytes, await ExecuteAsync($"SELECT pg_relation_size('{table}'::regclass)"));
            int rows = (int)(await ExecuteAsync($"SELECT count(*)::integer FROM {table}"))!;
            Assert.IsTrue(rows >= previous && rows < 2200);
            await ExecuteAsync(OrdinaryOutbox(rows - previous));
            return rows;
        }

        /// <summary>Logically restore the complete synthetic rows into an independently installed matching schema.</summary>
        /// <remarks>The source has no linked handoffs, rejections or business effects. This exercises the same
        /// package with new table identities and a fresh pool. It is not a physical crash recovery exercise.</remarks>
        private async Task<bool> RestoreAsync(OwnedPostgresService database, bool expiry, List<object> observations, int rows)
        {
            await using var target = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: expiry, database: database);
            string original = fixture.Schema;
            string copy = target.Schema;
            await ExecuteAsync($"""
                {GrantReaderWriter(copy)}
                INSERT INTO {copy}.processing SELECT * FROM {original}.processing;
                INSERT INTO {copy}.outbox SELECT * FROM {original}.outbox;
                """);
            await ReceiptPlanSelection.ConfigureAsync(target.Store, admin, Writer, token);
            foreach (string table in new[] { "processing", "outbox" })
            {
                Assert.AreEqual(true, await ExecuteAsync($"""
                    SELECT bool_and(a.record_id IS NOT NULL AND b.record_id IS NOT NULL AND a::text=b::text)
                    FROM {original}.{table} AS a FULL JOIN {copy}.{table} AS b USING(record_id)
                    """));
            }

            await using var pool = new Worker(target, mode, token, poolSize: 2);
            var restored = new Study(target, admin, mode, token);
            bool bounded = await restored.ObserveAsync(pool, "restore-cold", rows, observations, rounds: 2);
            bounded &= await restored.ObserveAsync(pool, "restore-warm", rows, observations);
            return bounded;
        }
    }
}
