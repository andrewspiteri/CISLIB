using CIS.Messaging.PostgreSql;
using CIS.Persistence.PostgreSql;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.IntegrationTests.Messaging;

public sealed partial class PostgresMessageOnlineMigrationTests
{
    /// <summary>Never promote a modified offline function to owner execution when preparing an existing v3 store.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OfflineAnchorAdoptionRecognizesTheHistoricalInvokerOnlyBeforeOwnerPreparation(bool changed)
    {
        await using var fixture = await PostgresMessageFixture.CreateAsync(deliveryExpirySchema: true);
        await using var runtime = await MigrationLogin.CreateAsync(fixture);
        string guard = fixture.Table("guard_finite_source_anchor");
        if (changed)
        {
            await fixture.SqlAsync($"""
                CREATE OR REPLACE FUNCTION {guard}() RETURNS trigger LANGUAGE plpgsql
                    SECURITY INVOKER AS 'BEGIN RETURN NEW; END';
                """);
        }
        else
        {
            // The previously shipped offline short circuit used the invoker's rights and search path.
            await fixture.SqlAsync($"ALTER FUNCTION {guard}() SECURITY INVOKER; ALTER FUNCTION {guard}() RESET ALL");
        }

        var plan = new PostgreSqlMigrationPlan("messaging-offline-anchor",
            [PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, requireFeature: true)]);
        var result = await plan.PrepareAsync(fixture.Source, runtime.Source);
        Assert.AreEqual(!changed, result.Succeeded, result.Detail);
        if (changed)
        {
            StringAssert.Contains(result.Detail!, "finite-source anchor guard");
        }

        await using var command = fixture.Source.CreateCommand("""
            SELECT prosecdef AND proconfig=ARRAY['search_path=pg_catalog, pg_temp']
                AND to_regclass(@history) IS NOT NULL FROM pg_proc WHERE oid=to_regprocedure(@guard)
            """);
        command.Parameters.AddWithValue("guard", guard + "()");
        command.Parameters.AddWithValue("history", fixture.Table("cis_migration_history"));
        Assert.AreEqual(!changed, await command.ExecuteScalarAsync() is true);
        if (changed)
        {
            command.CommandText = "SELECT NOT prosecdef AND to_regclass(@history) IS NULL FROM pg_proc WHERE oid=to_regprocedure(@guard)";
            Assert.IsTrue(await command.ExecuteScalarAsync() is true);
        }
    }

    /// <summary>A pending feature must not overwrite drift in a deployed owner gate.</summary>
    /// <remarks>Test before the appended step runs. Validation of the replacement alone would hide the damage.</remarks>
    [TestMethod]
    [DataRow("body")]
    [DataRow("identity")]
    [DataRow("path")]
    [DataRow("binding")]
    public async Task AnchorPreparationRefusesAnUnrecognizedPredecessor(string change)
    {
        await using var fixture = await PostgresMessageFixture.CreateAsync();
        await using var runtime = await MigrationLogin.CreateAsync(fixture);
        var module = await InstallBeforeAnchorAsync(fixture, runtime);
        string guard = fixture.Table("guard_finite_source_anchor");
        await fixture.SqlAsync(change switch
        {
            "body" => $"""
                CREATE OR REPLACE FUNCTION {guard}() RETURNS trigger LANGUAGE plpgsql
                    SECURITY DEFINER SET search_path TO pg_catalog, pg_temp AS 'BEGIN RETURN NEW; END';
                """,
            "identity" => $"ALTER FUNCTION {guard}() SECURITY INVOKER",
            "path" => $"ALTER FUNCTION {guard}() SET search_path TO public",
            "binding" => $"ALTER TABLE {fixture.Table("processing")} DISABLE TRIGGER processing_finite_source_anchor",
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        });

        var plan = new PostgreSqlMigrationPlan("messaging-anchor-refusal", [module]);
        foreach (int attempt in new[] { 1, 2 })
        {
            PostgreSqlMigrationResult refused = await plan.PrepareAsync(fixture.Source, runtime.Source);
            Assert.IsFalse(refused.Succeeded, $"Preparation {attempt} accepted a modified guard.");
            StringAssert.Contains(refused.Detail!, change == "binding" ? "trigger definitions" : "finite-source anchor guard");
            Assert.IsFalse(refused.Modules.Single().Completed.Any(step => step.Id == AnchorStep));
        }
    }

    /// <summary>Interrupt after replacing the function, before verification and recording. A retry applies exactly once.</summary>
    [TestMethod]
    public async Task InterruptedAnchorPreparationRestoresThePredecessorAndCanResume()
    {
        await using var fixture = await PostgresMessageFixture.CreateAsync();
        await using var runtime = await MigrationLogin.CreateAsync(fixture);
        var module = await InstallBeforeAnchorAsync(fixture, runtime);
        var step = module.Steps.Single(item => item.Id == AnchorStep);
        bool applied = false;
        var interruption = step with
        {
            Apply = async (context, token) =>
            {
                await step.Apply(context, token);
                applied = true;
                throw new InvalidOperationException("Injected failure inside the migration transaction.");
            }
        };
        var broken = module with
        {
            Steps = module.Steps.Select(item => item == step ? interruption : item).ToArray()
        };
        var interrupted = new PostgreSqlMigrationPlan("messaging-anchor-interrupted", [broken]);
        var failure = await interrupted.PrepareAsync(fixture.Source, runtime.Source);
        Assert.IsTrue(applied);
        Assert.IsFalse(failure.Succeeded);
        Assert.IsFalse(failure.Modules.Single().Completed.Any(item => item.Id == AnchorStep));

        await using var check = fixture.Source.CreateCommand("""
            SELECT strpos(prosrc, 'NEW.handoff_id IS NULL AND NEW.reply_id IS NULL') = 0
            FROM pg_proc WHERE oid=to_regprocedure(@guard)
            """);
        check.Parameters.AddWithValue("guard", fixture.Table("guard_finite_source_anchor") + "()");
        Assert.IsTrue(await check.ExecuteScalarAsync() is true);

        var retry = new PostgreSqlMigrationPlan("messaging-anchor-retry", [module]);
        var result = await retry.PrepareAsync(fixture.Source, runtime.Source);
        Assert.IsTrue(result.Succeeded, result.Detail);
        Assert.AreEqual(1, result.Modules.Single().Completed.Count(item => item.Id == AnchorStep));
        Assert.IsTrue((await retry.ValidateAsync(runtime.Source)).Succeeded);
    }

    /// <summary>Retain the actual earlier step resources and checksums, excluding only the new feature.</summary>
    private static async Task<PostgreSqlMigrationModule> InstallBeforeAnchorAsync(PostgresMessageFixture fixture, MigrationLogin runtime)
    {
        var current = PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, requireFeature: true);
        var previous = current with
        {
            Steps = current.Steps.TakeWhile(step => step.Id != AnchorStep).ToArray()
        };
        var plan = new PostgreSqlMigrationPlan("messaging-before-anchor", [previous]);
        var result = await plan.PrepareAsync(fixture.Source, runtime.Source);
        Assert.IsTrue(result.Succeeded, result.Detail);
        return current;
    }
}
