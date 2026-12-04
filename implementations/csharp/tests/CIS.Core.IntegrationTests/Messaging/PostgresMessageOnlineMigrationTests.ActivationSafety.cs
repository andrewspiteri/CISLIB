using CIS.Messaging;
using CIS.Messaging.PostgreSql;
using CIS.Persistence.PostgreSql;
using CIS.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Messaging;

public sealed partial class PostgresMessageOnlineMigrationTests
{
    [TestMethod]
    public async Task FreshActivationWaitsForAnAdmittedFirstWriteAndRechecksItsFootprint()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync();
        await using MigrationLogin legacy = await MigrationLogin.CreateAsync(fixture);
        await using MigrationLogin compatible = await MigrationLogin.CreateAsync(fixture);
        await PreparePhysicalExpiryAsync(fixture, compatible);

        var ordinary = new PostgreSqlMessagingStore(new()
        {
            Schema = fixture.Schema
        });
        await using ILocalTransaction first = await legacy.Factory.BeginAsync("Messaging");
        await ordinary.StageAsync(first.Context, PostgresMessageFixture.Outgoing(PostgresMessageFixture.Message()) with
        {
            Application = OtherApplication
        });
        var activation = new PostgreSqlMessagingExpiryActivation(OtherApplication, Environment, compatible.Name, []);
        var plan = new PostgreSqlMigrationPlan("messaging-first-writer",
            [PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, activation: activation)],
            new PostgreSqlMigrationOptions { LockTimeout = TimeSpan.FromMilliseconds(300) });
        Task<PostgreSqlMigrationResult> prepare = plan.PrepareAsync(fixture.Source, compatible.Source);
        await StageAsync(legacy, ordinary, Application);
        PostgreSqlMigrationResult waiting = await prepare;
        Assert.AreEqual(PostgreSqlMigrationOutcome.Blocked, waiting.Outcome);
        Assert.AreEqual("messaging/activation", waiting.Step);
        StringAssert.Contains(waiting.Detail!, "lock acquisition exceeded");

        Assert.AreEqual(TransactionOutcome.Committed, (await first.CommitAsync()).Outcome);
        PostgreSqlMigrationResult existing = await plan.PrepareAsync(fixture.Source, compatible.Source);
        Assert.IsFalse(existing.Succeeded);
        StringAssert.Contains(existing.Detail!, "existing footprint");
    }

    [TestMethod]
    public async Task ABlockedFirstWriterCannotEnterFromItsEarlierSnapshotAfterActivationCommits()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync();
        await using MigrationLogin legacy = await MigrationLogin.CreateAsync(fixture);
        await using MigrationLogin compatible = await MigrationLogin.CreateAsync(fixture);
        await PreparePhysicalExpiryAsync(fixture, compatible);

        var activation = new PostgreSqlMessagingExpiryActivation(OtherApplication, Environment, compatible.Name, []);
        PostgreSqlMigrationModule module = PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, activation: activation);
        var bound = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        PostgreSqlMigrationModule paused = module with
        {
            Activate = async (context, token) =>
            {
                await module.Activate!(context, token);
                bound.TrySetResult();
                await release.Task.WaitAsync(token);
            }
        };
        var plan = new PostgreSqlMigrationPlan("messaging-fresh-writer-queued", [paused]);
        await using ILocalTransaction writer = await legacy.Factory.BeginAsync("Messaging");
        int backend = await fixture.BackendAsync(writer.Context);
        var ordinary = new PostgreSqlMessagingStore(new()
        {
            Schema = fixture.Schema
        });
        Task<PostgreSqlMigrationResult> prepare = plan.PrepareAsync(fixture.Source, compatible.Source);
        Task<PostgresException>? denied = null;
        try
        {
            await bound.Task.WaitAsync(TimeSpan.FromSeconds(10));
            denied = Assert.ThrowsExactlyAsync<PostgresException>(() => ordinary.StageAsync(writer.Context,
                PostgresMessageFixture.Outgoing(PostgresMessageFixture.Message()) with
                {
                    Application = OtherApplication
                }));
            await fixture.WaitForLockAsync(backend);
        }
        finally
        {
            release.TrySetResult();
            if (denied is not null)
            {
                await Task.WhenAll(prepare, denied);
            }
            else
            {
                await prepare;
            }
        }

        PostgreSqlMigrationResult activated = await prepare;
        Assert.IsTrue(activated.Succeeded, activated.Detail);
        PostgresException rejection = await denied!;
        Assert.AreEqual("42501", rejection.SqlState);
        StringAssert.Contains(rejection.MessageText, "cannot write the activated Messaging owner");
        var enforcing = new PostgreSqlMessagingStore(new()
        {
            Schema = fixture.Schema,
            EnforceDeliveryExpiry = true
        });
        await StageAsync(compatible, enforcing, OtherApplication);
    }

    [TestMethod]
    public async Task CompletedActivationRejectsRegainedAccessAndRepeatsAfterRetiredLoginIsRemoved()
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync();
        await using MigrationLogin legacy = await MigrationLogin.CreateAsync(fixture);
        await using MigrationLogin compatible = await MigrationLogin.CreateAsync(fixture);
        await legacy.RetireAsync();
        var activation = new PostgreSqlMessagingExpiryActivation(Application, Environment, compatible.Name, [legacy.Name]);
        var plan = new PostgreSqlMigrationPlan("messaging-retry-after-retirement",
            [PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, activation: activation)]);
        PostgreSqlMigrationResult first = await plan.PrepareAsync(fixture.Source, compatible.Source);
        Assert.IsTrue(first.Succeeded, first.Detail);

        await fixture.SqlAsync($"GRANT USAGE ON SCHEMA \"{fixture.Schema}\" TO {legacy.Name}");
        PostgreSqlMigrationResult unsafeRetry = await plan.PrepareAsync(fixture.Source, compatible.Source);
        Assert.IsFalse(unsafeRetry.Succeeded);
        StringAssert.Contains(unsafeRetry.Detail!, "still has access or unsettled work");

        await legacy.RetireAsync();
        await legacy.RemoveAsync();
        PostgreSqlMigrationResult retry = await plan.PrepareAsync(fixture.Source, compatible.Source);
        Assert.IsTrue(retry.Succeeded, retry.Detail);
    }

    [TestMethod]
    [DataRow("weak-check", "expiry check definitions")]
    [DataRow("unvalidated-check", "expiry check definitions")]
    [DataRow("filtered-outbox-trigger", "expiry guard trigger definitions")]
    [DataRow("weakened-anchor-trigger", "expiry guard trigger definitions")]
    public async Task AlteredOfflineExpiryInvariantsAreRejectedBeforeAdoption(string defect, string detail)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true);
        await using MigrationLogin compatible = await MigrationLogin.CreateAsync(fixture);
        string outbox = fixture.Table("outbox");
        string processing = fixture.Table("processing");
        string change = defect switch
        {
            "weak-check" => $"ALTER TABLE {outbox} DROP CONSTRAINT outbox_expiry_policy_v3, ADD CONSTRAINT outbox_expiry_policy_v3 CHECK (true)",
            "unvalidated-check" => $"""
                ALTER TABLE {outbox} DROP CONSTRAINT outbox_state_v3,
                    ADD CONSTRAINT outbox_state_v3 CHECK (state BETWEEN 0 AND 4 AND (state<>4 OR expiry_recorded_at IS NOT NULL)) NOT VALID;
                """,
            "filtered-outbox-trigger" => $"""
                DROP TRIGGER outbox_expiry_immutability ON {outbox};
                CREATE TRIGGER outbox_expiry_immutability BEFORE UPDATE OF safe_code ON {outbox}
                    FOR EACH ROW EXECUTE FUNCTION {fixture.Table("guard_outbox_expiry")}();
                """,
            "weakened-anchor-trigger" => $"""
                DROP TRIGGER processing_finite_source_anchor ON {processing};
                CREATE TRIGGER processing_finite_source_anchor BEFORE INSERT OR UPDATE OF handoff_id ON {processing}
                    FOR EACH ROW EXECUTE FUNCTION {fixture.Table("guard_finite_source_anchor")}();
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(defect))
        };
        await fixture.SqlAsync(change);
        var plan = new PostgreSqlMigrationPlan("messaging-offline-expiry-adoption",
            [PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, requireFeature: true)]);
        PostgreSqlMigrationResult result = await plan.PrepareAsync(fixture.Source, compatible.Source);
        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Detail!, detail);

        await using NpgsqlConnection connection = await fixture.Source.OpenConnectionAsync();
        await using var absent = new NpgsqlCommand("SELECT to_regclass(@history) IS NULL", connection);
        absent.Parameters.AddWithValue("history", fixture.Table("cis_migration_history"));
        Assert.IsTrue((bool)(await absent.ExecuteScalarAsync())!);
    }

    [TestMethod]
    [DataRow("access-body")]
    [DataRow("binding-body")]
    [DataRow("search-path")]
    [DataRow("routine-owner")]
    [DataRow("force-ledger-security")]
    public async Task EarlierCompatibleReadinessRejectsDriftInActiveMessagingOwnerRoutines(string drift)
    {
        await using PostgresMessageFixture fixture = await PostgresMessageFixture.CreateAsync();
        await using MigrationLogin compatible = await MigrationLogin.CreateAsync(fixture);
        var activation = new PostgreSqlMessagingExpiryActivation(OtherApplication, Environment, compatible.Name, []);
        var selected = new PostgreSqlMigrationPlan("messaging-owner-activation",
            [PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, activation: activation)]);
        PostgreSqlMigrationResult activated = await selected.PrepareAsync(fixture.Source, compatible.Source);
        Assert.IsTrue(activated.Succeeded, activated.Detail);
        var enforcing = new PostgreSqlMessagingStore(new()
        {
            Schema = fixture.Schema,
            EnforceDeliveryExpiry = true
        });
        await StageAsync(compatible, enforcing, OtherApplication);

        var earlier = new PostgreSqlMigrationPlan("messaging-earlier-compatible", [PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema)]);
        PostgreSqlMigrationResult healthy = await earlier.ValidateAsync(compatible.Source);
        Assert.IsTrue(healthy.Succeeded, healthy.Detail);

        string access = fixture.Table("permits_expiry_owner");
        await fixture.SqlAsync(drift switch
        {
            "access-body" => $"""
                CREATE OR REPLACE FUNCTION {access}(owner_application text, owner_environment text, finite boolean)
                RETURNS boolean LANGUAGE sql STABLE SECURITY DEFINER SET search_path TO pg_catalog, pg_temp AS 'SELECT false';
                """,
            "binding-body" => $"""
                CREATE OR REPLACE FUNCTION {fixture.Table("expiry_owner_matches_role")}(owner_application text,
                    owner_environment text, expected_role text)
                RETURNS boolean LANGUAGE sql STABLE SECURITY DEFINER SET search_path TO pg_catalog, pg_temp AS 'SELECT false';
                """,
            "search-path" => $"ALTER FUNCTION {access}(text,text,boolean) SET search_path TO pg_catalog",
            "routine-owner" => $"ALTER FUNCTION {access}(text,text,boolean) OWNER TO {compatible.Name}",
            "force-ledger-security" => $"ALTER TABLE {fixture.Table("delivery_expiry_activation")} FORCE ROW LEVEL SECURITY",
            _ => throw new ArgumentOutOfRangeException(nameof(drift))
        });

        PostgreSqlMigrationResult malformed = await earlier.ValidateAsync(compatible.Source);
        if (drift == "routine-owner")
        {
            await fixture.SqlAsync($"ALTER FUNCTION {access}(text,text,boolean) OWNER TO CURRENT_USER");
        }
        Assert.IsFalse(malformed.Succeeded);
        StringAssert.Contains(malformed.Detail!, "owner activation routines or ledger security");
    }

    private static async Task PreparePhysicalExpiryAsync(PostgresMessageFixture fixture, MigrationLogin runtime)
    {
        var layout = new PostgreSqlMigrationPlan("messaging-physical-expiry",
            [PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, requireFeature: true)]);
        PostgreSqlMigrationResult prepared = await layout.PrepareAsync(fixture.Source, runtime.Source);
        Assert.IsTrue(prepared.Succeeded, prepared.Detail);
    }
}
