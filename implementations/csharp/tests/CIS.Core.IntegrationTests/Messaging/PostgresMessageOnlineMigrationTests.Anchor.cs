using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Persistence.PostgreSql;
using CIS.Tests.IntegrationTests.Infrastructure.Containers;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Messaging;

public sealed partial class PostgresMessageOnlineMigrationTests
{
    private const string AnchorStep = "online-expiry-anchor-lookup";

    /// <summary>A no-reply claim and its completion must not open the outbox, even on an already migrated store.</summary>
    /// <remarks>The preceding deployment provides a positive control for both the relation locks and the nested SQL counters.</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AnchorUpgradePreservesAppliedHistoryAndRemovesTheTwoUnneededReads(bool replaceBody)
    {
        await using OwnedPostgresService database = await OwnedPostgresService.CreateDedicatedAsync(statistics: true);
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(database: database);
        await fixture.SqlAsync("CREATE EXTENSION pg_stat_statements");
        await using MigrationLogin runtime = await MigrationLogin.CreateAsync(fixture);
        PostgreSqlMigrationModule current = PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, requireFeature: true);
        PostgreSqlMigrationModule previous = current with
        {
            Steps = current.Steps.TakeWhile(step => step.Id != AnchorStep).ToArray()
        };

        var oldPlan = new PostgreSqlMigrationPlan("messaging-before-anchor", [previous]);
        PostgreSqlMigrationResult old = await oldPlan.PrepareAsync(fixture.Source, runtime.Source);
        Assert.IsTrue(old.Succeeded, old.Detail);
        await VerifyUnanchoredReadsAsync(fixture, runtime, expectRead: true);

        var plan = new PostgreSqlMigrationPlan("messaging-anchor", [current]);
        PostgreSqlMigrationResult upgraded = await plan.PrepareAsync(fixture.Source, runtime.Source);
        Assert.IsTrue(upgraded.Succeeded, upgraded.Detail);
        CollectionAssert.IsSubsetOf(old.Modules.Single().Completed.ToArray(), upgraded.Modules.Single().Completed.ToArray());
        Assert.AreEqual(AnchorStep, upgraded.Modules.Single().Completed.Except(old.Modules.Single().Completed).Single().Id);
        Assert.AreEqual(2, await VersionAsync(fixture));
        await VerifyUnanchoredReadsAsync(fixture, runtime, expectRead: false);

        PostgreSqlMigrationResult repeated = await plan.PrepareAsync(fixture.Source, runtime.Source);
        Assert.IsTrue(repeated.Succeeded, repeated.Detail);
        CollectionAssert.AreEquivalent(upgraded.Modules.Single().Completed.ToArray(), repeated.Modules.Single().Completed.ToArray());

        string guard = fixture.Table("guard_finite_source_anchor");
        await fixture.SqlAsync(replaceBody
            ? $"""
                CREATE OR REPLACE FUNCTION {guard}() RETURNS trigger LANGUAGE plpgsql
                    SECURITY DEFINER SET search_path TO pg_catalog, pg_temp AS 'BEGIN RETURN NEW; END';
                """
            : $"ALTER FUNCTION {guard}() SECURITY INVOKER");

        var ordinary = new PostgreSqlMigrationPlan("messaging-ordinary", [PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema)]);
        foreach (PostgreSqlMigrationPlan target in new[] { plan, ordinary })
        {
            PostgreSqlMigrationResult drift = await target.ValidateAsync(runtime.Source);
            Assert.IsFalse(drift.Succeeded);
            StringAssert.Contains(drift.Detail!, "finite-source anchor guard");
        }
    }

    /// <summary>Both installation paths enforce actual receiver obligations and still allow ordinary anchors.</summary>
    /// <remarks>Exercise visible and hidden finite rows offline, plus the online owner policy. Only the test
    /// fixture adds a policy to an offline store. It cannot grant the runtime additional privileges.</remarks>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    public async Task OnlyAnEmptyAnchorPairSkipsFiniteSourceValidation(bool adoptOnline, bool hideOffline)
    {
        var binding = new MessageDeliveryExpiryBinding(Application, Environment, "Messaging", Route, new("country.updated", 1),
            new("country-window", 1, TimeSpan.FromMinutes(1)), "revision-one");
        await using OwnedPostgresService database = await OwnedPostgresService.CreateDedicatedAsync(statistics: true);
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [binding], database: database);
        await fixture.SqlAsync("CREATE EXTENSION pg_stat_statements");
        await using MigrationLogin runtime = await MigrationLogin.CreateAsync(fixture);
        MessageStageReceipt finite = await StageAnchorAsync(fixture, Route);
        MessageStageReceipt ordinary = await StageAnchorAsync(fixture, "OrdinaryEvents");
        MessageStageReceipt second = await StageAnchorAsync(fixture, "OrdinaryEvents");
        Assert.IsNotNull(finite.DeliveryExpiry);
        Assert.IsNull(ordinary.DeliveryExpiry);
        Assert.IsNull(second.DeliveryExpiry);

        if (adoptOnline)
        {
            var plan = new PostgreSqlMigrationPlan("messaging-adopt-anchor",
                [PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, requireFeature: true)]);
            PostgreSqlMigrationResult prepared = await plan.PrepareAsync(fixture.Source, runtime.Source);
            Assert.IsTrue(prepared.Succeeded, prepared.Detail);
            Assert.AreEqual(3, await VersionAsync(fixture));
        }
        else if (hideOffline)
        {
            await fixture.SqlAsync($"""
                ALTER TABLE {fixture.Table("outbox")} ENABLE ROW LEVEL SECURITY;
                CREATE POLICY ordinary_rows_only ON {fixture.Table("outbox")} USING (expiry_policy_id IS NULL);
                """);
        }

        await VerifyUnanchoredReadsAsync(fixture, runtime, expectRead: false);
        await using NpgsqlConnection connection = await runtime.Source.OpenConnectionAsync();
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand("SET LOCAL cis.messaging_ordinary_only = 'yes'", connection, transaction);
        await command.ExecuteNonQueryAsync();

        command.Parameters.AddWithValue("finite", finite.RecordId);
        command.Parameters.AddWithValue("ordinary", ordinary.RecordId);
        command.Parameters.AddWithValue("second", second.RecordId);
        command.Parameters.AddWithValue("absent", Guid.NewGuid());
        command.CommandText = $"SELECT EXISTS(SELECT 1 FROM {fixture.Table("outbox")} WHERE record_id=@finite)";
        Assert.AreEqual(!adoptOnline && !hideOffline, (bool)(await command.ExecuteScalarAsync())!);
        command.CommandText = $"SELECT count(*) FROM {fixture.Table("outbox")} WHERE record_id IN (@ordinary,@second)";
        Assert.AreEqual(2L, (long)(await command.ExecuteScalarAsync())!);

        string processing = fixture.Table("processing");
        string rejections = fixture.Table("rejections");
        string claim = $"""
            INSERT INTO {processing}
                (record_id,application,environment,subscription,message_id,digest,provenance,ordinal,handoff_id,reply_id)
            VALUES (gen_random_uuid(),'app','test','sub',gen_random_uuid(),decode(repeat('00',32),'hex'),'origin',1,
            """;
        string reject = $"""
            INSERT INTO {rejections}
                (record_id,application,environment,subscription,message_id,digest,safe_code,handoff_id,reply_id)
            VALUES (gen_random_uuid(),'app','test','sub',gen_random_uuid(),decode(repeat('00',32),'hex'),'denied',
            """;

        foreach (string statement in new[]
        {
            claim + "@ordinary,NULL)", claim + "NULL,@second)", claim + "@ordinary,@second)",
            reject + "@ordinary,NULL)", reject + "@ordinary,@second)"
        })
        {
            long before = await GuardCallsAsync(fixture);
            command.CommandText = statement;
            Assert.AreEqual(1, await command.ExecuteNonQueryAsync());
            Assert.AreEqual(before + 1, await GuardCallsAsync(fixture));
        }

        foreach (string statement in new[]
        {
            claim + "@absent,NULL)", claim + "NULL,@absent)",
            reject + "@absent,NULL)", reject + "@ordinary,@absent)"
        })
        {
            await transaction.SaveAsync("before_missing_reference");
            command.CommandText = statement;
            PostgresException absent = await Assert.ThrowsExactlyAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
            Assert.AreEqual(PostgresErrorCodes.ForeignKeyViolation, absent.SqlState);
            await transaction.RollbackAsync("before_missing_reference");
        }

        foreach (string sql in new[]
        {
            claim + "@finite,NULL)", claim + "NULL,@finite)", claim + "@finite,@ordinary)",
            claim + "@ordinary,@finite)", reject + "@finite,NULL)", reject + "@ordinary,@finite)", reject + "@finite,@ordinary)",
            $"UPDATE {processing} SET handoff_id=@finite", $"UPDATE {processing} SET handoff_id=NULL, reply_id=@finite",
            $"UPDATE {rejections} SET handoff_id=@finite", $"UPDATE {rejections} SET reply_id=@finite"
        })
        {
            await transaction.SaveAsync("before_reference");
            command.CommandText = sql;
            PostgresException denied = await Assert.ThrowsExactlyAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
            Assert.AreEqual(PostgresErrorCodes.RaiseException, denied.SqlState);
            Assert.AreEqual("CIS.Messaging finite source events cannot anchor receiver obligations", denied.MessageText);
            await transaction.RollbackAsync("before_reference");
        }

        // A rejection cannot take the unanchored processing path, even though it uses the same trigger.
        command.CommandText = reject + "NULL,NULL)";
        PostgresException missing = await Assert.ThrowsExactlyAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.AreEqual(PostgresErrorCodes.NotNullViolation, missing.SqlState);
        Assert.AreEqual("handoff_id", missing.ColumnName);
        await transaction.RollbackAsync();
    }

    /// <summary>Stage realistic finite and ordinary source records using the provider's original transaction.</summary>
    private static async Task<MessageStageReceipt> StageAnchorAsync(PostgresMessageFixture fixture, string route)
    {
        await using ILocalTransaction owner = await fixture.Factory.BeginAsync("Messaging");
        MessageStageReceipt receipt = await fixture.Store.StageAsync(owner.Context,
            PostgresMessageFixture.Outgoing(PostgresMessageFixture.Message(), route));
        Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        return receipt;
    }

    /// <summary>Count only nested finite-source probes in the dedicated database, including those executed by the owner.</summary>
    private static async Task<long> GuardCallsAsync(PostgresMessageFixture fixture)
    {
        await using var query = fixture.Source.CreateCommand("""
            SELECT COALESCE(sum(calls), 0)::bigint FROM pg_stat_statements
            WHERE NOT toplevel AND strpos(query, @schema) > 0
                AND strpos(query, 'outgoing.expiry_policy_id IS NOT NULL') > 0
            """);
        query.Parameters.AddWithValue("schema", fixture.Schema);
        return (long)(await query.ExecuteScalarAsync())!;
    }

    /// <summary>Check the real no-reply claim and completion, then isolate the two trigger events for lock inspection.</summary>
    /// <remarks>The full completion command independently binds a supplied reply. Only the direct writes below
    /// isolate the trigger's relation lock. Separate transactions keep the first write from masking the second.</remarks>
    private static async Task VerifyUnanchoredReadsAsync(PostgresMessageFixture fixture, MigrationLogin runtime, bool expectRead)
    {
        long baseline = await GuardCallsAsync(fixture);
        MessageProcessingAttempt attempt = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
        await using (ILocalTransaction owner = await runtime.Factory.BeginAsync("Messaging"))
        {
            MessageProcessingClaim claim = await fixture.Store.ClaimProcessingAsync(owner.Context, attempt);
            Assert.AreEqual(MessageClaimDisposition.Acquired, claim.Disposition);
            Assert.AreEqual(baseline + (expectRead ? 1 : 0), await GuardCallsAsync(fixture));

            Assert.IsTrue(await fixture.Store.CompleteProcessingAsync(owner.Context,
                new(attempt.Key, claim.Record!.Version, attempt.DeliveryOrdinal)));
            Assert.AreEqual(baseline + (expectRead ? 2 : 0), await GuardCallsAsync(fixture));
            Assert.AreEqual(TransactionOutcome.Committed, (await owner.CommitAsync()).Outcome);
        }

        await using NpgsqlConnection connection = await runtime.Source.OpenConnectionAsync();
        string processing = fixture.Table("processing");
        Guid record = Guid.NewGuid();
        foreach (string statement in new[]
        {
            $"""
            INSERT INTO {processing}(record_id,application,environment,subscription,message_id,digest,provenance,ordinal)
            VALUES (@record,'app','test','sub',gen_random_uuid(),decode(repeat('00',32),'hex'),'origin',1)
            """,
            $"UPDATE {processing} SET state=1,reply_id=NULL WHERE record_id=@record"
        })
        {
            long before = await GuardCallsAsync(fixture);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync();
            await using var command = new NpgsqlCommand(statement, connection, transaction);
            command.Parameters.AddWithValue("record", record);
            Assert.AreEqual(1, await command.ExecuteNonQueryAsync());
            Assert.AreEqual(before + (expectRead ? 1 : 0), await GuardCallsAsync(fixture));

            command.CommandText = """
                SELECT EXISTS(SELECT 1 FROM pg_locks WHERE pid=pg_backend_pid() AND granted
                    AND relation=to_regclass(@outbox) AND mode='AccessShareLock')
                """;
            command.Parameters.AddWithValue("outbox", fixture.Table("outbox"));
            Assert.AreEqual(expectRead, (bool)(await command.ExecuteScalarAsync())!);
            await transaction.CommitAsync();
        }
    }
}
