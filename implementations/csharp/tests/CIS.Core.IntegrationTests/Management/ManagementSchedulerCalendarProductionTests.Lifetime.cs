using CIS.Management;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Scheduler;
using CIS.Security.Hosting;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using Microsoft.Extensions.DependencyInjection;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerCalendarProductionTests
{
    [TestMethod]
    public async Task NativeHealthyReplicaDoesNotInventAGapButRealAllProducerGapAppliesSkipToOneMissedInstant()
    {
        CalendarSetup setup = await CalendarSetupAsync("skip", dueAfterSeconds: 30, automaticWakeups: true);
        await using ManagementHostFixture fixture = setup.Fixture;
        await CalendarProduce(setup, 0);
        string due = await CalendarScalarText(fixture, "SELECT next_due_utc::text FROM {schema}.scheduler_calendar");
        await fixture.StartReplicaAsync(selectSecurity: CalendarSecurity);
        IServiceProvider newlyStarted = setup.Roots[^1];
        await newlyStarted.GetRequiredService<ManagementSchedulerCalendarRuntime>().DisposeAsync();
        await using (SecurityHostContextScope fresh = await CalendarScope(newlyStarted, fixture, "calendar-owner"))
        {
            Assert.AreEqual(200, (await fresh.Services.GetRequiredService<ManagementSchedulerService>()
                .ProduceCalendarAsync(new(setup.SourceApplicationId, setup.TriggerId), CancellationToken.None)).Status);
        }
        Assert.AreEqual(due, await CalendarScalarText(fixture, "SELECT next_due_utc::text FROM {schema}.scheduler_calendar"));
        Assert.AreEqual(0L, await CalendarCount(fixture, "scheduler_event"));
        // Every actual producing host is stopped and joined. The PostgreSQL authority is
        // left running; no supplied clock or SQL timestamp mutation manufactures the gap.
        await fixture.StopReplicasAsync();
        using (var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)))
        {
            while (true)
            {
                await using var command = fixture.Source.CreateCommand($"SELECT clock_timestamp()-last_scan_utc > (@seconds * interval '1 second') FROM \"{fixture.Options.Persistence.Schema}\".scheduler_calendar");
                command.Parameters.AddWithValue("seconds", ManagementSchedulerCalendarEvaluator.MaximumHealthyScanGap.TotalSeconds + 0.2);
                if ((bool)(await command.ExecuteScalarAsync(deadline.Token))!)
                {
                    break;
                }
                await Task.Delay(TimeSpan.FromSeconds(1), deadline.Token);
            }
        }
        await fixture.StartReplicaAsync(selectSecurity: CalendarSecurity);
        IServiceProvider resumed = setup.Roots[^1];
        await resumed.GetRequiredService<ManagementSchedulerCalendarRuntime>().DisposeAsync();
        await using (SecurityHostContextScope producer = await CalendarScope(resumed, fixture, "calendar-owner"))
        {
            ManagementSchedulerResponse result = await producer.Services.GetRequiredService<ManagementSchedulerService>()
                .ProduceCalendarAsync(new(setup.SourceApplicationId, setup.TriggerId), CancellationToken.None);
            Assert.AreEqual(200, result.Status, result.Code);
        }
        Assert.AreEqual(0L, await CalendarCount(fixture, "scheduler_event"));
        await using var next = fixture.Source.CreateCommand($"SELECT next_due_utc>clock_timestamp(),resumed FROM \"{fixture.Options.Persistence.Schema}\".scheduler_calendar");
        await using var reader = await next.ExecuteReaderAsync();
        Assert.IsTrue(await reader.ReadAsync());
        Assert.IsTrue(reader.GetBoolean(0));
        Assert.IsFalse(reader.GetBoolean(1));
    }

    [TestMethod]
    public async Task NativeCalendarHeartbeatReallyScansAndItsActualOwnedSqlWorkJoinsBeforeDependenciesClose()
    {
        CalendarSetup setup = await CalendarSetupAsync(dueAfterSeconds: 3600, automaticWakeups: true);
        await using ManagementHostFixture fixture = setup.Fixture;
        Dictionary<string, DateTime> before = await CalendarScans(fixture);
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
        {
            while ((await CalendarScans(fixture))[setup.TriggerId] == before[setup.TriggerId])
            {
                await Task.Delay(20, deadline.Token);
            }
        }
        Assert.AreEqual(0L, await CalendarCount(fixture, "scheduler_event"));
        await using ILocalTransaction held = await fixture.Transactions.BeginAsync("management");
        await held.Context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"SELECT catalog_id FROM \"{fixture.Options.Persistence.Schema}\".scheduler_catalog WHERE singleton FOR UPDATE";
            await command.ExecuteScalarAsync(token);
        });
        Task[]? drains = null;
        try
        {
            await CalendarBlockedWriters(fixture, [], 2);
            drains = setup.Roots.Select(root => root.GetRequiredService<ManagementSchedulerCalendarRuntime>().DisposeAsync().AsTask()).ToArray();
            // Cooperative cancellation may join the waiting native commands promptly. A
            // blocked native callback must still finish before owner disposal returns.
            await Task.WhenAny(Task.WhenAll(drains), Task.Delay(100));
        }
        finally
        {
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await held.RollbackAsync()).Outcome);
            if (drains is not null)
            {
                await Task.WhenAll(drains);
            }
        }
        await using (var waiting = fixture.Source.CreateCommand("SELECT count(*) FROM pg_stat_activity WHERE datname=current_database() AND position(@schema IN query)>0 AND cardinality(pg_blocking_pids(pid))>0"))
        {
            waiting.Parameters.AddWithValue("schema", fixture.Options.Persistence.Schema);
            Assert.AreEqual(0L, (long)(await waiting.ExecuteScalarAsync())!);
        }
        // The actual database/authority dependencies remain live until their owner closes.
        await using (var scope = setup.Roots[0].CreateAsyncScope())
        {
            Assert.IsNotNull(await scope.ServiceProvider.GetRequiredService<IManagementBackend>().ProbeAsync());
        }
        Assert.AreEqual(0L, await CalendarCount(fixture, "scheduler_event"));
    }
}
