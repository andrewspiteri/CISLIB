using System.Globalization;
using CIS.Management;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    public async Task NativeFirstEnteredSafeFailureUsesCapturedInitialRetryDelayWithoutDoubleCharging()
    {
        ManagementSchedulerOptions selected = Deployment();
        await using ManagementHostFixture fixture = await ManagementHostFixture.CreateAsync(start: false,
            configuration: ManagementConfigurationCatalogTests.Deployment(), scheduler: selected);
        AdmissionSetup setup = await Prepare(fixture, selected);
        string taskId = Guid.NewGuid().ToString("D");
        var draft = new ManagementSchedulerTaskDraft("Captured retry timing", new(fixture.ApplicationB, setup.TriggerId), JobKey,
            new("constant", "customer-set"), [new("/Value", "field", SourcePath: "/Value")], setup.JobSettings, setup.TriggerSettings,
            Retry: ManagementSchedulerRetryPolicy.Automatic(), Enabled: true);
        ManagementStoreResult<ManagementSchedulerTaskPreview> preview = await setup.Store.PreviewSchedulerTaskAsync(fixture.ApplicationA,
            new(1, draft), selected, CancellationToken.None);
        Assert.IsTrue(preview.IsKnownCommitted, preview.Code);
        Assert.IsTrue(preview.Value!.Valid);
        await Effect(fixture, context => setup.Store.DecideSchedulerTaskAsync(context,
            new(fixture.ApplicationA, "*", true, new(1, taskId, draft, "Capture finite retry timing", preview.Value.TriggerETag, preview.Value.DraftDigest)),
            Editor, selected, CancellationToken.None));
        ManagementSchedulerTask task = (await setup.Store.ReadSchedulerTaskAsync(fixture.ApplicationA, taskId, CancellationToken.None)).Value!;
        await Effect(fixture, context => setup.Store.ChangeSchedulerTaskStateAsync(context,
            new(fixture.ApplicationA, taskId, task.ETag, new(1, "activate", "Activate captured retry policy")), Editor, selected, CancellationToken.None));
        using (HttpResponseMessage response = await Submit(fixture.Client("workload-b"), fixture, setup,
            new(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract, "{\"Value\":\"retry timing\"}")))
        {
            await Receipt(response);
        }
        ManagementSchedulerRunCapsule capsule = (await Capsules(fixture)).Single();
        string registration = await HistoryRegistration(fixture, "workload-a");
        await HistoryStoreReplica(fixture);
        HttpClient worker = fixture.Client("workload-a", 2);
        string path = "applications/" + fixture.ApplicationA + "/scheduler/runs/" + capsule.RunId;
        var command = new ManagementSchedulerAttemptCommand(1, Guid.NewGuid().ToString("D"), registration, "execution",
            capsule.ExecutionContract, new("1.0.0", "observed-retry-build", "observed-retry-handler"), "1");
        long charge = (await AdmissionLimitCatalog(setup, selected)).UsedBytes;
        Assert.AreEqual("admitted", (await HistorySend<ManagementSchedulerAttemptAdmission>(worker, HttpMethod.Post, path + "/attempts", command)).Disposition);
        string report = path + "/attempts/" + command.AttemptId + "/report";
        await HistorySend<ManagementReportReceipt>(worker, HttpMethod.Put, report,
            new ManagementSchedulerAttemptReport(1, "2", Timestamp(), "entered"));
        ManagementReportReceipt failed = await HistorySend<ManagementReportReceipt>(worker, HttpMethod.Put, report,
            new ManagementSchedulerAttemptReport(1, "3", Timestamp(), "settled", "failed", "notCommitted", true, true));
        ManagementSchedulerRunDetail retained = await HistoryGet<ManagementSchedulerRunDetail>(fixture.Client("operator-a", 2), path);
        Assert.AreEqual("retryPending", retained.Run.State);
        Assert.IsNotNull(retained.Run.NextAttemptAtUtc);
        DateTimeOffset next = DateTimeOffset.ParseExact(retained.Run.NextAttemptAtUtc, "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        DateTimeOffset received = DateTimeOffset.ParseExact(failed.ReceivedAtUtc, "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        Assert.AreEqual(TimeSpan.FromSeconds(5), next - received);
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_attempt"));
        Assert.AreEqual(1L, await AdmissionLimitScalar(fixture,
            $"SELECT business_attempts_used::bigint FROM {AdmissionLimitTable(fixture, "scheduler_run")} WHERE run_id='{capsule.RunId}'::uuid"));
        Assert.AreEqual(charge, (await AdmissionLimitCatalog(setup, selected)).UsedBytes);
    }
}
