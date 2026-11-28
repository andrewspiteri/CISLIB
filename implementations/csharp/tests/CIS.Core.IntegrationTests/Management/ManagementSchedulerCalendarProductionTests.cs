using System.Globalization;
using System.Net;
using CIS.Management;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Security.Hosting;
using CIS.Transactions;
using CIS.Transactions.AdoNet;
using Microsoft.Extensions.DependencyInjection;

namespace CIS.Tests.IntegrationTests.Management;

[TestClass]
[TestCategory("RequiresDocker")]
[TestCategory("PostgreSql")]
[TestCategory("ManagementService")]
[DoNotParallelize]
public sealed partial class ManagementSchedulerCalendarProductionTests
{
    [TestMethod]
    [DataRow("daily")]
    [DataRow("weekly")]
    public async Task NativeCalendarReplicasUseOneAuthoritativeInstantAndOneAtomicCompleteRunSet(string form)
    {
        CalendarSetup setup = await CalendarSetupAsync(form: form);
        await using ManagementHostFixture fixture = setup.Fixture;
        await CalendarWaitUntilDue(setup);
        await using SecurityHostContextScope first = await CalendarScope(setup.Roots[0], fixture, "calendar-owner");
        await using SecurityHostContextScope second = await CalendarScope(setup.Roots[1], fixture, "calendar-owner");
        await using ILocalTransaction barrier = await fixture.Transactions.BeginAsync("management");
        await barrier.Context.UseAdoNetAsync(async (connection, transaction, token) =>
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"SELECT catalog_id FROM \"{fixture.Options.Persistence.Schema}\".scheduler_catalog WHERE singleton FOR UPDATE";
            await command.ExecuteScalarAsync(token);
        });
        Task<ManagementSchedulerResponse>[] competing =
        [first.Services.GetRequiredService<ManagementSchedulerService>().ProduceCalendarAsync(new(setup.SourceApplicationId, setup.TriggerId), CancellationToken.None),
            second.Services.GetRequiredService<ManagementSchedulerService>().ProduceCalendarAsync(new(setup.SourceApplicationId, setup.TriggerId), CancellationToken.None)];
        ManagementSchedulerResponse[] effects;
        try
        {
            await CalendarBlockedWriters(fixture, competing, 2);
            Assert.IsTrue(competing.All(effect => !effect.IsCompleted));
        }
        finally
        {
            Assert.AreEqual(TransactionOutcome.NotCommitted, (await barrier.RollbackAsync()).Outcome);
            effects = await Task.WhenAll(competing);
        }
        Assert.IsTrue(effects.All(effect => effect.Status == 200), string.Join(',', effects.Select(effect => effect.Code)));
        Assert.AreEqual(1L, await CalendarCount(fixture, "scheduler_event"));
        Assert.AreEqual(1L, await CalendarCount(fixture, "scheduler_run"));
        ManagementSchedulerEvent retained = await CalendarEvent(setup);
        Assert.AreEqual(retained.OccurredAtUtc, retained.ScheduledAtUtc);
        Assert.AreEqual("calendar-owner", retained.Producer.Subject);
        Assert.AreEqual(EnvironmentOptions.ApplicationName, retained.Producer.Application);
        await using var original = fixture.Source.CreateCommand($"SELECT authority_id FROM \"{fixture.Options.Persistence.Schema}\".management_authority WHERE singleton");
        string authority = ((Guid)(await original.ExecuteScalarAsync())!).ToString("D");
        Assert.AreEqual(ManagementSchedulerCalendarProvider.EventId(authority, EnvironmentOptions.EnvironmentName, setup.SourceApplicationId,
            setup.TriggerId, DateTimeOffset.Parse(retained.ScheduledAtUtc!, CultureInfo.InvariantCulture)), retained.EventId);
        await using var progress = fixture.Source.CreateCommand($"SELECT last_scheduled_text,next_due_text FROM \"{fixture.Options.Persistence.Schema}\".scheduler_calendar");
        await using var reader = await progress.ExecuteReaderAsync();
        Assert.IsTrue(await reader.ReadAsync());
        DateTimeOffset last = DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture);
        Assert.AreEqual(DateTimeOffset.Parse(retained.ScheduledAtUtc!, CultureInfo.InvariantCulture), last);
        Assert.IsTrue(DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture) > last);
        Assert.IsFalse(await reader.ReadAsync());
    }

    [TestMethod]
    [DataRow("skip", 0)]
    [DataRow("runLatestOnce", 1)]
    public async Task NativeUnchangedPauseResumeKeepsBoundaryAndAppliesItsStoredMissedPolicy(string policy, int expected)
    {
        CalendarSetup setup = await CalendarSetupAsync(policy);
        await using ManagementHostFixture fixture = setup.Fixture;
        string boundary = await CalendarScalarText(fixture, "SELECT boundary_utc::text FROM {schema}.scheduler_calendar");
        await CalendarChangeSource(setup, "disable", "calendar-pause-source");
        await CalendarWaitUntilDue(setup);
        Assert.AreEqual(0L, await CalendarCount(fixture, "scheduler_event"));
        await CalendarChangeSource(setup, "enable", "calendar-resume-source");
        await using SecurityHostContextScope producer = await CalendarScope(setup.Roots[1], fixture, "calendar-owner");
        ManagementSchedulerResponse result = await producer.Services.GetRequiredService<ManagementSchedulerService>()
            .ProduceCalendarAsync(new(setup.SourceApplicationId, setup.TriggerId), CancellationToken.None);
        Assert.AreEqual(200, result.Status, result.Code);
        Assert.AreEqual((long)expected, await CalendarCount(fixture, "scheduler_event"));
        Assert.AreEqual(boundary, await CalendarScalarText(fixture, "SELECT boundary_utc::text FROM {schema}.scheduler_calendar"));
        Assert.AreEqual("false", await CalendarScalarText(fixture, "SELECT resumed::text FROM {schema}.scheduler_calendar"));
    }

    [TestMethod]
    public async Task NativeCalendarNeedsNoSelfRegistrationAndIdleInventoryDoesNotCreatePollHistoryOrOutgoingRows()
    {
        CalendarSetup setup = await CalendarSetupAsync(dueAfterSeconds: 3600);
        await using ManagementHostFixture fixture = setup.Fixture;
        await using (var registration = fixture.Source.CreateCommand($"""
            SELECT count(*) FROM "{fixture.Options.Persistence.Schema}".management_registration r
            JOIN "{fixture.Options.Persistence.Schema}".management_application a USING(application_id) WHERE a.application=@app
            """))
        {
            registration.Parameters.AddWithValue("app", EnvironmentOptions.ApplicationName);
            Assert.AreEqual(0L, (long)(await registration.ExecuteScalarAsync())!);
        }
        await using (var proof = fixture.Source.CreateCommand($"SELECT adoption_body FROM \"{fixture.Options.Persistence.Schema}\".scheduler_trigger_revision"))
        {
            string body = System.Text.Encoding.UTF8.GetString((byte[])(await proof.ExecuteScalarAsync())!);
            StringAssert.Contains(body, "localCalendar");
            Assert.IsFalse(body.Contains("registrationId", StringComparison.Ordinal));
        }
        for (int source = 1; source < 200; source++)
        {
            await using SecurityHostContextScope editor = await CalendarScope(setup.Roots[0], fixture, "operator-a");
            IManagementSchedulerBackend backend = editor.Services.GetRequiredService<IManagementSchedulerBackend>();
            string id = Guid.NewGuid().ToString("D");
            ManagementSchedulerResponse created = await backend.CreateSchedulerTriggerAsync(setup.SourceApplicationId,
                "calendar-idle-" + source.ToString(CultureInfo.InvariantCulture),
                new(1, id, new("Future bounded calendar " + source.ToString(CultureInfo.InvariantCulture),
                    ManagementSchedulerCalendarProvider.Key, setup.Settings, true), "Retain one real future calendar cursor"));
            Assert.AreEqual(200, created.Status, created.Code);
        }
        long events = await CalendarCount(fixture, "scheduler_event");
        long outgoing = await CalendarCount(fixture, "outbox", fixture.Options.MessagingSchema);
        Dictionary<string, DateTime> initial = await CalendarScans(fixture);
        Dictionary<string, DateTime> previous = initial;
        foreach (int root in new[] { 0, 1, 0 })
        {
            // Explicit component calls exercise the product's bounded scan/paging path.
            // Automatic-owner lifecycle/wakeups are qualified separately.
            Assert.IsTrue(await setup.Roots[root].GetRequiredService<ManagementSchedulerCalendarRuntime>().OnElapsedAsync(CancellationToken.None));
            Dictionary<string, DateTime> current = await CalendarScans(fixture);
            Assert.AreEqual(100, current.Count(item => item.Value != previous[item.Key]));
            previous = current;
        }
        Assert.AreEqual(200, previous.Count(item => item.Value != initial[item.Key]), "One root's second page must cover the remaining real enabled cursors.");
        Assert.AreEqual(200L, await CalendarCount(fixture, "scheduler_calendar"));
        Assert.AreEqual(events, await CalendarCount(fixture, "scheduler_event"));
        Assert.AreEqual(outgoing, await CalendarCount(fixture, "outbox", fixture.Options.MessagingSchema));
        await using SecurityHostContextScope denied = await CalendarScope(setup.Roots[1], fixture, "calendar-rogue");
        Assert.AreEqual(404, (await denied.Services.GetRequiredService<ManagementSchedulerService>()
            .ProduceCalendarAsync(new(setup.SourceApplicationId, setup.TriggerId), CancellationToken.None)).Status);
        Assert.AreEqual(events, await CalendarCount(fixture, "scheduler_event"));
    }

    [TestMethod]
    public async Task SelectedCalendarWithoutActualNativeSupplierFailsStartupInsteadOfInventingManagementIdentity()
    {
        var selected = new ManagementSchedulerOptions(
            [ManagementSchedulerCalendarProvider.Definition(new("calendar.settings", "1", CalendarShape))], 1024 * 1024,
            [new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName, ManagementHostFixture.Issuer,
                    "calendar-owner", "calendar-source-binding", "app-default"))]);
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false, scheduler: selected);
        Exception? observed = null;
        try
        {
            await fixture.StartReplicaAsync(selectSecurity: CalendarSecurity);
        }
        catch (Exception error)
        {
            observed = error;
        }
        Assert.IsNotNull(observed);
        StringAssert.Contains(observed.ToString(), "genuine native host authentication supplier");
        Assert.AreEqual(0L, await CalendarCount(fixture, "scheduler_event"));
    }

    [TestMethod]
    public async Task NativeAdoptedDailyEditStartsAfterItsNewBoundaryAndDoesNotReinterpretUnemittedOldBacklog()
    {
        CalendarSetup setup = await CalendarSetupAsync();
        await using ManagementHostFixture fixture = setup.Fixture;
        await CalendarChangeSource(setup, "disable", "calendar-pause-before-active-edit");
        await CalendarWaitUntilDue(setup);
        DateTimeOffset before = await CalendarDatabaseNow(fixture);
        DateTimeOffset future = before.AddHours(1).AddTicks(1);
        var calendar = new ManagementSchedulerCalendar("daily", "runLatestOnce",
            LocalTime: future.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture), TimeZoneId: "UTC");
        HttpClient editor = fixture.Client("operator-a");
        string common = (await ManagementConfigurationCatalogTests.Definitions(editor)).Items
            .Single(item => item.Kind == "common" && item.ConfigurationId == "calendar.settings").SourceId;
        string publication = await ManagementConfigurationDistributionTests.PublishValue(editor, common,
            "calendar-new-daily-boundary", CalendarPayload(calendar));
        ManagementSchedulerSettingsSelection settings = await CalendarRelease(editor, setup.SourceApplicationId,
            "calendar.settings", publication, "-new-boundary");
        await using (SecurityHostContextScope change = await CalendarScope(setup.Roots[0], fixture, "operator-a"))
        {
            IManagementSchedulerBackend backend = change.Services.GetRequiredService<IManagementSchedulerBackend>();
            ManagementSchedulerTrigger current = (await backend.ReadSchedulerTriggerAsync(setup.SourceApplicationId, setup.TriggerId)).Value!;
            ManagementSchedulerResponse result = await backend.UpdateSchedulerTriggerAsync(setup.SourceApplicationId, setup.TriggerId,
                "calendar-activate-new-daily-boundary", current.ETag, new(1, setup.TriggerId,
                    current.Definition with
                    {
                        Configuration = settings,
                        Enabled = true
                    }, "Supersede unadmitted old daily backlog at this activation"));
            Assert.AreEqual(200, result.Status, result.Code);
        }
        DateTimeOffset after = await CalendarDatabaseNow(fixture);
        await CalendarProduce(setup, 1);
        Assert.AreEqual(0L, await CalendarCount(fixture, "scheduler_event"));
        await using var query = fixture.Source.CreateCommand($"SELECT boundary_utc,next_due_text,last_scheduled_text,active_revision FROM \"{fixture.Options.Persistence.Schema}\".scheduler_calendar");
        await using var reader = await query.ExecuteReaderAsync();
        Assert.IsTrue(await reader.ReadAsync());
        DateTimeOffset boundary = new(reader.GetDateTime(0));
        Assert.IsTrue(boundary >= before && boundary <= after);
        Assert.IsTrue(DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture) > boundary);
        Assert.IsTrue(reader.IsDBNull(2));
        Assert.AreEqual(2L, reader.GetInt64(3));
    }

    private static async Task CalendarChangeSource(CalendarSetup setup, string intent, string key)
    {
        await using SecurityHostContextScope editor = await CalendarScope(setup.Roots[0], setup.Fixture, "operator-a");
        IManagementSchedulerBackend backend = editor.Services.GetRequiredService<IManagementSchedulerBackend>();
        ManagementSchedulerTrigger before = (await backend.ReadSchedulerTriggerAsync(setup.SourceApplicationId, setup.TriggerId)).Value!;
        ManagementSchedulerResponse effect = await backend.ChangeSchedulerTriggerStateAsync(setup.SourceApplicationId, setup.TriggerId,
            key, before.ETag, new(1, intent, "Exercise the original calendar control transaction"));
        Assert.AreEqual(200, effect.Status, effect.Code);
    }

    private static async Task CalendarWaitUntilDue(CalendarSetup setup)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (true)
        {
            await using var due = setup.Fixture.Source.CreateCommand($"SELECT next_due_text,clock_timestamp() FROM \"{setup.Fixture.Options.Persistence.Schema}\".scheduler_calendar WHERE application_id=@app AND trigger_id=@trigger");
            due.Parameters.AddWithValue("app", Guid.Parse(setup.SourceApplicationId));
            due.Parameters.AddWithValue("trigger", Guid.Parse(setup.TriggerId));
            await using var reader = await due.ExecuteReaderAsync(deadline.Token);
            Assert.IsTrue(await reader.ReadAsync(deadline.Token));
            Assert.IsFalse(reader.IsDBNull(0), "The exact current source must retain the next intended instant before this wait.");
            DateTimeOffset intended = DateTimeOffset.ParseExact(reader.GetString(0), "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            if (intended <= new DateTimeOffset(reader.GetDateTime(1)))
            {
                return;
            }
            await reader.DisposeAsync();
            await Task.Delay(20, deadline.Token);
        }
    }

    private static async Task<long> CalendarCount(ManagementHostFixture fixture, string table, string? schema = null)
    {
        await using var command = fixture.Source.CreateCommand($"SELECT count(*) FROM \"{schema ?? fixture.Options.Persistence.Schema}\".\"{table}\"");
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<string> CalendarScalarText(ManagementHostFixture fixture, string sql)
    {
        await using var command = fixture.Source.CreateCommand(sql.Replace("{schema}", "\"" + fixture.Options.Persistence.Schema + "\"", StringComparison.Ordinal));
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<ManagementSchedulerEvent> CalendarEvent(CalendarSetup setup)
    {
        await using var command = setup.Fixture.Source.CreateCommand($"SELECT body FROM \"{setup.Fixture.Options.Persistence.Schema}\".scheduler_event");
        return ManagementSchedulerWire.DecodeResponse<ManagementSchedulerEvent>((byte[])(await command.ExecuteScalarAsync())!)!;
    }

    private static async Task CalendarBlockedWriters(ManagementHostFixture fixture, IReadOnlyList<Task<ManagementSchedulerResponse>> writes, int expected)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (true)
        {
            await using var command = fixture.Source.CreateCommand("SELECT count(*) FROM pg_stat_activity WHERE datname=current_database() AND position(@schema IN query)>0 AND cardinality(pg_blocking_pids(pid))>0");
            command.Parameters.AddWithValue("schema", fixture.Options.Persistence.Schema);
            if ((long)(await command.ExecuteScalarAsync(deadline.Token))! >= expected)
            {
                return;
            }
            Assert.IsFalse(writes.Any(write => write.IsCompleted), "Both native writers must reach the held original lock.");
            await Task.Delay(20, deadline.Token);
        }
    }

    private static async Task<Dictionary<string, DateTime>> CalendarScans(ManagementHostFixture fixture)
    {
        var scans = new Dictionary<string, DateTime>();
        await using var command = fixture.Source.CreateCommand($"SELECT trigger_id,last_scan_utc FROM \"{fixture.Options.Persistence.Schema}\".scheduler_calendar");
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            scans.Add(reader.GetGuid(0).ToString("D"), reader.GetDateTime(1));
        }
        return scans;
    }
}
