using System.Globalization;
using System.Net;
using CIS.Management;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Security;
using CIS.Transactions;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    public async Task NativeHistoryPagesUseExactTaskJobAndEventAuthorityWithoutDisclosingCapturedContent()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        ManagementSchedulerTask visible = await AddTask(fixture, setup);
        ManagementSchedulerTask hidden = await AddTask(fixture, setup);
        string eventId = "";
        for (int index = 0; index < 3; index++)
        {
            eventId = Guid.NewGuid().ToString("D");
            using HttpResponseMessage response = await Submit(fixture.Client("workload-b"), fixture, setup,
                new(1, eventId, Timestamp(), EventContract, "{\"Value\":\"history\"}"));
            await Receipt(response);
        }
        await fixture.StartReplicaAsync(selectSecurity: original => NativeGrants(original,
            original.Grants.Concat(AdmissionGrants()).Concat(new[]
            {
                HistoryGrant("operator-b", SchedulerAuthority.RunRead, SchedulerAuthority.TaskResource,
                    SchedulerAuthority.Resource(fixture.ApplicationA, visible.TaskId)),
                Grant("operator-b", SchedulerAuthority.RunRead, SchedulerAuthority.TriggerResource),
                Grant("operator-b", SchedulerAuthority.EventRead, SchedulerAuthority.TriggerResource),
                Grant("operator-a", SchedulerAuthority.RunRead, SchedulerAuthority.JobResource)
            }).ToArray()));
        string runs = "applications/" + fixture.ApplicationA + "/scheduler/runs";
        string taskQuery = runs + "?taskId=" + visible.TaskId + "&pageSize=1";
        // One unchanged native claim set owns this paging session. A new fixture
        // client signs a new token, which may legitimately change the cursor scope.
        HttpClient taskReader = fixture.Client("operator-b", 2);
        HttpClient administrator = fixture.Client("operator-a", 2);
        ManagementPage<ManagementSchedulerRun> first = await HistoryGet<ManagementPage<ManagementSchedulerRun>>(
            taskReader, taskQuery);
        Assert.HasCount(1, first.Items);
        Assert.AreEqual(visible.TaskId, first.Items[0].TaskId);
        Assert.IsNotNull(first.NextCursor);
        ManagementPage<ManagementSchedulerRun> second = await HistoryGet<ManagementPage<ManagementSchedulerRun>>(
            taskReader, taskQuery + "&cursor=" + Uri.EscapeDataString(first.NextCursor));
        Assert.HasCount(1, second.Items);
        Assert.AreNotEqual(first.Items[0].RunId, second.Items[0].RunId);
        Assert.IsNotNull(second.NextCursor);
        ManagementPage<ManagementSchedulerRun> third = await HistoryGet<ManagementPage<ManagementSchedulerRun>>(
            taskReader, taskQuery + "&cursor=" + Uri.EscapeDataString(second.NextCursor));
        Assert.HasCount(1, third.Items);
        Assert.IsNull(third.NextCursor);
        ManagementSchedulerRun[] paged = [.. first.Items, .. second.Items, .. third.Items];
        Assert.AreEqual(3, paged.Select(item => item.RunId).Distinct(StringComparer.Ordinal).Count());
        Assert.IsTrue(paged.All(item => item.TaskId == visible.TaskId));
        using (HttpResponseMessage changed = await taskReader.GetAsync(
            runs + "?taskId=" + hidden.TaskId + "&pageSize=1&cursor=" + Uri.EscapeDataString(first.NextCursor)))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, changed.StatusCode);
        }
        using (HttpResponseMessage changedActor = await administrator.GetAsync(
            taskQuery + "&cursor=" + Uri.EscapeDataString(first.NextCursor)))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, changedActor.StatusCode);
        }
        using (HttpResponseMessage denied = await taskReader.GetAsync(runs + "?taskId=" + hidden.TaskId))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode);
            Assert.IsFalse((await denied.Content.ReadAsStringAsync()).Contains(hidden.TaskId, StringComparison.Ordinal));
        }
        ManagementPage<ManagementSchedulerRun> job = await HistoryGet<ManagementPage<ManagementSchedulerRun>>(
            administrator, runs + "?executionScope=maintenance&jobId=" + JobKey.DefinitionId);
        Assert.HasCount(6, job.Items);
        ManagementPage<ManagementSchedulerRun> task = await HistoryGet<ManagementPage<ManagementSchedulerRun>>(
            administrator, runs + "?taskId=" + visible.TaskId);
        CollectionAssert.AreEquivalent(task.Items.Select(item => item.RunId).ToArray(),
            job.Items.Where(item => item.TaskId == visible.TaskId).Select(item => item.RunId).ToArray());
        ManagementSchedulerRunDetail detail = await HistoryGet<ManagementSchedulerRunDetail>(taskReader,
            runs + "/" + first.Items[0].RunId);
        Assert.AreEqual("redacted", detail.CapturedContentAccess);
        Assert.IsNull(detail.Capsule);
        string source = EventPath(fixture, setup) + "/" + eventId;
        ManagementPage<ManagementSchedulerRun> eventRuns = await HistoryGet<ManagementPage<ManagementSchedulerRun>>(
            taskReader, source + "/runs");
        Assert.HasCount(1, eventRuns.Items);
        Assert.AreEqual(visible.TaskId, eventRuns.Items[0].TaskId);
        ManagementSchedulerEvent redacted = await HistoryGet<ManagementSchedulerEvent>(taskReader, source);
        Assert.AreEqual("redacted", redacted.PayloadAccess);
        Assert.IsNull(redacted.PayloadJson);
        Assert.IsNull(redacted.SourceSettings);
        using HttpResponseMessage producer = await fixture.Client("workload-b").GetAsync(source);
        Assert.AreEqual(HttpStatusCode.NotFound, producer.StatusCode, "Event submission grants no history or payload read.");
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task NativeLiveReportOnlyWorkerCanSettleWhileLateOnlyAuthorityCannotEnterOrBorrowAnotherRegistration(bool closeBeforeSettlement,
        bool retainedEntry)
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        await AddTask(fixture, setup);
        using (HttpResponseMessage response = await Submit(fixture.Client("workload-b"), fixture, setup,
            new(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract, "{\"Value\":\"worker\"}")))
        {
            await Receipt(response);
        }
        ManagementSchedulerRunCapsule capsule = (await Capsules(fixture)).Single();
        string registration = await HistoryRegistration(fixture, "workload-a");
        await fixture.StartReplicaAsync(selectSecurity: original => NativeGrants(original,
            original.Grants.Concat(AdmissionGrants()).Concat(new[]
            {
                Grant("workload-a", SchedulerAuthority.WorkerAdmit, SchedulerAuthority.RunResource),
                Grant("workload-a", SchedulerAuthority.WorkerReport, SchedulerAuthority.RunResource)
            }).ToArray()));
        await fixture.StartReplicaAsync(selectSecurity: original => NativeGrants(original,
            original.Grants.Concat(AdmissionGrants()).Concat(new[]
            {
                Grant("workload-a", SchedulerAuthority.WorkerLateReport, SchedulerAuthority.RunResource),
                Grant("workload-b", SchedulerAuthority.WorkerLateReport, SchedulerAuthority.RunResource)
            }).ToArray()));
        var build = new ManagementWorkerBuildReference("1.0.0", "observed-build-A", "observed-handler-A");
        var admission = new ManagementSchedulerAttemptCommand(1, Guid.NewGuid().ToString("D"), registration,
            "execution", capsule.ExecutionContract, build, "1", Guid.NewGuid().ToString("D"));
        string run = "applications/" + fixture.ApplicationA + "/scheduler/runs/" + capsule.RunId;
        ManagementSchedulerAttemptAdmission accepted = await HistorySend<ManagementSchedulerAttemptAdmission>(
            fixture.Client("workload-a", 2), HttpMethod.Post, run + "/attempts", admission);
        Assert.AreEqual("admitted", accepted.Disposition);
        string report = run + "/attempts/" + admission.AttemptId + "/report";
        var entered = new ManagementSchedulerAttemptReport(1, "2", Timestamp(), "entered");
        using (HttpResponseMessage denied = await HistoryRequest(fixture.Client("workload-a", 3), HttpMethod.Put, report, entered))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode, "Late-original authority grants no entry observation.");
        }
        // These are authenticated worker observations; this case does not claim a business callback
        // executed. The separate typed-original test performs the real application transaction.
        ManagementReportReceipt? enteredReceipt = retainedEntry ? null
            : await HistorySend<ManagementReportReceipt>(fixture.Client("workload-a", 2), HttpMethod.Put, report, entered);
        if (closeBeforeSettlement)
        {
            using HttpResponseMessage close = await fixture.Client("workload-a").DeleteAsync("registrations/" + registration);
            Assert.AreEqual(HttpStatusCode.OK, close.StatusCode, await close.Content.ReadAsStringAsync());
        }
        using (HttpResponseMessage wrongEntryOwner = await HistoryRequest(fixture.Client("workload-b", 3), HttpMethod.Put, report, entered))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, wrongEntryOwner.StatusCode);
        }
        if (retainedEntry)
        {
            await AssertClosedOriginalHasNoAcceptedEntryReportAsync(fixture, capsule, admission, accepted.Attempt!);
        }
        // Losing the entry receipt cannot block cleanup after only late authority
        // remains. An explicitly closed original may also deliver its first retained
        // entry observation; this must never project as a currently running callback.
        ManagementReportReceipt entryReplay = await HistorySend<ManagementReportReceipt>(fixture.Client("workload-a", 3), HttpMethod.Put, report, entered);
        Assert.AreEqual(retainedEntry ? "accepted" : "replayed", entryReplay.Disposition);
        Assert.AreEqual("2", entryReplay.SubmittedSequence);
        Assert.AreEqual("2", entryReplay.AcceptedSequence);
        if (enteredReceipt is not null)
        {
            Assert.AreEqual(enteredReceipt.ReceivedAtUtc, entryReplay.ReceivedAtUtc);
        }
        if (retainedEntry)
        {
            ManagementSchedulerRunDetail historical = await HistoryGet<ManagementSchedulerRunDetail>(fixture.Client("operator-a", 2), run);
            Assert.AreEqual("outcomeUnknown", historical.Run.State);
            Assert.AreEqual("interrupted", historical.Attempts.Single().State);
            Assert.AreEqual("1", historical.Run.AttemptCount);
            Assert.AreEqual(admission.AcquisitionId, historical.Attempts.Single().AcquisitionId);
            Assert.AreEqual(entered.ObservedAtUtc, historical.Attempts.Single().EnteredAtUtc);
            Assert.IsTrue(historical.Attempts.Single().CallbackEntered);
            Assert.IsNull(historical.Attempts.Single().CallbackSettled);
            Assert.IsNull(historical.Attempts.Single().CleanupSucceeded);
            Assert.IsNull(historical.Attempts.Single().BusinessCompletion);
            Assert.AreEqual(1L, await Rows(fixture, "scheduler_attempt"), "A retained observation cannot admit a new callback or attempt.");
        }
        var altered = entered with
        {
            ObservedAtUtc = ManagementSchedulerCalendarProvider.Timestamp(DateTimeOffset.Parse(entered.ObservedAtUtc, CultureInfo.InvariantCulture).AddTicks(1))
        };
        using (HttpResponseMessage conflict = await HistoryRequest(fixture.Client("workload-a", 3), HttpMethod.Put, report, altered))
        {
            Assert.AreEqual(HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.AreEqual("management.scheduler.sequence_conflict", (await ManagementServiceTests.Decode<ManagementProblem>(conflict)).Code);
        }
        Assert.AreEqual(entryReplay with
        {
            Disposition = "replayed"
        },
            await HistorySend<ManagementReportReceipt>(fixture.Client("workload-a", 3), HttpMethod.Put, report, entered));
        Assert.AreEqual(1L, await AdmissionLimitScalar(fixture,
            $"SELECT business_attempts_used::bigint FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id='{capsule.RunId}'::uuid"),
            "Replays and changed digests cannot create another business entry.");
        var settled = new ManagementSchedulerAttemptReport(1, "3", Timestamp(), "settled", "succeeded", "committed", true, true);
        await HistorySend<ManagementReportReceipt>(fixture.Client("workload-a", closeBeforeSettlement ? 3 : 2), HttpMethod.Put, report, settled);
        if (!closeBeforeSettlement)
        {
            using HttpResponseMessage close = await fixture.Client("workload-a").DeleteAsync("registrations/" + registration);
            Assert.AreEqual(HttpStatusCode.OK, close.StatusCode, await close.Content.ReadAsStringAsync());
        }
        ManagementSchedulerAttemptReport late = settled with
        {
            Sequence = "4",
            ObservedAtUtc = Timestamp()
        };
        using (HttpResponseMessage ordinaryClosed = await HistoryRequest(fixture.Client("workload-a", 2), HttpMethod.Put, report, late))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, ordinaryClosed.StatusCode);
        }
        using (HttpResponseMessage wrongOwner = await HistoryRequest(fixture.Client("workload-b", 3), HttpMethod.Put, report, late))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, wrongOwner.StatusCode);
        }
        // A later original observation makes this an immutable delayed entry fact,
        // rather than permission for the late-only subject to record fresh entry.
        ManagementReportReceipt delayed = await HistorySend<ManagementReportReceipt>(fixture.Client("workload-a", 3), HttpMethod.Put, report, entered);
        Assert.AreEqual("replayed", delayed.Disposition);
        Assert.AreEqual("2", delayed.SubmittedSequence);
        Assert.AreEqual("3", delayed.AcceptedSequence);
        await HistorySend<ManagementReportReceipt>(fixture.Client("workload-a", 3), HttpMethod.Put, report, late);
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_attempt"));
    }

    private static async Task AssertClosedOriginalHasNoAcceptedEntryReportAsync(ManagementHostFixture fixture,
        ManagementSchedulerRunCapsule capsule, ManagementSchedulerAttemptCommand admission, ManagementSchedulerAttempt admitted)
    {
        await using (var command = fixture.Source.CreateCommand($"""
            SELECT r.closed_at IS NOT NULL,a.report_sequence,a.report_digest IS NULL,a.body
            FROM {AdmissionLimitTable(fixture, "management_registration")} r
            JOIN {AdmissionLimitTable(fixture, "scheduler_attempt")} a ON a.run_id=@run AND a.attempt_id=@attempt
            WHERE r.registration_id=@registration
            """))
        {
            command.Parameters.AddWithValue("run", Guid.Parse(capsule.RunId));
            command.Parameters.AddWithValue("attempt", Guid.Parse(admission.AttemptId));
            command.Parameters.AddWithValue("registration", Guid.Parse(admission.RegistrationId));
            await using var row = await command.ExecuteReaderAsync();
            Assert.IsTrue(await row.ReadAsync());
            Assert.IsTrue(row.GetBoolean(0), "The original native registration is explicitly closed.");
            Assert.AreEqual(0L, row.GetInt64(1), "No worker report has been accepted; native report sequence starts at zero.");
            Assert.IsTrue(row.GetBoolean(2));
            ManagementSchedulerAttempt original = ManagementSchedulerWire.DecodeResponse<ManagementSchedulerAttempt>(row.GetFieldValue<byte[]>(3))!;
            Assert.AreEqual("1", original.Sequence, "The separate admission observation is body sequence one.");
            Assert.AreEqual("admitted", original.State);
            Assert.IsNull(original.CallbackEntered);
            Assert.IsNull(original.EnteredAtUtc);
            Assert.IsNull(original.CallbackSettled);
            Assert.IsNull(original.BusinessCompletion);
        }
        await using ILocalTransaction read = await fixture.Transactions.BeginAsync("management");
        ManagementSchedulerExecutionIdentity identity = capsule.ExecutionIdentity;
        var owner = new ManagementRegistrationOwner(identity.Application, identity.Environment, identity.Issuer, identity.Subject, new("notProvided"));
        SchedulerWorkerAuthority? native = await fixture.CreateSetupStore().ReadSchedulerWorkerAuthorityAsync(read.Context, owner,
            admission.RegistrationId, admission.Build, admitted.EffectivePolicy, fixture.Options.Scheduler!, CancellationToken.None, requireLive: false);
        Assert.IsNotNull(native);
        Assert.IsTrue(native.RegistrationClosed, "The actual server projection must retain explicit closure.");
    }

    private static CapabilityGrant HistoryGrant(string subject, string capability, string type, string identifier)
        => new(ManagementHostFixture.Profile, capability, EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
            subject: new(ManagementHostFixture.Issuer, subject), resourceSelection: CapabilityResourceSelection.ExactResource,
            resourceType: type, resourceIdentifier: identifier);

    private static async Task<string> HistoryRegistration(ManagementHostFixture fixture, string subject)
    {
        await using var command = fixture.Source.CreateCommand($"""
            SELECT registration_id FROM {AdmissionLimitTable(fixture, "management_registration")}
            WHERE subject=@subject AND closed_at IS NULL ORDER BY registered_at DESC LIMIT 1
            """);
        command.Parameters.AddWithValue("subject", subject);
        return ((Guid)(await command.ExecuteScalarAsync())!).ToString("D");
    }

    private static async Task<T> HistoryGet<T>(HttpClient client, string path) where T : class
    {
        using HttpResponseMessage response = await client.GetAsync(path);
        return await HistoryDecode<T>(response);
    }

    private static async Task<T> HistorySend<T>(HttpClient client, HttpMethod method, string path, object value) where T : class
    {
        using HttpResponseMessage response = await HistoryRequest(client, method, path, value);
        return await HistoryDecode<T>(response);
    }

    private static async Task<HttpResponseMessage> HistoryRequest(HttpClient client, HttpMethod method, string path, object value)
    {
        byte[] bytes = value switch
        {
            ManagementSchedulerAttemptCommand command => ManagementSchedulerWire.EncodeRequest(command),
            ManagementSchedulerAttemptReport report => ManagementSchedulerWire.EncodeRequest(report),
            ManagementSchedulerReconciliationCommand reconcile => ManagementSchedulerWire.EncodeRequest(reconcile),
            _ => throw new ArgumentException("Use one fixed Scheduler worker command.", nameof(value))
        };
        using var request = new HttpRequestMessage(method, path) { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new("application/json");
        return await client.SendAsync(request);
    }

    private static async Task<T> HistoryDecode<T>(HttpResponseMessage response) where T : class
    {
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        T? decoded = ManagementSchedulerWire.DecodeResponse<T>(await response.Content.ReadAsByteArrayAsync());
        Assert.IsNotNull(decoded);
        return decoded;
    }
}
