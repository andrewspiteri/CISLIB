using System.Text.Json;
using CIS.Configuration;
using CIS.Coordination;
using CIS.Jobs;
using CIS.Management;
using CIS.Messaging;
using CIS.Security;
using CIS.Transactions;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    private static readonly TimeSpan NativeWorkerDeadline = TimeSpan.FromSeconds(20);

    [TestMethod]
    public async Task NativeWorkerUsesTheActualWorkloadCompleteResourceGrantOriginalOperationAndSameResolvedHandler()
    {
        await using WorkerSetup setup = await PrepareNativeWorker(sibling: true);
        ManagementSchedulerRunCapsule capsule = setup.Capsules.Single(item => item.ResourceId == "account-alpha");
        AdmittedJobRun run = setup.Source.CreateRun(capsule, NativeWorkerJob);
        Assert.IsNull(run.ScheduledAtUtc, "An application event requires no fabricated calendar instant or descriptor.");
        ScheduledJobResult result = await new ScheduledJobDispatcher(setup.Jobs).DispatchAsync(run).WaitAsync(NativeWorkerDeadline);
        Assert.AreEqual(ScheduledJobOutcome.Completed, result.Outcome, result.ReasonCode);
        Assert.AreEqual(TransactionOutcome.Committed, result.Completion!.Outcome);
        Assert.AreEqual(1, setup.Probe.Calls);
        Assert.IsTrue(setup.Probe.HandlerCreatedAfterAcquisition);
        Assert.AreEqual(setup.Probe.ConstructedHandler, setup.Probe.InvokedHandler);
        CollectionAssert.AreEqual(new[] { 1, 2 }, setup.Probe.DisposedScopes);
        Assert.AreEqual(NativeWorkerSubject, setup.Probe.NativeCaller!.Subject.Identifier);
        Assert.AreEqual(ManagementHostFixture.Issuer, setup.Probe.NativeCaller.Subject.Issuer);
        Assert.AreEqual(EnvironmentOptions.ApplicationName, setup.Probe.NativeCaller.Application);
        Assert.AreEqual(EnvironmentOptions.EnvironmentName, setup.Probe.NativeCaller.Environment);
        Assert.AreSame(run.Operation, setup.Probe.Context!.AdmittedRun!.Operation);
        ManagementSchedulerJobAttemptEntry entry = setup.Source.GetAttempt(run);
        JobWorkerBuildIdentity build = JobWorkerBuildIdentity.Capture("1.0.0", setup.Probe.ActualHandler!);
        Assert.AreEqual(build.BuildId, entry.AdmissionCommand!.Build.BuildId);
        Assert.AreEqual(build.HandlerId, entry.AdmissionCommand.Build.HandlerId);
        Assert.AreEqual(setup.Probe.Context.Lease.Grant.Acquisition.AcquisitionId.ToString("D"), entry.AdmissionCommand.AcquisitionId);
        ManagementSchedulerRunDetail detail = await NativeWorkerDetail(setup, capsule);
        Assert.AreEqual("succeeded", detail.Run.State);
        Assert.AreEqual("committed", detail.Attempts.Single().BusinessCompletion);
        Assert.IsTrue(detail.Attempts.Single().CallbackSettled);
        Assert.IsTrue(detail.Attempts.Single().CleanupSucceeded);
        Assert.IsNotNull(detail.Attempts.Single().EnteredAtUtc);
        Assert.AreEqual(1L, await Rows(setup.Fixture, "native_worker_effect"));

        ManagementSchedulerRunCapsule sibling = setup.Capsules.Single(item => item.ResourceId == "account-beta");
        ScheduledJobResult denied = await new ScheduledJobDispatcher(setup.Jobs)
            .DispatchAsync(setup.Source.CreateRun(sibling, NativeWorkerJob)).WaitAsync(NativeWorkerDeadline);
        Assert.AreEqual(ScheduledJobOutcome.Unauthorized, denied.Outcome);
        await using var wrongOwner = new JobRuntime(new JobCatalog([new("alpha", "native", "Native")], [setup.Binding]),
            new NativeWorkerScopes(setup.Fixture, NativeWorkerDeniedSubject, setup.Probe), setup.Jobs.Configuration, setup.Source);
        await wrongOwner.StartAsync();
        Assert.AreEqual(ScheduledJobOutcome.Unauthorized, (await new ScheduledJobDispatcher(wrongOwner)
            .DispatchAsync(setup.Source.CreateRun(sibling, NativeWorkerJob)).WaitAsync(NativeWorkerDeadline)).Outcome);
        Assert.AreEqual(1, setup.Client.Admissions);
        Assert.AreEqual(1, setup.Probe.Calls);
        Assert.AreEqual(1L, await Rows(setup.Fixture, "scheduler_attempt"));
        Assert.ThrowsExactly<ArgumentException>(() => setup.Source.CreateRun(capsule,
            new(NativeWorkerJob.OwnerApplication, "job", "alpha", NativeWorkerJob.DefinitionId, "2")));
    }

    [TestMethod]
    public async Task NativeWorkerReadsDetachedOldCapturedSettingsWithoutChangingItsNewerLiveRootAndRefusesUnsupportedSemantics()
    {
        await using WorkerSetup setup = await PrepareNativeWorker();
        ConfigurationEntry entry = setup.Probe.LiveEntry;
        var pipeline = new ConfigurationValuePipeline();
        using JsonDocument baseline = JsonDocument.Parse("{\"Greeting\":\"live original\",\"Enabled\":true}");
        pipeline.Apply(entry, pipeline.Prepare(entry, null, baseline.RootElement), CancellationToken.None, () => false, initial: true);
        int changes = 0;
        ((NativeWorkerSettings)entry.Instance).ConfigurationChanged += (_, _) => changes++;
        using JsonDocument replacement = JsonDocument.Parse("{\"Greeting\":\"live newer values\",\"Enabled\":true}");
        Assert.IsTrue(pipeline.Apply(entry, pipeline.Prepare(entry, null, replacement.RootElement), CancellationToken.None, () => false));
        long revision = entry.Revision;
        Assert.AreEqual(1L, revision);
        int changesBeforeDispatch = changes;
        ManagementSchedulerRunCapsule capsule = setup.Capsules.Single();
        ScheduledJobResult result = await new ScheduledJobDispatcher(setup.Jobs)
            .DispatchAsync(setup.Source.CreateRun(capsule, NativeWorkerJob)).WaitAsync(NativeWorkerDeadline);
        Assert.AreEqual(ScheduledJobOutcome.Completed, result.Outcome, result.ReasonCode);
        Assert.AreEqual("captured old values", setup.Probe.Captured!.Greeting);
        Assert.AreEqual("live newer values", setup.Probe.Live!.Greeting);
        Assert.AreEqual("live newer values", setup.Probe.LiveGreetingAtEntry);
        Assert.AreNotSame(setup.Probe.Live, setup.Probe.Captured);
        Assert.AreSame(entry.Instance, setup.Probe.Live);
        Assert.AreEqual(revision, entry.Revision);
        Assert.AreEqual(changesBeforeDispatch, changes, "Reading a detached admitted snapshot does not publish a live Configuration update.");

        var unsupported = new MessageContract("native.worker.execution", 2);
        JobHandlerBinding future = setup.Binding.WithExecutionContract(new(unsupported, [unsupported], [], operationName: "NativeWorkerDebit")
        {
            OriginalResultContract = capsule.OriginalResultContract
        });
        await using var runtime = new JobRuntime(new JobCatalog([new("alpha", "native", "Native")], [future]),
            new NativeWorkerScopes(setup.Fixture, NativeWorkerSubject, setup.Probe), setup.Jobs.Configuration, setup.Source);
        await runtime.StartAsync();
        ScheduledJobResult refused = await new ScheduledJobDispatcher(runtime)
            .DispatchAsync(setup.Source.CreateRun(capsule, NativeWorkerJob)).WaitAsync(NativeWorkerDeadline);
        Assert.AreEqual(ScheduledJobOutcome.Unsupported, refused.Outcome);
        Assert.AreEqual(1, setup.Client.Admissions);
        Assert.AreEqual(1, setup.Probe.Calls);
        Assert.AreEqual(1L, await Rows(setup.Fixture, "native_worker_effect"));
    }

    [TestMethod]
    public async Task NativeWorkerRechecksAfterHeldDurableAdmissionAndJoinsUncooperativeCallbackThenActualScopeCleanup()
    {
        await using (WorkerSetup beforeEntry = await PrepareNativeWorker(holdAdmission: true))
        {
            ManagementSchedulerRunCapsule capsule = beforeEntry.Capsules.Single();
            Task<ScheduledJobResult> dispatch = new ScheduledJobDispatcher(beforeEntry.Jobs)
                .DispatchAsync(beforeEntry.Source.CreateRun(capsule, NativeWorkerJob));
            await beforeEntry.Client.Admitted.Task.WaitAsync(NativeWorkerDeadline);
            beforeEntry.Gate.Set(new(ManagedWorkAdmissionState.ContinuingOnly, false, 2));
            beforeEntry.Client.Release.TrySetResult();
            Assert.AreEqual(ScheduledJobOutcome.Deferred, (await dispatch.WaitAsync(NativeWorkerDeadline)).Outcome);
            Assert.AreEqual(0, beforeEntry.Probe.Calls);
            Assert.AreEqual(0L, await Rows(beforeEntry.Fixture, "native_worker_effect"));
            ManagementSchedulerAttempt attempt = (await NativeWorkerDetail(beforeEntry, capsule)).Attempts.Single();
            Assert.IsNull(attempt.EnteredAtUtc);
            Assert.AreEqual("notCommitted", attempt.BusinessCompletion);
            Assert.IsTrue(attempt.CallbackSettled);
            Assert.IsTrue(attempt.CleanupSucceeded);
            Assert.AreEqual(0, beforeEntry.Jobs.CaptureStatus().DutyReservations);
        }
        await using WorkerSetup entered = await PrepareNativeWorker(holdCallback: true, holdCleanup: true);
        ManagementSchedulerRunCapsule original = entered.Capsules.Single();
        using var cancellation = new CancellationTokenSource();
        Task<ScheduledJobResult> work = new ScheduledJobDispatcher(entered.Jobs)
            .DispatchAsync(entered.Source.CreateRun(original, NativeWorkerJob), cancellation.Token);
        await entered.Probe.CallbackStarted.Task.WaitAsync(NativeWorkerDeadline);
        await entered.Client.EnteredConfirmed.Task.WaitAsync(NativeWorkerDeadline);
        cancellation.Cancel();
        entered.Gate.Set(new(ManagedWorkAdmissionState.ContinuingOnly, false, 2));
        Task stopping = entered.Jobs.StopAsync();
        Assert.IsFalse(work.IsCompleted);
        Assert.IsFalse(stopping.IsCompleted);
        Assert.AreEqual(1, entered.Jobs.CaptureStatus().ActiveScheduledInvocations);
        Assert.AreEqual(1, entered.Jobs.CaptureStatus().DutyReservations);
        Assert.IsFalse((await NativeWorkerDetail(entered, original)).Attempts.Single().CallbackSettled == true);
        entered.Probe.CallbackRelease.TrySetResult();
        await entered.Probe.CleanupStarted.Task.WaitAsync(NativeWorkerDeadline);
        Assert.IsFalse(work.IsCompleted);
        Assert.IsFalse(stopping.IsCompleted);
        Assert.AreEqual(1, entered.Jobs.CaptureStatus().ActiveScheduledInvocations);
        Assert.AreEqual(1, entered.Jobs.CaptureStatus().DutyReservations);
        Assert.AreEqual(1L, await Rows(entered.Fixture, "native_worker_effect"));
        Assert.IsFalse((await NativeWorkerDetail(entered, original)).Attempts.Single().CleanupSucceeded == true);
        entered.Probe.CleanupRelease.TrySetResult();
        ScheduledJobResult completed = await work.WaitAsync(NativeWorkerDeadline);
        Assert.AreEqual(ScheduledJobOutcome.Completed, completed.Outcome, completed.ReasonCode);
        Assert.AreEqual(TransactionOutcome.Committed, completed.Completion!.Outcome);
        await stopping.WaitAsync(NativeWorkerDeadline);
        Assert.AreEqual(0, entered.Jobs.CaptureStatus().DutyReservations);
        ManagementSchedulerAttempt settled = (await NativeWorkerDetail(entered, original)).Attempts.Single();
        Assert.IsTrue(settled.CallbackSettled);
        Assert.IsTrue(settled.CleanupSucceeded);
        Assert.AreEqual("committed", settled.BusinessCompletion);
        Assert.AreEqual(1, entered.Client.Admissions);
        Assert.AreEqual(1, entered.Probe.Calls);
    }

    private static Task<ManagementSchedulerRunDetail> NativeWorkerDetail(WorkerSetup setup, ManagementSchedulerRunCapsule capsule)
        => HistoryGet<ManagementSchedulerRunDetail>(setup.Fixture.Client("operator-a"),
            "applications/" + capsule.ApplicationId + "/scheduler/runs/" + capsule.RunId);
}
