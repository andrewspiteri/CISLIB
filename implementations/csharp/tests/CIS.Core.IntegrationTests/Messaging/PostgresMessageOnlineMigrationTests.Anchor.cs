using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Persistence.PostgreSql;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Messaging;

public sealed partial class PostgresMessageOnlineMigrationTests
{
    private const string AnchorStep = "online-expiry-anchor-lookup";

    /// <summary>A no-reply claim and its completion must not open the outbox, even on an already migrated store.</summary>
    /// <remarks>The preceding deployment provides the positive control for the relation lock measurement.</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AnchorUpgradePreservesAppliedHistoryAndRemovesTheTwoUnneededReads(bool replaceBody)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync();
        await using MigrationLogin runtime = await MigrationLogin.CreateAsync(fixture);
        PostgreSqlMigrationModule current = PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, requireFeature: true);
        PostgreSqlMigrationModule previous = current with
        {
            Steps = current.Steps.TakeWhile(step => step.Id != AnchorStep).ToArray()
        };

        var oldPlan = new PostgreSqlMigrationPlan("messaging-before-anchor", [previous]);
        PostgreSqlMigrationResult old = await oldPlan.PrepareAsync(fixture.Source, runtime.Source);
        Assert.IsTrue(old.Succeeded, old.Detail);
        await VerifyUnanchoredReadsAsync(fixture, runtime.Source, expectRead: true);

        var plan = new PostgreSqlMigrationPlan("messaging-anchor", [current]);
        PostgreSqlMigrationResult upgraded = await plan.PrepareAsync(fixture.Source, runtime.Source);
        Assert.IsTrue(upgraded.Succeeded, upgraded.Detail);
        CollectionAssert.IsSubsetOf(old.Modules.Single().Completed.ToArray(), upgraded.Modules.Single().Completed.ToArray());
        Assert.AreEqual(AnchorStep, upgraded.Modules.Single().Completed.Except(old.Modules.Single().Completed).Single().Id);
        Assert.AreEqual(2, await VersionAsync(fixture));
        await VerifyUnanchoredReadsAsync(fixture, runtime.Source, expectRead: false);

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
    /// <remarks>In the online case the runtime cannot read the finite row. The trigger must still reject it.</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OnlyAnEmptyAnchorPairSkipsFiniteSourceValidation(bool adoptOnline)
    {
        var binding = new MessageDeliveryExpiryBinding(Application, Environment, "Messaging", Route, new("country.updated", 1),
            new("country-window", 1, TimeSpan.FromMinutes(1)), "revision-one");
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true,
            expiryBindings: [binding]);
        await using MigrationLogin runtime = await MigrationLogin.CreateAsync(fixture);
        MessageStageReceipt finite = await StageAnchorAsync(fixture, Route);
        MessageStageReceipt ordinary = await StageAnchorAsync(fixture, "OrdinaryEvents");
        Assert.IsNotNull(finite.DeliveryExpiry);
        Assert.IsNull(ordinary.DeliveryExpiry);

        if (adoptOnline)
        {
            var plan = new PostgreSqlMigrationPlan("messaging-adopt-anchor",
                [PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, requireFeature: true)]);
            PostgreSqlMigrationResult prepared = await plan.PrepareAsync(fixture.Source, runtime.Source);
            Assert.IsTrue(prepared.Succeeded, prepared.Detail);
            Assert.AreEqual(3, await VersionAsync(fixture));
        }

        await VerifyUnanchoredReadsAsync(fixture, runtime.Source, expectRead: false);
        await using NpgsqlConnection connection = await runtime.Source.OpenConnectionAsync();
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand("SET LOCAL cis.messaging_ordinary_only = 'yes'", connection, transaction);
        await command.ExecuteNonQueryAsync();

        command.Parameters.AddWithValue("finite", finite.RecordId);
        command.Parameters.AddWithValue("ordinary", ordinary.RecordId);
        command.CommandText = $"SELECT EXISTS(SELECT 1 FROM {fixture.Table("outbox")} WHERE record_id=@finite)";
        Assert.AreEqual(!adoptOnline, (bool)(await command.ExecuteScalarAsync())!);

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

        command.CommandText = claim + "@ordinary,NULL)";
        Assert.AreEqual(1, await command.ExecuteNonQueryAsync());
        command.CommandText = reject + "@ordinary,NULL)";
        Assert.AreEqual(1, await command.ExecuteNonQueryAsync());

        foreach (string sql in new[]
        {
            claim + "@finite,NULL)", claim + "NULL,@finite)", claim + "@finite,@ordinary)",
            reject + "@finite,NULL)", reject + "@ordinary,@finite)",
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

    /// <summary>Check for the SELECT lock in two independent transactions so the first read cannot mask the second.</summary>
    private static async Task VerifyUnanchoredReadsAsync(PostgresMessageFixture fixture, NpgsqlDataSource runtime, bool expectRead)
    {
        await using NpgsqlConnection connection = await runtime.OpenConnectionAsync();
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
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync();
            await using var command = new NpgsqlCommand(statement, connection, transaction);
            command.Parameters.AddWithValue("record", record);
            Assert.AreEqual(1, await command.ExecuteNonQueryAsync());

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
