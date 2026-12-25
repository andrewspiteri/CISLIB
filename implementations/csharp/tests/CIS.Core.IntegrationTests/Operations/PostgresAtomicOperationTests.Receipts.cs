using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Operations;
using CIS.Operations.PostgreSql;
using CIS.Security;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Operations;

public sealed partial class PostgresAtomicOperationTests
{
    [TestMethod]
    public void ReceiptOnlyInstallationUsesOnePassAndDistinctQuotedIdentifiers()
    {
        var contract = new PostgreSqlAtomicContract("Debit", "Ledger", "test", "ops", "messages",
            "domain__LOGIN__", "apply_counter", "actor", Guid.NewGuid());
        string installer = contract.GetInstallationSql();
        StringAssert.Contains(installer, "\"domain__LOGIN__\".\"apply_counter\"");
        StringAssert.Contains(installer, "OR '' = ''");
        Assert.IsFalse(installer.Contains("__ROUTE__", StringComparison.Ordinal));
        Assert.IsFalse(installer.Contains("__GENERATION__", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task OnlyTheAdmittingStoreCanBindAStageAndPersistItsPayloadRetention()
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, outbox, _) =>
        {
            // Equal schema names cannot transfer a different store's admission or retention policy.
            var other = new PostgreSqlMessagingStore(new()
            {
                Schema = admin.Schema + "_m"
            });
            using (var stage = outbox.Prepare("updates", MessageKind.Event, 10, null, CancellationToken.None, out var failure))
            {
                Assert.IsNull(failure);
                Assert.IsNotNull(stage);
                await using var command = new NpgsqlCommand();
                Assert.ThrowsExactly<InvalidOperationException>(() => other.BindAtomicStage(command, stage));
                Assert.AreEqual(0, command.Parameters.Count);
            }

            await using var scope = client.CreateScope();
            await using var proposal = await PrepareAsync(scope, "payload-retention");
            await using var owner = await client.Factory.BeginAsync("Ledger");
            var result = await proposal.ApplyAsync(owner.Context);
            Assert.AreEqual(OperationExecutionDisposition.Prepared, result.Execution.Disposition);
            Assert.IsNotNull(result.Receipt);
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);

            await using var observer = await admin.Source.OpenConnectionAsync();
            await using var evidence = observer.CreateCommand();
            evidence.CommandText = $"""
                SELECT payload_retention_micros FROM "{admin.Schema}_m".outbox WHERE record_id=@id
                """;
            evidence.Parameters.AddWithValue("id", result.Receipt.RecordId);
            Assert.AreEqual(75_000_000L, await evidence.ExecuteScalarAsync());
            await CountsAsync(admin, 1, 1, 1, 1);
        }, messageRetention: new(publishedPayloadRetention: TimeSpan.FromSeconds(75)));
    }

    [TestMethod]
    [DataRow("valid")]
    [DataRow("empty")]
    [DataRow("extra")]
    [DataRow("recorded")]
    [DataRow("result")]
    [DataRow("duplicate")]
    [DataRow("omitted")]
    [DataRow("identity")]
    public async Task OriginalRequiresExactNativeReceiptAndCapturedFiniteRetention(string fault)
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        var policy = new OperationRetentionPolicy(TimeSpan.FromTicks(11), TimeSpan.FromMinutes(3)) { Profile = Policy };
        await WithRuntimeAsync(admin, async (client, _, _) =>
        {
            await using var scope = client.CreateScope();
            await using var original = await PrepareAsync(scope, "receipt");
            await using var owner = await client.Factory.BeginAsync("Ledger");
            if (fault == "valid")
            {
                var response = await original.ApplyAsync(owner.Context);
                Assert.AreEqual(OperationExecutionDisposition.Prepared, response.Execution.Disposition);
                Assert.IsNotNull(response.Times);
                Assert.AreEqual(TimeSpan.FromTicks(20), response.Times.ResultExpiresAtUtc - response.Times.RecordedAtUtc);
                Assert.AreEqual(TimeSpan.FromMinutes(3), response.Times.ProtectionExpiresAtUtc - response.Times.RecordedAtUtc);
                Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
                await using var observer = await admin.Source.OpenConnectionAsync();
                await using var evidence = observer.CreateCommand();
                evidence.CommandText = $"""
                    SELECT base_policy_id=@policy AND base_policy_version=@version
                        AND base_result_microseconds=2 AND base_duplicate_microseconds=180000000
                    FROM {admin.JournalTable}
                    """;
                evidence.Parameters.AddWithValue("policy", Policy.Identifier);
                evidence.Parameters.AddWithValue("version", Policy.Version);
                Assert.AreEqual(true, await evidence.ExecuteScalarAsync());
                await CountsAsync(admin, 1, 1, 1, 1);
                return;
            }

            // Keep the installed routine and actual writes. Alter only the result projection returned by the test connection.
            client.CommitBoundary!.ExecuteReaderOverride = (command, behavior, token) =>
            {
                int count = fault == "empty" ? 0 : fault == "extra" ? 2 : 1;
                string recordId = fault switch
                {
                    "omitted" => "NULL::uuid",
                    "identity" => "gen_random_uuid()",
                    _ => "staged_id"
                };
                command.CommandText = $"""
                    WITH applied AS MATERIALIZED ({command.CommandText})
                    SELECT observed, {(fault == "recorded" ? "NULL::timestamptz" : "recorded")},
                        {(fault == "result" ? "recorded" : "result_until")},
                        {(fault == "duplicate" ? "NULL::timestamptz" : "duplicate_until")},
                        incarnation, {recordId}, staged_message, staged_digest, created, deadline, metadata_until
                    FROM applied CROSS JOIN generate_series(1,{count})
                    """;
                return command.ExecuteReaderAsync(behavior, token);
            };
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => original.ApplyAsync(owner.Context));
            Assert.IsTrue(owner.Context.IsRollbackOnly);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.CommitAsync()).Outcome);
            await CountsAsync(admin, 0, 0, 0, 0);
        }, boundary: true, retention: policy);
    }

    [TestMethod]
    [DataRow("before")]
    [DataRow("after")]
    [DataRow("rollback")]
    [DataRow("scope")]
    [DataRow("missing")]
    public async Task UnusableAuthorityOrOwnerCannotReturnAStagedReceipt(string fault)
    {
        await using var admin = await PostgresOperationFixture.CreateAsync(lifecycle: Lifecycle);
        await WithRuntimeAsync(admin, async (client, _, _) =>
        {
            await using var scope = client.CreateScope();
            var provider = scope.ServiceProvider;
            var caller = (OperationFixtureCaller)provider.GetRequiredService<ICallerContextAccessor>();
            var other = new OperationProtectionChangeRequest(
                [OperationProtectionChange.CloseAndRelease(new("Reservation", "beta", "another", Guid.NewGuid()))]);
            await using var proposal = await PrepareAsync(scope, "authority", protection: fault == "scope" ? other : null);
            if (fault == "missing")
            {
                var contract = provider.GetRequiredKeyedService<PostgreSqlAtomicContract>("Debit");
                await admin.ExecuteAsync($"DROP FUNCTION {contract.Routine}");
            }

            await using var owner = await client.Factory.BeginAsync("Ledger");
            if (fault == "before")
            {
                caller.Current = new OperationFixtureCaller(true).Current;
            }
            else if (fault is "after" or "rollback")
            {
                client.CommitBoundary!.ExecuteReaderOverride = async (command, behavior, token) =>
                {
                    var reader = await command.ExecuteReaderAsync(behavior, token);
                    if (fault == "after")
                    {
                        caller.Current = new OperationFixtureCaller(true).Current;
                    }
                    else
                    {
                        owner.Context.MarkRollbackOnly("fixture.recalled");
                    }

                    return reader;
                };
            }

            var result = await proposal.ApplyAsync(owner.Context);
            var expected = fault switch
            {
                "missing" => OperationExecutionDisposition.Incompatible,
                "rollback" => OperationExecutionDisposition.RollbackOnly,
                _ => OperationExecutionDisposition.Denied
            };
            Assert.AreEqual(expected, result.Execution.Disposition);
            Assert.IsNull(result.Receipt);
            Assert.IsTrue(owner.Context.IsRollbackOnly);
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await owner.CommitAsync()).Outcome);
            await CountsAsync(admin, 0, 0, 0, 0);
        }, boundary: true);
    }
}
