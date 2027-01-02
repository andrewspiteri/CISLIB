using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Messaging;

public sealed partial class ReceiptCompletionPlanTests
{
    private static string Fingerprint(string text, string schema)
    {
        string normalized = text.Replace(schema, "__schema__", StringComparison.Ordinal).Replace("\r", "", StringComparison.Ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    /// <summary>Separate actual client templates, including comments which PostgreSQL statement statistics can merge.</summary>
    private static object CommandShapes(List<string> commands, string schema, int pairs)
    {
        var shapes = new List<object>();
        foreach (string operation in new[] { "claim", "complete" })
        {
            string marker = operation == "claim" ? ClaimMarker : "UPDATE ";
            string[] selected = commands.Where(text => text.Contains(marker, StringComparison.Ordinal)).ToArray();
            Assert.HasCount(pairs, selected);
            foreach (var group in selected.GroupBy(text => text, StringComparer.Ordinal))
            {
                shapes.Add(new
                {
                    operation,
                    calls = group.Count(),
                    shape = Fingerprint(group.Key, schema)
                });
            }
        }

        return shapes;
    }

    /// <summary>Each group starts at zero on the dedicated instance. Timings and buffer counts are inclusive totals.</summary>
    private static async Task<JsonElement> CountersAsync(Func<string, Task<object?>> execute, string schema, int pairs, bool startup)
    {
        var counters = Parse(await execute($"""
            WITH measured AS (
                SELECT CASE WHEN query LIKE '%{ClaimMarker}%' THEN 'claim'
                            WHEN query LIKE '%UPDATE %processing%' THEN 'complete' END AS operation,
                    calls, plans, shared_blks_hit, shared_blks_read, shared_blk_read_time, total_exec_time,
                    total_plan_time, wal_bytes, encode(sha256(convert_to(
                        replace(replace(query,'{schema}','__schema__'),chr(13),''),'UTF8')),'hex') AS fingerprint
                FROM pg_stat_statements WHERE toplevel AND userid='{Writer}'::regrole
            )
            SELECT jsonb_build_object('guardCalls',
                (SELECT coalesce(sum(calls),0) FROM pg_stat_statements WHERE NOT toplevel AND query LIKE '%outbox AS outgoing%'))
              || jsonb_object_agg(operation, summary)
            FROM (SELECT operation, jsonb_build_object('calls', sum(calls), 'plans', sum(plans),
                'shapes',jsonb_agg(jsonb_build_object('shape',fingerprint,'calls',calls) ORDER BY fingerprint),
                'hits',sum(shared_blks_hit),'reads',sum(shared_blks_read),'readMs',sum(shared_blk_read_time),
                'walBytes',sum(wal_bytes),'executionMs',sum(total_exec_time),'planningMs',sum(total_plan_time)) AS summary
                FROM measured WHERE operation IS NOT NULL GROUP BY operation) AS totals
            """));
        Assert.AreEqual(0, counters.GetProperty("guardCalls").GetInt32());
        Assert.AreEqual(startup ? 2 : pairs, counters.GetProperty("claim").GetProperty("calls").GetInt32());
        Assert.AreEqual(pairs, counters.GetProperty("complete").GetProperty("calls").GetInt32());
        return counters;
    }

    /// <summary>Expose statistics freshness, actual heap size and estimated churn on the processing side.</summary>
    private static async Task<JsonElement> RelationAsync(Func<string, Task<object?>> execute, string schema)
    {
        return Parse(await execute($"""
            SELECT jsonb_build_object('estimated',c.reltuples,'pages',c.relpages,'heapBytes',pg_relation_size(c.oid),
                'deadEstimate',s.n_dead_tup,'analyzeCount',s.analyze_count,'autoanalyzeCount',s.autoanalyze_count)
            FROM pg_class c JOIN pg_stat_all_tables s ON s.relid=c.oid
            WHERE c.oid='{schema}.processing'::regclass
            """));
    }

    private static JsonElement Parse(object? value) => JsonSerializer.Deserialize<JsonElement>((string)value!);

    private static string Prepared(string schema) => $"""
        SELECT jsonb_build_object('mode',current_setting('plan_cache_mode'),
            'shapes',jsonb_agg(jsonb_build_object(
                'operation',CASE WHEN statement LIKE '%UPDATE %processing%' THEN 'complete' ELSE 'claim' END,
                'shape',encode(sha256(convert_to(replace(replace(statement,'{schema}','__schema__'),chr(13),''),'UTF8')),'hex'),
                'generic',generic_plans,'custom',custom_plans) ORDER BY statement),
            'claimGeneric',sum(generic_plans) FILTER (WHERE statement LIKE '%claimed.*, deployment.installed%'),
            'claimCustom',sum(custom_plans) FILTER (WHERE statement LIKE '%claimed.*, deployment.installed%'),
            'completeGeneric',sum(generic_plans) FILTER (WHERE statement LIKE '%UPDATE %processing%'),
            'completeCustom',sum(custom_plans) FILTER (WHERE statement LIKE '%UPDATE %processing%'))
        FROM pg_prepared_statements WHERE statement NOT LIKE 'SELECT jsonb_build_object%'
          AND (statement LIKE '%claimed.*, deployment.installed%' OR statement LIKE '%UPDATE %processing%')
        """;

    /// <summary>Prepared statement selections are cumulative for this physical connection, including the sampled pair.</summary>
    private static JsonElement ReadPrepared(string json, string mode)
    {
        var selected = Parse(json);
        Assert.AreEqual(mode, selected.GetProperty("mode").GetString());
        foreach (string operation in new[] { "claim", "complete" })
        {
            int generic = selected.GetProperty(operation + "Generic").GetInt32();
            int custom = selected.GetProperty(operation + "Custom").GetInt32();
            Assert.IsTrue(generic + custom > 0);
            if (mode == "force_generic_plan")
            {
                Assert.AreEqual(0, custom);
            }
        }

        return selected;
    }

    /// <summary>Project access nodes, estimates and work while dropping values, expressions and full query text.</summary>
    private static (bool Bounded, object Evidence) ReadPlan(string text, string schema, bool insert)
    {
        var plan = Parse(text[text.IndexOf('{')..]);
        var root = plan.GetProperty("Plan");
        var nodes = Walk(root).ToArray();
        var processing = nodes.Where(node => Label(node, "Relation Name") == "processing").ToArray();
        var write = processing.Single(node => Label(node, "Node Type") == "ModifyTable");
        Assert.AreEqual(insert ? "Insert" : "Update", Label(write, "Operation"));
        Assert.AreEqual(1m, write.GetProperty("Actual Rows").GetDecimal());
        Assert.AreEqual(1m, write.GetProperty("Actual Loops").GetDecimal());
        if (insert)
        {
            Assert.AreEqual("processing_pkey", write.GetProperty("Conflict Arbiter Indexes")[0].GetString());
        }

        var scans = processing.Where(node => Label(node, "Node Type")!.Contains("Scan", StringComparison.Ordinal)
            && node.GetProperty("Actual Loops").GetDecimal() > 0).ToArray();
        bool bounded = (insert || scans.Length > 0) && scans.All(IsPointRead);
        var path = nodes.Select(node => new
        {
            method = Label(node, "Node Type"),
            relation = Label(node, "Relation Name"),
            index = Label(node, "Index Name"),
            join = Label(node, "Join Type")
        });

        return (bounded, new
        {
            shape = Fingerprint(plan.GetProperty("Query Text").GetString()!, schema),
            path = Fingerprint(JsonSerializer.Serialize(path), schema),
            hits = root.GetProperty("Shared Hit Blocks").GetInt32(),
            reads = root.GetProperty("Shared Read Blocks").GetInt32(),
            write = Physical(write),
            scans = scans.Select(Physical).ToArray()
        });
    }

    private static bool IsPointRead(JsonElement node)
    {
        string? method = Label(node, "Node Type");
        return (method is "Tid Scan" or "Index Scan" or "Index Only Scan" or "Bitmap Heap Scan")
            && node.GetProperty("Actual Rows").GetDecimal() == 1
            && node.GetProperty("Actual Loops").GetDecimal() == 1
            && Removed(node, "Rows Removed by Filter") == 0
            && Removed(node, "Rows Removed by Index Recheck") == 0;
    }

    private static object Physical(JsonElement node) => new
    {
        method = Label(node, "Node Type"),
        index = Label(node, "Index Name"),
        estimated = node.GetProperty("Plan Rows").GetDecimal(),
        actual = node.GetProperty("Actual Rows").GetDecimal(),
        loops = node.GetProperty("Actual Loops").GetDecimal(),
        removed = Removed(node, "Rows Removed by Filter"),
        rechecks = Removed(node, "Rows Removed by Index Recheck"),
        hits = node.GetProperty("Shared Hit Blocks").GetInt32(),
        reads = node.GetProperty("Shared Read Blocks").GetInt32()
    };

    private static string? Label(JsonElement node, string key) => node.TryGetProperty(key, out var item) ? item.GetString() : null;

    private static decimal Removed(JsonElement node, string key) => node.TryGetProperty(key, out var item) ? item.GetDecimal() : 0;

    private static IEnumerable<JsonElement> Walk(JsonElement node)
    {
        yield return node;
        if (node.TryGetProperty("Plans", out var children))
        {
            foreach (var child in children.EnumerateArray())
            {
                foreach (var nested in Walk(child))
                {
                    yield return nested;
                }
            }
        }
    }
}
