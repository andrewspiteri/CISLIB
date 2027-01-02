using System.Globalization;
using System.Text.Json;
using CIS.Tests.IntegrationTests.Infrastructure.Containers;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Messaging;

public sealed partial class ReceiptCommitCostTests
{
    private sealed record Timing(double BeginMs, double RoleMs, double ClaimMs, double HandlerMs,
        double CompletionMs, double ClaimThroughCompletionMs, double CommitMs, double TotalMs);

    /// <summary>Report arithmetic means and nearest-rank tails on the remaining transactions after first use.</summary>
    private static object Summarize(Timing[] samples)
    {
        return new
        {
            count = samples.Length,
            begin = Summary(t => t.BeginMs),
            role = Summary(t => t.RoleMs),
            claim = Summary(t => t.ClaimMs),
            handler = Summary(t => t.HandlerMs),
            completion = Summary(t => t.CompletionMs),
            claimThroughCompletion = Summary(t => t.ClaimThroughCompletionMs),
            commit = Summary(t => t.CommitMs),
            total = Summary(t => t.TotalMs)
        };

        object Summary(Func<Timing, double> selector)
        {
            double[] values = samples.Select(selector).Order().ToArray();
            double Rank(int p) => values[(values.Length * p + 99) / 100 - 1];
            return new
            {
                meanMs = values.Average(),
                p50 = Rank(50),
                p95 = Rank(95),
                p99 = Rank(99),
                max = values[^1]
            };
        }
    }

    /// <summary>Whole dedicated PostgreSQL container CPU, including background tasks and counter sampling.</summary>
    private static async Task<long> CpuMicrosAsync(OwnedPostgresService database, CancellationToken token)
    {
        var sample = await database.Container.ExecAsync(["cat", "/sys/fs/cgroup/cpu.stat"], token);
        Assert.AreEqual(0L, sample.ExitCode);
        string line = sample.Stdout.Split('\n').Single(value => value.StartsWith("usage_usec ", StringComparison.Ordinal));
        return long.Parse(line.AsSpan("usage_usec ".Length), CultureInfo.InvariantCulture);
    }

    private static async Task<JsonElement> HeapAsync(PostgresMessageFixture fixture, CancellationToken token)
    {
        await using var command = fixture.Source.CreateCommand($"""
            SELECT jsonb_build_object('rows', (SELECT count(*) FROM {fixture.Table("processing")}),
                'bytes',pg_relation_size(relid), 'analyze',analyze_count,'autoanalyze',autoanalyze_count,
                'deadEstimate',n_dead_tup)
            FROM pg_stat_all_tables WHERE relid='{fixture.Schema}.processing'::regclass
            """);
        return JsonSerializer.Deserialize<JsonElement>((string)(await command.ExecuteScalarAsync(token))!);
    }

    /// <summary>Writer statement totals after reset. Guard lookups are nested and overlap the statement costs.</summary>
    private static async Task<JsonElement> StatementsAsync(PostgresMessageFixture fixture, string phase, int count,
        CancellationToken token)
    {
        await using var command = fixture.Source.CreateCommand($"""
            WITH measured AS (
              SELECT CASE WHEN query LIKE '%completed AS%' THEN 'complete'
                          WHEN query LIKE '%claimed AS%' OR query LIKE '%UPDATE %processing%RETURNING version%' THEN 'claim'
                          WHEN query LIKE '%business_record%' THEN 'effect'
                          WHEN query LIKE '%INSERT INTO %outbox%' THEN 'stage'
                          ELSE 'other' END AS operation,
                  calls, plans, shared_blks_hit, shared_blks_read, total_exec_time, total_plan_time, wal_bytes,
                  encode(sha256(convert_to(replace(replace(query,'{fixture.Schema}','__schema__'),chr(13),''),'UTF8')),'hex') AS fingerprint
              FROM pg_stat_statements WHERE toplevel AND userid='{Writer}'::regrole
            )
            SELECT jsonb_build_object('guardCalls',
                (SELECT coalesce(sum(calls),0) FROM pg_stat_statements WHERE NOT toplevel AND query LIKE '%outbox AS outgoing%'))
              || jsonb_object_agg(operation, summary)
            FROM (SELECT operation, jsonb_build_object('calls',sum(calls), 'plans',sum(plans),
                'shapes',jsonb_agg(jsonb_build_object('hash',fingerprint,'calls',calls) ORDER BY fingerprint),
                'hits',sum(shared_blks_hit), 'reads',sum(shared_blks_read), 'walBytes',sum(wal_bytes),
                'executionMs',sum(total_exec_time), 'planningMs',sum(total_plan_time)) AS summary
                FROM measured GROUP BY operation) AS totals
            """);
        var result = JsonSerializer.Deserialize<JsonElement>((string)(await command.ExecuteScalarAsync(token))!);
        foreach (string operation in new[] { "claim", "effect", "complete" })
        {
            Assert.AreEqual(count, result.GetProperty(operation).GetProperty("calls").GetInt32(), operation);
        }

        if (phase == "reply")
        {
            Assert.AreEqual(count, result.GetProperty("stage").GetProperty("calls").GetInt32());
        }
        else if (phase != "retry")
        {
            Assert.AreEqual(0, result.GetProperty("guardCalls").GetInt32());
        }

        return result;
    }

    private sealed partial class Session
    {
        /// <summary>Roll back one extra original to sample the real completion plan on this same backend after timing.</summary>
        internal async Task<object> SamplePlanAsync()
        {
            await using var owner = await factory.BeginAsync("Messaging", token);
            await EnterAsync(owner.Context, """
                LOAD 'auto_explain';
                SET LOCAL auto_explain.log_nested_statements = off;
                SET LOCAL auto_explain.log_level = notice;
                SET LOCAL auto_explain.log_format = json;
                SET LOCAL auto_explain.log_analyze = on;
                SET LOCAL auto_explain.log_buffers = on;
                SET LOCAL auto_explain.log_timing = off;
                SET LOCAL auto_explain.log_parameter_max_length = 0;
                SET LOCAL auto_explain.log_min_duration = 0;
                """);

            var completion = await ClaimAsync(owner.Context, Originals(1)[0]);
            var notices = new List<string>();
            void Capture(object _, NpgsqlNoticeEventArgs args) => notices.Add(args.Notice.MessageText);

            await owner.Context.UseAdoNetAsync((connection, _, _) =>
            {
                ((NpgsqlConnection)connection).Notice += Capture;
                return Task.CompletedTask;
            }, token);
            try
            {
                Assert.IsTrue(await fixture.Store.CompleteProcessingAsync(owner.Context, completion, token));
            }
            finally
            {
                await owner.Context.UseAdoNetAsync((connection, _, _) =>
                {
                    ((NpgsqlConnection)connection).Notice -= Capture;
                    return Task.CompletedTask;
                }, token);
            }

            Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);
            string text = notices.Single(line => line.Contains("\"Query Text\"", StringComparison.Ordinal));
            JsonElement root = JsonSerializer.Deserialize<JsonElement>(text[text.IndexOf('{')..]).GetProperty("Plan");
            JsonElement scan = Walk(root).Single(node =>
                node.TryGetProperty("Relation Name", out var relation) && relation.GetString() == "processing"
                && node.GetProperty("Node Type").GetString()!.Contains("Scan", StringComparison.Ordinal)
                && node.GetProperty("Actual Loops").GetDecimal() > 0);
            Assert.AreEqual(1m, scan.GetProperty("Actual Rows").GetDecimal());
            return new
            {
                method = scan.GetProperty("Node Type"),
                index = scan.TryGetProperty("Index Name", out var index) ? index.GetString() : null,
                estimated = scan.GetProperty("Plan Rows"),
                actual = scan.GetProperty("Actual Rows"),
                removed = scan.TryGetProperty("Rows Removed by Filter", out var removed) ? removed.GetDecimal() : 0,
                hits = scan.GetProperty("Shared Hit Blocks"),
                reads = scan.GetProperty("Shared Read Blocks")
            };

            static IEnumerable<JsonElement> Walk(JsonElement node)
            {
                yield return node;
                if (node.TryGetProperty("Plans", out var children))
                {
                    foreach (var child in children.EnumerateArray().SelectMany(Walk))
                    {
                        yield return child;
                    }
                }
            }
        }
    }
}
