using System.Net;
using CIS.Management;
using CIS.Management.Service.Scheduler;
using CIS.Management.Wire;
using CIS.Security;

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
    public async Task NativeLiveReportOnlyWorkerCanSettleWhileLateOnlyAuthorityCannotEnterOrBorrowAnotherRegistration()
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
        await HistorySend<ManagementReportReceipt>(fixture.Client("workload-a", 2), HttpMethod.Put, report, entered);
        var settled = new ManagementSchedulerAttemptReport(1, "3", Timestamp(), "settled", "succeeded", "committed", true, true);
        await HistorySend<ManagementReportReceipt>(fixture.Client("workload-a", 2), HttpMethod.Put, report, settled);
        using (HttpResponseMessage close = await fixture.Client("workload-a").DeleteAsync("registrations/" + registration))
        {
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
        await HistorySend<ManagementReportReceipt>(fixture.Client("workload-a", 3), HttpMethod.Put, report, late);
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_attempt"));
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
