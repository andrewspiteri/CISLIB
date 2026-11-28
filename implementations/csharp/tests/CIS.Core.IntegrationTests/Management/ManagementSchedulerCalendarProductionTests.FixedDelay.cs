using System.Globalization;
using System.Net;
using CIS.Jobs;
using CIS.Management;
using CIS.Management.Service.Backends;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Messaging;
using CIS.Operations;
using CIS.Security.Hosting;
using CIS.Tests.IntegrationTests.Operations;
using CIS.Transactions;
using Microsoft.Extensions.DependencyInjection;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerCalendarProductionTests
{
    [TestMethod]
    public async Task NativeFixedDelayOneTickSurvivesCursorRoundTripAndExactEventIdentity()
    {
        CalendarSetup setup = await CalendarSetupAsync(form: "fixedDelay", delayMs: "0.0001");
        await using ManagementHostFixture fixture = setup.Fixture;
        DateTimeOffset expected;
        await using (var command = fixture.Source.CreateCommand($"SELECT boundary_utc,next_due_text FROM \"{fixture.Options.Persistence.Schema}\".scheduler_calendar"))
        await using (var reader = await command.ExecuteReaderAsync())
        {
            Assert.IsTrue(await reader.ReadAsync());
            expected = new DateTimeOffset(reader.GetDateTime(0)).AddTicks(1);
            Assert.AreEqual(ManagementSchedulerCalendarProvider.Timestamp(expected), reader.GetString(1));
        }
        await CalendarProduce(setup, 0);
        ManagementSchedulerEvent value = await CalendarEvent(setup);
        Assert.AreEqual(ManagementSchedulerCalendarProvider.Timestamp(expected), value.ScheduledAtUtc);
        Assert.AreEqual(value.ScheduledAtUtc, await CalendarScalarText(fixture, "SELECT last_scheduled_text FROM {schema}.scheduler_calendar"));
        Assert.AreEqual(1L, await CalendarAutomaticEvents(fixture));
    }

    [TestMethod]
    public async Task NativeFixedDelayKeepsUnknownOriginalUntilRealTypedRecoveryThenAdmitsOnlyItsOneSuccessor()
    {
        await using PostgresOperationFixture business = await PostgresOperationFixture.CreateAsync();
        var semantic = new MessageContract("calendar.native.execution", 1);
        ManagementJobExecutionSupport support = ManagementJobExecutionSupport.FromJobExecutionContract(
            new JobExecutionContract(semantic, [semantic], [semantic], operationName: business.Definition.Name), business.Definition);
        CalendarSetup setup = await CalendarSetupAsync(form: "fixedDelay", support: support, delayMs: "1000");
        await using ManagementHostFixture fixture = setup.Fixture;
        await CalendarWaitUntilDue(setup);
        await CalendarProduce(setup, 0);
        ManagementSchedulerRunCapsule original = await CalendarCapsule(setup, original: true);
        Assert.AreEqual(new MessageContract(business.Definition.ResultContract.Identifier, business.Definition.ResultContract.Version), original.OriginalResultContract);
        string registration = await CalendarRegistration(fixture);
        var build = new ManagementWorkerBuildReference("1.0.0", "calendar-original-build", "calendar-original-handler");
        var start = new ManagementSchedulerAttemptCommand(1, Guid.NewGuid().ToString("D"), registration, "execution",
            semantic, build, "1", Guid.NewGuid().ToString("D"));
        string run = "applications/" + fixture.ApplicationA + "/scheduler/runs/" + original.RunId;
        ManagementSchedulerAttemptAdmission admitted = await CalendarWorker<ManagementSchedulerAttemptAdmission>(fixture,
            HttpMethod.Post, run + "/attempts", start);
        Assert.AreEqual("admitted", admitted.Disposition, admitted.ReasonCode);
        await CalendarWorker<ManagementReportReceipt>(fixture, HttpMethod.Put, run + "/attempts/" + start.AttemptId + "/report",
            new ManagementSchedulerAttemptReport(1, "2", CalendarNowText(), "entered"));
        int calls = 0;
        var lookup = new OperationLookupRequest(original.OriginalOperation.OperationName, original.OriginalOperation.RequestedScope, original.OriginalOperation.Key);
        await using (AsyncServiceScope execution = business.CreateScope())
        {
            IDurableOperationService operations = execution.ServiceProvider.GetRequiredService<IDurableOperationService>();
            await using ILocalTransaction transaction = await business.Factory.BeginAsync("Ledger");
            OperationExecution<DebitReceipt> staged = await operations.ExecuteAsync<DebitInput, DebitReceipt>(transaction.Context,
                new(lookup.OperationName, lookup.RequestedScope, lookup.Key, new("account-alpha", 10, true)), async (context, input, token) =>
                {
                    calls++;
                    return await business.HandleAsync(context, input, token);
                });
            Assert.AreEqual(OperationExecutionDisposition.Prepared, staged.Disposition);
            Assert.AreEqual(TransactionOutcome.Committed, (await transaction.CommitAsync()).Outcome);
        }
        await CalendarWorker<ManagementReportReceipt>(fixture, HttpMethod.Put, run + "/attempts/" + start.AttemptId + "/report",
            new ManagementSchedulerAttemptReport(1, "3", CalendarNowText(), "interrupted", BusinessCompletion: "unknown",
                CallbackSettled: true, CleanupSucceeded: true));
        await CalendarProduce(setup, 1);
        Assert.AreEqual(1L, await CalendarAutomaticEvents(fixture));
        Assert.AreEqual(original.RunId, await CalendarScalarText(fixture, "SELECT predecessor_run_id::text FROM {schema}.scheduler_calendar"));
        Assert.AreEqual("", await CalendarScalarText(fixture, "SELECT coalesce(next_due_utc::text,'') FROM {schema}.scheduler_calendar"));
        // An unrelated manual run is a genuine separate original; it cannot advance this predecessor.
        await using (SecurityHostContextScope manual = await CalendarScope(setup.Roots[0], fixture, "operator-a"))
        {
            ManagementSchedulerResponse result = await manual.Services.GetRequiredService<IManagementSchedulerBackend>()
                .RunSchedulerTaskNowAsync(fixture.ApplicationA, setup.Task.TaskId, "calendar-unrelated-manual", setup.Task.ETag,
                    new(1, Guid.NewGuid().ToString("D"), "Manual work does not advance the calendar"));
            Assert.AreEqual(200, result.Status, result.Code);
        }
        await CalendarProduce(setup, 0);
        Assert.AreEqual(1L, await CalendarAutomaticEvents(fixture));
        await using (AsyncServiceScope resolution = business.CreateScope())
        {
            OperationLookup<DebitReceipt> found = await resolution.ServiceProvider.GetRequiredService<IDurableOperationService>().GetResultAsync<DebitReceipt>(lookup);
            Assert.AreEqual(OperationLookupDisposition.Found, found.Disposition);
        }
        var proof = new ManagementSchedulerReconciliationCommand(1, Guid.NewGuid().ToString("D"), registration, semantic,
            new("1.0.0", "calendar-resolving-build", "calendar-resolving-handler"), original.OriginalOperation, start.AttemptId,
            original.OriginalResultContract!, CalendarNowText(), "succeeded");
        ManagementSchedulerReconciliationResult settled = await CalendarWorker<ManagementSchedulerReconciliationResult>(fixture,
            HttpMethod.Post, run + "/reconcile", proof);
        Assert.AreEqual("settled", settled.Disposition);
        await CalendarProduce(setup, 1);
        await CalendarWaitUntilDue(setup);
        await CalendarProduce(setup, 0);
        await CalendarProduce(setup, 1);
        Assert.AreEqual(2L, await CalendarAutomaticEvents(fixture));
        Assert.AreEqual(1, calls, "The real committed original was found; no business callback was reexecuted.");
    }

    [TestMethod]
    public async Task NativeFixedDelayCancellationPausesAndExplicitResumeRetainsOneDueCycleWhileItsTaskIsDisabled()
    {
        CalendarSetup setup = await CalendarSetupAsync(form: "fixedDelay", delayMs: "1000");
        await using ManagementHostFixture fixture = setup.Fixture;
        await CalendarWaitUntilDue(setup);
        await CalendarProduce(setup, 0);
        ManagementSchedulerRunCapsule original = await CalendarCapsule(setup, original: true);
        await using (SecurityHostContextScope cancel = await CalendarScope(setup.Roots[0], fixture, "operator-a"))
        {
            ManagementSchedulerResponse result = await cancel.Services.GetRequiredService<IManagementSchedulerBackend>()
                .CancelSchedulerRunAsync(fixture.ApplicationA, original.RunId, "calendar-cancel-original", new(1, "cancel", "Cancel the genuine pending predecessor"));
            Assert.AreEqual(200, result.Status, result.Code);
        }
        await CalendarProduce(setup, 1);
        Assert.AreEqual("terminalCancellation", await CalendarScalarText(fixture, "SELECT pause_reason FROM {schema}.scheduler_calendar"));
        Assert.AreEqual("true", await CalendarScalarText(fixture, "SELECT paused::text FROM {schema}.scheduler_calendar"));
        await using (SecurityHostContextScope disable = await CalendarScope(setup.Roots[0], fixture, "operator-a"))
        {
            ManagementSchedulerResponse result = await disable.Services.GetRequiredService<IManagementSchedulerBackend>()
                .ChangeSchedulerTaskStateAsync(fixture.ApplicationA, setup.Task.TaskId, "calendar-disable-target", setup.Task.ETag,
                    new(1, "disable", "Keep its due cycle while the target is disabled"));
            Assert.AreEqual(200, result.Status, result.Code);
        }
        await CalendarChangeSource(setup, "enable", "calendar-resume-cancelled-cycle");
        string due = await CalendarScalarText(fixture, "SELECT next_due_utc::text FROM {schema}.scheduler_calendar");
        await CalendarWaitUntilDue(setup);
        await using (SecurityHostContextScope hold = await CalendarScope(setup.Roots[1], fixture, "calendar-owner"))
        {
            ManagementSchedulerResponse result = await hold.Services.GetRequiredService<ManagementSchedulerService>()
                .ProduceCalendarAsync(new(setup.SourceApplicationId, setup.TriggerId), CancellationToken.None);
            Assert.AreEqual("management.scheduler.fixed_delay_task_unavailable", result.Code);
        }
        Assert.AreEqual(1L, await CalendarAutomaticEvents(fixture), "No zero-run event may consume a FixedDelay cycle.");
        Assert.AreEqual(due, await CalendarScalarText(fixture, "SELECT next_due_utc::text FROM {schema}.scheduler_calendar"));
        await using (SecurityHostContextScope enable = await CalendarScope(setup.Roots[0], fixture, "operator-a"))
        {
            IManagementSchedulerBackend backend = enable.Services.GetRequiredService<IManagementSchedulerBackend>();
            ManagementSchedulerTask task = (await backend.ReadSchedulerTaskAsync(fixture.ApplicationA, setup.Task.TaskId)).Value!;
            Assert.AreEqual(200, (await backend.ChangeSchedulerTaskStateAsync(fixture.ApplicationA, task.TaskId, "calendar-enable-target", task.ETag,
                new(1, "enable", "Reenable the designated target"))).Status);
        }
        await using (SecurityHostContextScope activate = await CalendarScope(setup.Roots[0], fixture, "operator-a"))
        {
            IManagementSchedulerBackend backend = activate.Services.GetRequiredService<IManagementSchedulerBackend>();
            ManagementSchedulerTask task = (await backend.ReadSchedulerTaskAsync(fixture.ApplicationA, setup.Task.TaskId)).Value!;
            Assert.AreEqual(200, (await backend.ChangeSchedulerTaskStateAsync(fixture.ApplicationA, task.TaskId, "calendar-reactivate-target", task.ETag,
                new(1, "activate", "Activate its unchanged complete captured revision"))).Status);
        }
        await CalendarProduce(setup, 0);
        await CalendarProduce(setup, 1);
        Assert.AreEqual(2L, await CalendarAutomaticEvents(fixture));
        Assert.AreEqual("false", await CalendarScalarText(fixture, "SELECT paused::text FROM {schema}.scheduler_calendar"));
    }

    [TestMethod]
    public async Task NativeFixedDelayEditRecomputesFromItsHandledPredecessorAndPreservesTheExistingTaskContract()
    {
        CalendarSetup setup = await CalendarSetupAsync(form: "fixedDelay", delayMs: "2000", failurePolicy: "continue");
        await using ManagementHostFixture fixture = setup.Fixture;
        await CalendarWaitUntilDue(setup);
        await CalendarProduce(setup, 0);
        ManagementSchedulerRunCapsule predecessor = await CalendarCapsule(setup, original: true);
        await using (SecurityHostContextScope cancel = await CalendarScope(setup.Roots[0], fixture, "operator-a"))
        {
            Assert.AreEqual(200, (await cancel.Services.GetRequiredService<IManagementSchedulerBackend>().CancelSchedulerRunAsync(
                fixture.ApplicationA, predecessor.RunId, "calendar-delay-edit-cancel", new(1, "cancel", "Establish one genuine terminal predecessor"))).Status);
        }
        await CalendarProduce(setup, 0);
        DateTimeOffset completed;
        byte[] originalBody;
        await using (var query = fixture.Source.CreateCommand($"SELECT body FROM \"{fixture.Options.Persistence.Schema}\".scheduler_run WHERE run_id=@run"))
        {
            query.Parameters.AddWithValue("run", Guid.Parse(predecessor.RunId));
            originalBody = (byte[])(await query.ExecuteScalarAsync())!;
            completed = DateTimeOffset.Parse(ManagementSchedulerWire.DecodeResponse<ManagementSchedulerRun>(originalBody)!.CompletedAtUtc!, CultureInfo.InvariantCulture);
        }
        HttpClient editor = fixture.Client("operator-a");
        string common = (await ManagementConfigurationCatalogTests.Definitions(editor)).Items
            .Single(item => item.Kind == "common" && item.ConfigurationId == "calendar.settings").SourceId;
        var calendar = new ManagementSchedulerCalendar("fixedDelay", "skip", DelayMs: "30000", FailurePolicy: "continue");
        string publication = await ManagementConfigurationDistributionTests.PublishValue(editor, common, "calendar-edit-delay-values", CalendarPayload(calendar));
        ManagementSchedulerSettingsSelection settings = await CalendarRelease(editor, setup.SourceApplicationId, "calendar.settings", publication, "-delay-edit");
        await using (SecurityHostContextScope change = await CalendarScope(setup.Roots[0], fixture, "operator-a"))
        {
            IManagementSchedulerBackend backend = change.Services.GetRequiredService<IManagementSchedulerBackend>();
            ManagementSchedulerTrigger source = (await backend.ReadSchedulerTriggerAsync(setup.SourceApplicationId, setup.TriggerId)).Value!;
            ManagementSchedulerResponse updated = await backend.UpdateSchedulerTriggerAsync(setup.SourceApplicationId, setup.TriggerId,
                "calendar-edit-delay-source", source.ETag, new(1, setup.TriggerId,
                    source.Definition with
                    {
                        Configuration = settings,
                        Enabled = true
                    }, "Apply a delay to the next unadmitted firing"));
            Assert.AreEqual(200, updated.Status, updated.Code);
        }
        await CalendarProduce(setup, 1);
        await using (var query = fixture.Source.CreateCommand($"SELECT next_due_utc,predecessor_run_id,predecessor_handled FROM \"{fixture.Options.Persistence.Schema}\".scheduler_calendar"))
        await using (var reader = await query.ExecuteReaderAsync())
        {
            Assert.IsTrue(await reader.ReadAsync());
            Assert.AreEqual(completed.AddSeconds(30), new DateTimeOffset(reader.GetDateTime(0)));
            Assert.AreEqual(predecessor.RunId, reader.GetGuid(1).ToString("D"));
            Assert.IsTrue(reader.GetBoolean(2));
        }
        await using (var query = fixture.Source.CreateCommand($"SELECT body FROM \"{fixture.Options.Persistence.Schema}\".scheduler_run WHERE run_id=@run"))
        {
            query.Parameters.AddWithValue("run", Guid.Parse(predecessor.RunId));
            CollectionAssert.AreEqual(originalBody, (byte[])(await query.ExecuteScalarAsync())!);
        }
        var draft = setup.Task.Definition with
        {
            Name = "Safe existing target edit",
            TriggerConfiguration = settings
        };
        await using (SecurityHostContextScope safe = await CalendarScope(setup.Roots[0], fixture, "operator-a"))
        {
            IManagementSchedulerBackend backend = safe.Services.GetRequiredService<IManagementSchedulerBackend>();
            ManagementSchedulerTask current = (await backend.ReadSchedulerTaskAsync(fixture.ApplicationA, setup.Task.TaskId)).Value!;
            ManagementSchedulerTaskPreview preview = (await backend.PreviewSchedulerTaskAsync(fixture.ApplicationA,
                new(1, draft, TaskId: current.TaskId))).Value!;
            Assert.AreEqual(200, (await backend.UpdateSchedulerTaskAsync(fixture.ApplicationA, current.TaskId, "calendar-safe-target-edit",
                current.ETag, new(1, current.TaskId, draft, "Retain the designated task identity", preview.TriggerETag, preview.DraftDigest))).Status);
        }
        string desiredSource = Guid.NewGuid().ToString("D");
        await using (SecurityHostContextScope create = await CalendarScope(setup.Roots[0], fixture, "operator-a"))
        {
            Assert.AreEqual(200, (await create.Services.GetRequiredService<IManagementSchedulerBackend>().CreateSchedulerTriggerAsync(
                setup.SourceApplicationId, "calendar-pending-source", new(1, desiredSource,
                    new("Pending desired source", ManagementSchedulerCalendarProvider.Key, settings), "Save a separate disabled desired source"))).Status);
        }
        await using (SecurityHostContextScope move = await CalendarScope(setup.Roots[0], fixture, "operator-a"))
        {
            IManagementSchedulerBackend backend = move.Services.GetRequiredService<IManagementSchedulerBackend>();
            ManagementSchedulerTask current = (await backend.ReadSchedulerTaskAsync(fixture.ApplicationA, setup.Task.TaskId)).Value!;
            ManagementSchedulerTaskDraft pending = draft with
            {
                Trigger = new(setup.SourceApplicationId, desiredSource)
            };
            ManagementSchedulerTaskPreview preview = (await backend.PreviewSchedulerTaskAsync(fixture.ApplicationA,
                new(1, pending, TaskId: current.TaskId))).Value!;
            Assert.IsFalse(preview.Valid, "A disabled new source cannot promote the desired draft.");
            Assert.AreEqual(200, (await backend.UpdateSchedulerTaskAsync(fixture.ApplicationA, current.TaskId, "calendar-pending-source-move",
                current.ETag, new(1, current.TaskId, pending, "Retain old active source while the desired source moves", preview.TriggerETag, preview.DraftDigest))).Status);
        }
        await CalendarChangeSource(setup, "disable", "calendar-pause-after-desired-move");
        await CalendarChangeSource(setup, "enable", "calendar-resume-after-desired-move");
        await using (SecurityHostContextScope inspect = await CalendarScope(setup.Roots[0], fixture, "operator-a"))
        {
            ManagementSchedulerTask current = (await inspect.Services.GetRequiredService<IManagementSchedulerBackend>()
                .ReadSchedulerTaskAsync(fixture.ApplicationA, setup.Task.TaskId)).Value!;
            Assert.AreEqual(desiredSource, current.Definition.Trigger.TriggerId);
            Assert.AreEqual(setup.TriggerId, current.ActiveSnapshot!.Definition.Trigger.TriggerId);
        }
        await using (SecurityHostContextScope sibling = await CalendarScope(setup.Roots[0], fixture, "operator-a"))
        {
            IManagementSchedulerBackend backend = sibling.Services.GetRequiredService<IManagementSchedulerBackend>();
            ManagementSchedulerTaskPreview preview = (await backend.PreviewSchedulerTaskAsync(fixture.ApplicationA, new(1, draft))).Value!;
            ManagementSchedulerResponse rejected = await backend.CreateSchedulerTaskAsync(fixture.ApplicationA, "calendar-reject-second-target",
                new(1, Guid.NewGuid().ToString("D"), draft, "A FixedDelay cycle cannot fan out to a sibling", preview.TriggerETag, preview.DraftDigest));
            Assert.AreEqual("management.scheduler.fixed_delay_task_conflict", rejected.Code);
        }
        Assert.AreEqual(1L, await CalendarAutomaticEvents(fixture));
        Assert.AreEqual(1L, await CalendarCount(fixture, "scheduler_task"));
    }

    private static async Task CalendarProduce(CalendarSetup setup, int root)
    {
        await using SecurityHostContextScope scope = await CalendarScope(setup.Roots[root], setup.Fixture, "calendar-owner");
        ManagementSchedulerResponse result = await scope.Services.GetRequiredService<ManagementSchedulerService>()
            .ProduceCalendarAsync(new(setup.SourceApplicationId, setup.TriggerId), CancellationToken.None);
        Assert.AreEqual(200, result.Status, result.Code);
    }

    private static async Task<ManagementSchedulerRunCapsule> CalendarCapsule(CalendarSetup setup, bool original)
    {
        // Run IDs are opaque. The original is selected by its actual durable creation facts.
        await using var command = setup.Fixture.Source.CreateCommand($"SELECT c.body FROM \"{setup.Fixture.Options.Persistence.Schema}\".scheduler_run_capsule c JOIN \"{setup.Fixture.Options.Persistence.Schema}\".scheduler_run r USING(run_id) JOIN \"{setup.Fixture.Options.Persistence.Schema}\".scheduler_event e ON e.application_id=r.trigger_application_id AND e.trigger_id=r.trigger_id AND e.event_id=r.event_id AND e.event_scope=r.event_scope WHERE r.event_scope='' ORDER BY e.accepted_at {(original ? "ASC" : "DESC")} LIMIT 1");
        return ManagementSchedulerWire.DecodeResponse<ManagementSchedulerRunCapsule>((byte[])(await command.ExecuteScalarAsync())!)!;
    }

    private static async Task<long> CalendarAutomaticEvents(ManagementHostFixture fixture)
    {
        await using var command = fixture.Source.CreateCommand($"SELECT count(*) FROM \"{fixture.Options.Persistence.Schema}\".scheduler_event WHERE event_scope=''");
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<string> CalendarRegistration(ManagementHostFixture fixture)
    {
        await using var command = fixture.Source.CreateCommand($"SELECT registration_id FROM \"{fixture.Options.Persistence.Schema}\".management_registration WHERE subject='workload-a' AND closed_at IS NULL ORDER BY registered_at DESC LIMIT 1");
        return ((Guid)(await command.ExecuteScalarAsync())!).ToString("D");
    }

    private static async Task<T> CalendarWorker<T>(ManagementHostFixture fixture, HttpMethod method, string path, object command) where T : class
    {
        byte[] bytes = command switch
        {
            ManagementSchedulerAttemptCommand value => ManagementSchedulerWire.EncodeRequest(value),
            ManagementSchedulerAttemptReport value => ManagementSchedulerWire.EncodeRequest(value),
            ManagementSchedulerReconciliationCommand value => ManagementSchedulerWire.EncodeRequest(value),
            _ => throw new InvalidOperationException("Select a real fixed worker command.")
        };
        using var request = new HttpRequestMessage(method, path) { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new("application/json");
        using HttpResponseMessage response = await fixture.Client("workload-a", 1).SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        return ManagementSchedulerWire.DecodeResponse<T>(await response.Content.ReadAsByteArrayAsync())!;
    }

    private static string CalendarNowText() => ManagementSchedulerCalendarProvider.Timestamp(DateTimeOffset.UtcNow);
}
