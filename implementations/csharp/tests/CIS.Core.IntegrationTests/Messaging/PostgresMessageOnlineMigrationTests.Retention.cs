using System.Globalization;
using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Persistence.PostgreSql;
using CIS.Tests.IntegrationTests.Infrastructure;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Messaging;

public sealed partial class PostgresMessageOnlineMigrationTests
{
    [TestMethod]
    [TestCategory("HistoricalRuntime")]
    public async Task EarlierActivatedOwnerUpgradeFencesDestructiveHistoricalAndOrdinaryRetention()
    {
        const long capacity = 1_000_000;
        TimeSpan horizon = TimeSpan.FromSeconds(1);
        var policy = new MessageRetentionPolicy(publishedPayloadRetention: horizon, inboxProtectionRetention: horizon,
            terminalRetention: horizon, supportedRedriveHorizon: horizon, maximumDeliveryAge: horizon);
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(policy, capacity);
        await using MigrationLogin legacy = await MigrationLogin.CreateAsync(fixture);
        await using MigrationLogin compatible = await MigrationLogin.CreateAsync(fixture);
        using var historical = new HistoricalMigrationFixture();
        await historical.BuildAsync();

        MessageProcessingAttempt terminal = PostgresMessageFixture.Attempt(PostgresMessageFixture.Message());
        MessageOutgoingRecord handoff = PostgresMessageFixture.Handoff(terminal, terminal: true);
        await using (ILocalTransaction original = await fixture.Factory.BeginAsync("Messaging"))
        {
            await fixture.Store.SecureDispositionAsync(original.Context,
                new(terminal, MessageProcessingDisposition.Terminal, handoff, "messaging.test_failure"));
            Assert.AreEqual(TransactionOutcome.Committed, (await original.CommitAsync()).Outcome);
        }
        await fixture.SqlAsync($"""
            UPDATE {fixture.Table("processing")} SET created_at=clock_timestamp()-INTERVAL '3 seconds',
                payload_expires=clock_timestamp()-INTERVAL '1 second', terminal_expires=clock_timestamp()-INTERVAL '1 second';
            """);
        RetentionWitness retained = await RetentionWitnessAsync(fixture, handoff.RecordId);
        Assert.AreEqual(2L * terminal.Message.Length, retained.RetainedBytes);
        Assert.AreEqual((short)0, retained.State);
        Assert.IsNotNull(retained.ProcessingEnvelope);
        Assert.IsNotNull(retained.OutboxEnvelope);

        await legacy.RetireAsync();
        var activation = new PostgreSqlMessagingExpiryActivation(Application, Environment, compatible.Name, [legacy.Name]);
        PostgreSqlMigrationModule current = PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, activation: activation);
        // Install the exact preceding step sequence and retain its original activation record.
        PostgreSqlMigrationModule prior = current with
        {
            Steps = current.Steps.TakeWhile(step => step.Id != "online-expiry-retention-gate").ToArray(),
            Verify = static (_, _) => Task.CompletedTask,
            Activate = async (context, token) =>
            {
                await PostgreSqlMigrationRoleFence.RequireRetiredAsync(context, compatible.Name, [legacy.Name], token);
                await using var command = context.Command($"""
                    INSERT INTO {fixture.Table("delivery_expiry_activation")}(application,environment,runtime_role)
                    SELECT @app,@environment,oid FROM pg_roles WHERE rolname=@role
                    """, ("app", Application), ("environment", Environment), ("role", compatible.Name));
                await command.ExecuteNonQueryAsync(token);
            }
        };
        PostgreSqlMigrationResult old = await new PostgreSqlMigrationPlan("messaging-pr25-gate", [prior])
            .PrepareAsync(fixture.Source, compatible.Source);
        Assert.IsTrue(old.Succeeded, old.Detail);
        Assert.AreEqual(7, old.Modules.Single().Completed.Count);
        Assert.IsTrue(old.Modules.Single().Completed.Any(step => step.Id == "online-expiry-owner-gate"));

        var ordinaryTarget = new PostgreSqlMigrationPlan("messaging-ordinary-contract", [PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema)]);
        PostgreSqlMigrationResult missingGate = await ordinaryTarget.ValidateAsync(compatible.Source);
        Assert.IsFalse(missingGate.Succeeded);
        StringAssert.Contains(missingGate.Detail!, "owner policy on processing");
        var enforcingTarget = new PostgreSqlMigrationPlan("messaging-enforcing-without-production",
            [PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, requireFeature: true)]);
        PostgreSqlMigrationResult upgraded = await enforcingTarget.PrepareAsync(fixture.Source, compatible.Source);
        Assert.IsTrue(upgraded.Succeeded, upgraded.Detail);
        CollectionAssert.IsSubsetOf(old.Modules.Single().Completed.ToArray(), upgraded.Modules.Single().Completed.ToArray());
        CollectionAssert.AreEquivalent(new[] { "online-expiry-retention-gate", "online-expiry-writer-fence", "outbox_delivery_expiry_recorded" },
            upgraded.Modules.Single().Completed.Except(old.Modules.Single().Completed).Select(step => step.Id).ToArray());
        Assert.IsTrue((await ordinaryTarget.ValidateAsync(compatible.Source)).Succeeded);

        var ordinary = new PostgreSqlMessagingStore(new()
        {
            Schema = fixture.Schema,
            Retention = policy,
            MaximumRetainedEnvelopeBytes = capacity
        });
        await using (ILocalTransaction maintenance = await compatible.Factory.BeginAsync("Messaging"))
        {
            PostgresException denied = await Assert.ThrowsExactlyAsync<PostgresException>(() => ordinary.MaintainAsync(maintenance.Context,
                new(Application, Environment, policy)));
            Assert.AreEqual("42501", denied.SqlState);
        }
        Assert.AreEqual(retained, await RetentionWitnessAsync(fixture, handoff.RecordId));
        await historical.RunAsync(compatible.ConnectionString, "messaging", "destructive-maintenance", fixture.Schema, Application,
            Environment, Route, capacity.ToString(CultureInfo.InvariantCulture));
        Assert.AreEqual(retained, await RetentionWitnessAsync(fixture, handoff.RecordId));

        await using (NpgsqlConnection direct = await compatible.Source.OpenConnectionAsync())
        await using (var probe = new NpgsqlCommand($"UPDATE {fixture.Table("processing")} SET envelope=NULL WHERE message_id=@id", direct))
        {
            probe.Parameters.AddWithValue("id", terminal.Key.MessageId);
            Assert.AreEqual(0, await probe.ExecuteNonQueryAsync());
        }
        var enforcing = new PostgreSqlMessagingStore(new()
        {
            Schema = fixture.Schema,
            EnforceDeliveryExpiry = true,
            Retention = policy,
            MaximumRetainedEnvelopeBytes = capacity
        });
        await using (ILocalTransaction maintenance = await compatible.Factory.BeginAsync("Messaging"))
        {
            MessageMaintenanceCounts result = await enforcing.MaintainAsync(maintenance.Context, new(Application, Environment, policy));
            Assert.AreEqual(0, result.PayloadsCleared);
            Assert.AreEqual(0, result.TerminalDeleted);
            Assert.AreEqual(TransactionOutcome.Committed, (await maintenance.CommitAsync()).Outcome);
        }
        Assert.AreEqual(retained, await RetentionWitnessAsync(fixture, handoff.RecordId));

        await fixture.SqlAsync($"ALTER TABLE {fixture.Table("processing")} DISABLE ROW LEVEL SECURITY");
        PostgreSqlMigrationResult drift = await ordinaryTarget.ValidateAsync(compatible.Source);
        Assert.IsFalse(drift.Succeeded);
        StringAssert.Contains(drift.Detail!, "owner policy on processing");
    }

    [TestMethod]
    [DataRow("reservation-default", "required column defaults")]
    [DataRow("handoff-index", "outbox_handoff_identity does not match")]
    [DataRow("storage-key", "base keys, foreign-key actions")]
    [DataRow("rejection-reference", "base keys, foreign-key actions")]
    public async Task MalformedLegacyContractIsRejectedBeforeItsAdoption(string defect, string detail)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync();
        await using MigrationLogin runtime = await MigrationLogin.CreateAsync(fixture);
        string outbox = fixture.Table("outbox");
        string mutation = defect switch
        {
            "reservation-default" => $"ALTER TABLE {outbox} ALTER COLUMN reservation_version DROP DEFAULT",
            "handoff-index" => $"""
                DROP INDEX {fixture.Table("outbox_handoff_identity")};
                CREATE INDEX outbox_handoff_identity ON {outbox}
                    (processing_application, processing_environment, subscription, original_message_id, purpose, generation, ordinal)
                    WHERE processing_application IS NOT NULL;
                """,
            "storage-key" => $"""
                ALTER TABLE {fixture.Table("storage_budget")} DROP CONSTRAINT storage_budget_pkey,
                    ADD PRIMARY KEY (application, environment, retained_bytes);
                """,
            "rejection-reference" => $"""
                ALTER TABLE {outbox} DROP CONSTRAINT outbox_rejection_id_fkey,
                    ADD FOREIGN KEY (rejection_id) REFERENCES {fixture.Table("rejections")}(record_id) ON DELETE CASCADE;
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(defect))
        };
        await fixture.SqlAsync(mutation);
        var plan = new PostgreSqlMigrationPlan("messaging-adoption", [PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema)]);
        PostgreSqlMigrationResult result = await plan.PrepareAsync(fixture.Source, runtime.Source);
        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Detail!, detail);

        await using NpgsqlConnection connection = await fixture.Source.OpenConnectionAsync();
        await using var absent = new NpgsqlCommand("SELECT to_regclass(@history) IS NULL", connection);
        absent.Parameters.AddWithValue("history", fixture.Table("cis_migration_history"));
        Assert.IsTrue((bool)(await absent.ExecuteScalarAsync())!);
    }

    private static async Task<RetentionWitness> RetentionWitnessAsync(PostgresMessageFixture fixture, Guid handoff)
    {
        await using NpgsqlConnection connection = await fixture.Source.OpenConnectionAsync();
        await using var command = new NpgsqlCommand($"""
            SELECT source.record_id,source.handoff_id,encode(source.envelope,'hex'),encode(outgoing.envelope,'hex'),
                outgoing.state,budget.retained_bytes
            FROM {fixture.Table("processing")} AS source
            JOIN {fixture.Table("outbox")} AS outgoing ON outgoing.record_id=source.handoff_id
                AND (outgoing.processing_application,outgoing.processing_environment,outgoing.subscription,outgoing.original_message_id)
                    = (source.application,source.environment,source.subscription,source.message_id)
            JOIN {fixture.Table("storage_budget")} AS budget
                ON budget.application=source.application AND budget.environment=source.environment
            WHERE source.handoff_id=@handoff
            """, connection);
        command.Parameters.AddWithValue("handoff", handoff);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        Assert.IsTrue(await reader.ReadAsync());
        return new(reader.GetGuid(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetInt16(4), reader.GetInt64(5));
    }

    private sealed record RetentionWitness(Guid Processing, Guid Handoff, string? ProcessingEnvelope, string? OutboxEnvelope, short State, long RetainedBytes);
}
