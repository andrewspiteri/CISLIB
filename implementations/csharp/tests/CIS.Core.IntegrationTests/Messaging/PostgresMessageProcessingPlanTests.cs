using System.Data.Common;
using System.Text.Json;
using System.Text.RegularExpressions;
using CIS.Messaging;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Messaging;

/// <summary>Profiles the original inbox claim, any finite charge and completion in an isolated v3 schema.</summary>
/// <remarks>Each EXPLAIN executes the provider's captured SQL with its original parameter types and values.
/// The generated population reaches 600 receipts independently of any application workload. Every measured
/// transaction rolls back. Server planning and execution do not measure broker, caller or commit latency.</remarks>
[TestClass]
[DoNotParallelize]
[TestCategory("PerformanceObservation")]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
public sealed class PostgresMessageProcessingPlanTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OriginalReceiptPlans(bool limited)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(
            capacity: limited ? 2_000_000L : null, deliveryExpirySchema: true);
        var attempt = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
        List<Statement> commands = await CaptureAsync(fixture, attempt);
        Assert.HasCount(limited ? 3 : 2, commands);
        await using NpgsqlConnection connection = await fixture.Source.OpenConnectionAsync();
        await using var metadata = new NpgsqlCommand(
            $"ANALYZE {fixture.Table("storage_budget")}; ANALYZE {fixture.Table("schema_version")}", connection);
        await metadata.ExecuteNonQueryAsync();

        var reports = new List<object>();
        foreach (int count in new[] { 200, 600 })
        {
            await PopulateAsync(fixture, connection, count == 200 ? 200 : 400);
            foreach (bool analyze in new[] { false, true })
            {
                if (analyze)
                {
                    await fixture.SqlAsync($"ANALYZE {fixture.Table("processing")}; ANALYZE {fixture.Table("outbox")}");
                }

                foreach (string mode in new[] { "auto", "force_custom_plan", "force_generic_plan" })
                {
                    await using var selectMode = new NpgsqlCommand($"SET plan_cache_mode={mode}", connection);
                    await selectMode.ExecuteNonQueryAsync();
                    var statements = new List<string>();
                    for (int i = 0; i < commands.Count; i++)
                    {
                        statements.Add(await PrepareAsync(commands[i], connection, $"receipt_{i}"));
                    }

                    // Retain every sample, including the first five custom-plan trials under auto.
                    for (int iteration = 0; iteration < 12; iteration++)
                    {
                        long charge = limited ? count * 1800 + attempt.Message.Length : 0;
                        var steps = await ExplainAsync(fixture, connection, statements, charge);
                        reports.Add(new
                        {
                            count,
                            analyze,
                            mode,
                            iteration,
                            steps
                        });
                    }

                    for (int i = 0; i < commands.Count; i++)
                    {
                        await using var release = new NpgsqlCommand($"DEALLOCATE receipt_{i}", connection);
                        await release.ExecuteNonQueryAsync();
                    }
                }
            }
        }

        Assert.AreEqual(600L, await fixture.CountAsync("processing"));
        string path = Path.Combine(TestContext.TestResultsDirectory!, $"receipt-{limited}.json");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(reports));
        TestContext.AddResultFile(path);
    }

    /// <summary>Alternates generic and original no-reply completions on the same backend and committed population.</summary>
    /// <remarks>The retained retry shape supplies the generic SQL without copying it into the test.
    /// Both shapes target the same version-one claim, never a forged retry. No wall-clock gate runs in CI.</remarks>
    [TestMethod]
    public async Task CompareNoReplyWithGenericCompletionOnTheSameSession()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true);
        var attempt = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
        List<Statement> original = await CaptureAsync(fixture, attempt);
        List<Statement> generic = await CaptureAsync(fixture, attempt, captureLaterVersion: true);
        Assert.HasCount(2, original);
        Assert.HasCount(2, generic);
        Assert.IsTrue(generic[1].Sql.Contains(fixture.Table("outbox"), StringComparison.Ordinal));
        Assert.IsFalse(original[1].Sql.Contains(fixture.Table("outbox"), StringComparison.Ordinal));

        await using NpgsqlConnection connection = await fixture.Source.OpenConnectionAsync();
        await using var metadata = new NpgsqlCommand(
            $"ANALYZE {fixture.Table("storage_budget")}; ANALYZE {fixture.Table("schema_version")}", connection);
        await metadata.ExecuteNonQueryAsync();
        var reports = new List<object>();
        foreach (int count in new[] { 200, 600 })
        {
            await PopulateAsync(fixture, connection, count == 200 ? 200 : 400);
            if (count == 600)
            {
                await fixture.SqlAsync($"ANALYZE {fixture.Table("processing")}; ANALYZE {fixture.Table("outbox")}");
            }

            foreach (string mode in new[] { "auto", "force_custom_plan" })
            {
                await using var selectMode = new NpgsqlCommand($"SET plan_cache_mode={mode}", connection);
                await selectMode.ExecuteNonQueryAsync();
                string claim = await PrepareAsync(original[0], connection, "receipt_0");
                string withReplyCheck = await PrepareAsync(generic[1], connection, "receipt_1");
                string noReply = await PrepareAsync(original[1], connection, "receipt_2");
                for (int iteration = 0; iteration < 38; iteration++)
                {
                    for (int order = 0; order < 2; order++)
                    {
                        bool control = (iteration + order) % 2 == 0;
                        var steps = await ExplainAsync(fixture, connection, [claim, control ? withReplyCheck : noReply],
                            0, pairedOriginal: !control);
                        reports.Add(new
                        {
                            count,
                            mode,
                            iteration,
                            order,
                            control,
                            steps
                        });
                    }
                }

                await using var release = new NpgsqlCommand(
                    "DEALLOCATE receipt_0; DEALLOCATE receipt_1; DEALLOCATE receipt_2", connection);
                await release.ExecuteNonQueryAsync();
            }
        }

        Assert.AreEqual(600L, await fixture.CountAsync("processing"));
        string path = Path.Combine(TestContext.TestResultsDirectory!, "receipt-paired.json");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(reports));
        TestContext.AddResultFile(path);
    }

    private sealed record Statement(string Sql, NpgsqlParameter[] Arguments)
    {
        internal static Statement Capture(DbCommand command)
            => new(command.CommandText, command.Parameters.Cast<NpgsqlParameter>().Select(p => p.Clone()).ToArray());
    }

    private static async Task<List<Statement>> CaptureAsync(PostgresMessageFixture fixture, MessageProcessingAttempt attempt,
        bool captureLaterVersion = false)
    {
        List<Statement> commands = [];
        fixture.Boundary.ExecuteReaderOverride = (command, behavior, token) =>
        {
            commands.Add(Statement.Capture(command));
            return command.ExecuteReaderAsync(behavior, token);
        };
        fixture.Boundary.ExecuteScalarOverride = (command, token) =>
        {
            commands.Add(Statement.Capture(command));
            return command.ExecuteScalarAsync(token);
        };

        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessageProcessingClaim claim = await fixture.Store.ClaimProcessingAsync(owner.Context, attempt);
        Assert.AreEqual(MessageClaimDisposition.Acquired, claim.Disposition);
        long version = claim.Record!.Version;
        if (captureLaterVersion)
        {
            // A stale version selects the provider's generic statement and must not complete the original.
            Assert.IsFalse(await fixture.Store.CompleteProcessingAsync(owner.Context, new(attempt.Key, version + 1, attempt.DeliveryOrdinal)));
            commands[^1].Arguments.Single(p => p.ParameterName == "version").Value = version;
        }
        else
        {
            Assert.IsTrue(await fixture.Store.CompleteProcessingAsync(owner.Context, new(attempt.Key, version, attempt.DeliveryOrdinal)));
        }

        Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.RollbackAsync()).Outcome);
        return commands;
    }

    // One retained, published outbox row and one handled inbox row per synthetic identity.
    // Keep the receiver's own connection so its trigger sees the initial empty outbox before population.
    // Moving population to another session hides its cached plan across the first fill.
    private static async Task PopulateAsync(PostgresMessageFixture fixture, NpgsqlConnection connection, int rows)
    {
        await using var populate = new NpgsqlCommand($"""
            INSERT INTO {fixture.Table("processing")}
                (record_id,application,environment,subscription,message_id,digest,envelope,provenance,ordinal,state,version)
            SELECT gen_random_uuid(),'rm04-service','test','Countries',gen_random_uuid(),decode(repeat('00',32),'hex'),
                decode(repeat('77',900),'hex'), repeat('p',160),1,1,2 FROM generate_series(1,{rows});
            INSERT INTO {fixture.Table("outbox")}
                (record_id,application,environment,message_id,route_alias,purpose,digest,envelope,encoded_length,ordinal,state)
            SELECT gen_random_uuid(),'rm04-service','test',gen_random_uuid(),'CountryEvents',0,decode(repeat('00',32),'hex'),
                decode(repeat('77',900),'hex'),900,1,2 FROM generate_series(1,{rows});
            UPDATE {fixture.Table("storage_budget")} SET retained_bytes=retained_bytes+{rows * 1800} WHERE maximum_bytes IS NOT NULL;
            """, connection);
        await populate.ExecuteNonQueryAsync();
    }

    // EXPLAIN EXECUTE needs positional placeholders in the prepared body and typed literals at execution.
    // Ask this PostgreSQL server to quote every synthetic value and resolve the native types, including nulls.
    private static async Task<string> PrepareAsync(Statement statement, NpgsqlConnection connection, string name)
    {
        List<string> types = [];
        List<string> args = [];
        string sql = Regex.Replace(statement.Sql, @"@(\w+)", match =>
        {
            int index = Array.FindIndex(statement.Arguments, p => p.ParameterName == match.Groups[1].Value);
            Assert.IsGreaterThanOrEqualTo(0, index);
            return "$" + (index + 1);
        });
        foreach (NpgsqlParameter parameter in statement.Arguments)
        {
            await using var render = new NpgsqlCommand("SELECT pg_typeof(@v)::text,quote_nullable(@v)", connection);
            var value = parameter.Clone();
            value.ParameterName = "v";
            render.Parameters.Add(value);
            await using var reader = await render.ExecuteReaderAsync();
            Assert.IsTrue(await reader.ReadAsync());
            types.Add(reader.GetString(0));
            args.Add(reader.GetString(1));
        }

        await using var prepare = new NpgsqlCommand($"PREPARE {name}({string.Join(',', types)}) AS {sql}", connection);
        await prepare.ExecuteNonQueryAsync();
        return $"{name}({string.Join(',', args)})";
    }

    private static async Task<List<object>> ExplainAsync(PostgresMessageFixture fixture, NpgsqlConnection connection,
        List<string> statements, long charge, bool pairedOriginal = false)
    {
        List<object> steps = [];
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync();
        await using var visited = new NpgsqlCommand($"""
            SELECT seq_tup_read FROM pg_stat_xact_user_tables WHERE schemaname='{fixture.Schema}' AND relname='outbox'
            """, connection, transaction);
        long before = (long)(await visited.ExecuteScalarAsync())!;
        for (int i = 0; i < statements.Count; i++)
        {
            string sql = $"EXPLAIN (ANALYZE, BUFFERS, WAL, FORMAT JSON) EXECUTE {statements[i]}";
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            using JsonDocument doc = JsonDocument.Parse((string)(await command.ExecuteScalarAsync())!);
            JsonElement result = doc.RootElement[0];
            Assert.AreEqual(1d, result.GetProperty("Plan").GetProperty("Actual Rows").GetDouble());

            long after = (long)(await visited.ExecuteScalarAsync())!;
            int preparedIndex = pairedOriginal && i == 1 ? 2 : i;
            await using var snapshot = new NpgsqlCommand($"""
                SELECT custom_plans,generic_plans FROM pg_prepared_statements WHERE name='receipt_{preparedIndex}'
                """, connection, transaction);
            await using var reader = await snapshot.ExecuteReaderAsync();
            Assert.IsTrue(await reader.ReadAsync());
            steps.Add(new
            {
                statement = i == 0 ? "claim" : i == statements.Count - 1 ? "complete" : "charge",
                custom = reader.GetInt64(0),
                generic = reader.GetInt64(1),
                outboxRowsScanned = after - before,
                result = result.Clone()
            });
            before = after;
        }

        // A left-join marker alone returns one row even if it did not actually secure the receipt.
        await using var proof = new NpgsqlCommand($"""
            SELECT count(*)=1 AND (SELECT retained_bytes={charge} FROM {fixture.Table("storage_budget")})
            FROM {fixture.Table("processing")} WHERE claim_xid=pg_current_xact_id() AND state=1 AND version=2
                AND reply_id IS NULL AND handoff_id IS NULL
            """, connection, transaction);
        Assert.AreEqual(true, await proof.ExecuteScalarAsync());
        await transaction.RollbackAsync();
        return steps;
    }
}
