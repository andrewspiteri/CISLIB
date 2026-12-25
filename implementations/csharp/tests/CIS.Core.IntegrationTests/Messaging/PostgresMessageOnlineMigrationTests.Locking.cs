using CIS.Messaging.PostgreSql;
using CIS.Persistence.PostgreSql;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace CIS.Tests.IntegrationTests.Messaging;

public sealed partial class PostgresMessageOnlineMigrationTests
{
    [TestMethod]
    [DataRow("online-expiry-expand", "outbox", "storage_budget")]
    [DataRow("online-expiry-expand", "processing", "outbox")]
    [DataRow("online-expiry-retention-gate", "storage_budget", "processing")]
    public async Task ExpirySchemaChangeLetsAnAdmittedWriterFinishInReverseRelationOrder(
        string step, string held, string next)
    {
        await using var fixture = await PostgresMessageFixture.CreateAsync();
        await using var runtime = await MigrationLogin.CreateAsync(fixture);
        var module = PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, requireFeature: true);

        await using var writer = await runtime.Source.OpenConnectionAsync();
        await using var transaction = await writer.BeginTransactionAsync();
        await using var command = writer.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"LOCK TABLE {fixture.Table(held)} IN ROW EXCLUSIVE MODE";
        var admitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var selected = module.Steps.Single(item => item.Id == step);
        var observed = selected with
        {
            Apply = async (context, token) =>
            {
                await command.ExecuteNonQueryAsync(token);
                admitted.SetResult();
                await selected.Apply(context, token);
            }
        };
        var instrumented = module with
        {
            Steps = module.Steps.Select(item => item == selected ? observed : item).ToArray()
        };
        var plan = new PostgreSqlMigrationPlan("overlap", [instrumented], new()
        {
            LockTimeout = TimeSpan.FromSeconds(5)
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var pending = plan.PrepareAsync(fixture.Source, runtime.Source, limit.Token);
        bool committed = false;
        try
        {
            await Task.WhenAny(admitted.Task, pending).WaitAsync(limit.Token);
            await WaitForDdlAdmissionAsync(fixture, writer.ProcessID, pending, limit.Token);
            command.CommandText = $"LOCK TABLE {fixture.Table(next)} IN ROW EXCLUSIVE MODE";
            await command.ExecuteNonQueryAsync(limit.Token);
            await transaction.CommitAsync(limit.Token);
            committed = true;
        }
        finally
        {
            if (!committed)
            {
                await transaction.RollbackAsync();
            }
            await pending;
        }

        var result = await pending;
        Assert.IsTrue(result.Succeeded, $"{result.Step} {result.Detail}");
        Assert.IsTrue((await plan.ValidateAsync(runtime.Source)).Succeeded);
        CollectionAssert.AreEqual(module.Steps.Select(item => item.Id).Prepend(module.Installation.Id).Order().ToArray(),
            result.Modules.Single().Completed.Select(item => item.Id).Order().ToArray());
    }

    private static async Task WaitForDdlAdmissionAsync(PostgresMessageFixture fixture, int writer,
        Task<PostgreSqlMigrationResult> pending, CancellationToken token)
    {
        await using var observer = await fixture.Source.OpenConnectionAsync(token);
        await using var command = observer.CreateCommand();
        command.CommandText = """
            SELECT EXISTS (
                SELECT FROM pg_stat_activity WHERE application_name=@name AND state='active'
                    AND pid<>pg_backend_pid() AND pid<>@writer
                    AND (wait_event='PgSleep' OR @writer=ANY(pg_blocking_pids(pid))))
            """;
        command.Parameters.AddWithValue("name", fixture.Schema);
        command.Parameters.AddWithValue("writer", writer);
        while (!pending.IsCompleted)
        {
            if (await command.ExecuteScalarAsync(token) is true)
            {
                return;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(5), token);
        }

        var early = await pending;
        Assert.Fail($"The migration settled before contending for the held relation. {early.Step} {early.Detail}");
    }

    [TestMethod]
    public async Task ExpiryLockDeadlineLeavesNoPartialSchemaOrHistoryAndCanResume()
    {
        await using var fixture = await PostgresMessageFixture.CreateAsync();
        await using var runtime = await MigrationLogin.CreateAsync(fixture);
        var module = PostgreSqlMessagingSchema.GetMigrationModule(fixture.Schema, requireFeature: true);
        var plan = new PostgreSqlMigrationPlan("bounded", [module], new()
        {
            LockTimeout = TimeSpan.FromMilliseconds(200)
        });
        await using var writer = await runtime.Source.OpenConnectionAsync();
        await using var transaction = await writer.BeginTransactionAsync();
        await using var command = writer.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"LOCK TABLE {fixture.Table("processing")} IN ROW EXCLUSIVE MODE";
        await command.ExecuteNonQueryAsync();

        var blocked = await plan.PrepareAsync(fixture.Source, runtime.Source);
        Assert.AreEqual(PostgreSqlMigrationOutcome.Blocked, blocked.Outcome);
        Assert.AreEqual("messaging/online-expiry-expand", blocked.Step);
        StringAssert.Contains(blocked.Detail, "lock acquisition");
        Assert.IsTrue(blocked.Modules.Single().Pending.Contains("online-expiry-expand"));

        command.CommandText = $"""
            SELECT count(*) FROM pg_catalog.pg_attribute
            WHERE (attrelid='{fixture.Table("storage_budget")}'::regclass AND attname='last_expiry_maintenance_at')
               OR (attrelid='{fixture.Table("outbox")}'::regclass AND attname='expiry_policy_id')
            """;
        Assert.AreEqual(0L, await command.ExecuteScalarAsync());
        await transaction.RollbackAsync();
        var resumed = await plan.PrepareAsync(fixture.Source, runtime.Source);
        Assert.IsTrue(resumed.Succeeded, resumed.Detail);
        Assert.IsTrue((await plan.ValidateAsync(runtime.Source)).Succeeded);
    }
}
