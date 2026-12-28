using CIS.Heartbeat;
using CIS.Jobs;
using CIS.Management;
using CIS.Management.Service.Persistence;
using CIS.Management.Service.Scheduler;
using Microsoft.Extensions.DependencyInjection;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    public async Task NativeHundredsOfIdleJobsAndTasksRetainBoundedOwnersAndHistoryBeforeOneActualEffect()
    {
        var admission = new ManagedWorkAdmission();
        await using WorkerSetup setup = await PrepareNativeWorker(managedAdmission: admission, unboundSource: true,
            idleJobCount: 200, createInitialOccurrence: false);
        ManagementHostFixture fixture = setup.Fixture;
        PostgreSqlManagementStore store = fixture.CreateSetupStore();
        ManagementSchedulerOptions selected = fixture.Options.Scheduler!;
        ManagementCapabilityKey[] installed = selected.Definitions.Where(item => item.Key.Kind == "job")
            .Select(item => item.Key).ToArray();
        IReadOnlyList<ManagementSchedulerTask> tasks = await NativeIdleTasks(store, setup.Probe.ApplicationId);
        Assert.HasCount(201, installed);
        Assert.AreEqual(201, setup.Catalog.Count);
        Assert.AreEqual(201, setup.Jobs.Configuration.Jobs.Count);
        Assert.HasCount(201, tasks);
        CollectionAssert.AreEquivalent(installed, tasks.Select(item => item.Definition.Job).ToArray());
        CollectionAssert.AreEquivalent(installed.Select(item => (item.ExecutionScope, item.DefinitionId)).ToArray(),
            setup.Catalog.Bindings.Keys.ToArray());
        Assert.IsTrue(tasks.All(item => item.State == "active" && item.ActiveRevision == item.DesiredRevision));
        Assert.IsTrue(setup.Jobs.Configuration.Jobs.Values.All(item => item.Enabled));

        ManagementSchedulerTask main = tasks.Single(item => item.Definition.Job == NativeWorkerJob);
        var sources = tasks.GroupBy(item => item.Definition.Trigger.TriggerId).ToArray();
        Assert.HasCount(5, sources);
        Assert.AreEqual(1, sources.Single(group => group.Key == main.Definition.Trigger.TriggerId).Count());
        Assert.IsTrue(sources.Where(group => group.Key != main.Definition.Trigger.TriggerId).All(group => group.Count() == 50));
        var sourceNames = new List<string>();
        foreach (var source in sources)
        {
            ManagementSchedulerTrigger actual = (await store.ReadSchedulerTriggerAsync(fixture.ApplicationB,
                source.Key, CancellationToken.None)).Value!;
            Assert.AreEqual("enabled", actual.State);
            Assert.AreEqual(ProviderKey, actual.Definition.Provider);
            sourceNames.Add(actual.Definition.Name);
        }
        CollectionAssert.AreEquivalent(new[] { "Native worker source", "Idle native source 0", "Idle native source 1",
            "Idle native source 2", "Idle native source 3" }, sourceNames);

        // The selected native Heartbeat owner has a long initial delay. These eight
        // explicit callbacks exercise the real HTTP/SQL rescan path without claiming
        // another automatic-wakeup qualification (the accepted WORK-162 cases own it).
        await using var worker = new ManagementSchedulerWorker(setup.Client, setup.Client, setup.Catalog,
            setup.Jobs, setup.Source, admission, fixture.Services().GetRequiredService<IHeartbeatOwnerFactory>(),
            new(installed, "1.0.0", scanInterval: TimeSpan.FromDays(1), pageSize: 100, maximumDispatchesPerWake: 1));
        await using ManagementRegistration registration = NativeManagedRegistration(setup, admission, worker, setup.Catalog, setup.Jobs);
        await registration.StartAsync().WaitAsync(NativeWorkerDeadline);
        Assert.IsTrue(admission.TryAdmit());
        Assert.IsTrue(worker.IsReady);
        Assert.IsTrue(setup.Client.ResponsibilityPageSizes.Count(size => size == 1) >= 1,
            "Bootstrap must make a real native one-item responsibility read before opening managed admission.");
        int originalScans = setup.Client.ResponsibilityPageSizes.Count(size => size == 100);
        Assert.HasCount(201, worker.CaptureCapabilities());
        Assert.IsTrue(worker.CaptureCapabilities().All(item => item.Availability == "available"));
        JobRuntimeStatus idle = setup.Jobs.CaptureStatus();
        AssertNativeIdleRuntime(idle);
        Assert.IsEmpty(setup.Jobs.CaptureSnapshot());
        string retainedDefinitions = await PreAdmissionRows(fixture);
        long registrations = await Rows(fixture, "management_registration");
        string[] reportedCounts = await NativeIdleReportedCounts(fixture);
        long wakeups = await Wakeups(fixture);
        Assert.AreEqual(0L, wakeups);
        long[] before = await NativeIdleHistoryCounts(fixture);
        CollectionAssert.AreEqual(new long[before.Length], before);

        for (int scan = 0; scan < 8; scan++)
        {
            Assert.IsTrue(await worker.OnElapsedAsync(CancellationToken.None));
            Assert.AreEqual(originalScans + scan + 1, setup.Client.ResponsibilityPageSizes.Count(size => size == 100),
                "Every explicit idle callback must complete its real native page-100 responsibility request.");
            ManagementSchedulerWorkerStatus observed = worker.CaptureStatus();
            Assert.IsTrue(observed.IsReady);
            Assert.AreEqual(0, observed.ScannedRuns);
            Assert.AreEqual(0, observed.IncompatibleRuns);
            Assert.AreEqual(0, observed.UnknownRuns);
            Assert.IsNull(observed.LastFailure);
            Assert.AreEqual(idle, setup.Jobs.CaptureStatus());
            Assert.IsEmpty(setup.Jobs.CaptureSnapshot());
        }
        Assert.AreEqual(registrations, await Rows(fixture, "management_registration"));
        CollectionAssert.AreEqual(reportedCounts, await NativeIdleReportedCounts(fixture));
        Assert.AreEqual(wakeups, await Wakeups(fixture));
        CollectionAssert.AreEqual(before, await NativeIdleHistoryCounts(fixture));
        Assert.AreEqual(retainedDefinitions, await PreAdmissionRows(fixture));
        Assert.AreEqual(0, setup.Client.Admissions);
        Assert.AreEqual(8, setup.Client.ResponsibilityPageSizes.Count(size => size == 100) - originalScans);
        Assert.IsTrue(setup.Client.ResponsibilityPageSizes.All(size => size is 1 or 100));
        Assert.AreEqual(0, setup.Probe.Scopes);
        Assert.AreEqual(0, setup.Probe.Calls);
        Assert.IsNull(setup.Probe.ActualHandler);
        Assert.AreEqual(Guid.Empty, setup.Probe.ConstructedHandler);

        var sourceSetup = new AdmissionSetup(store, selected, main.Definition.Trigger.TriggerId,
            main.Definition.JobConfiguration, main.Definition.TriggerConfiguration!);
        using (HttpResponseMessage response = await Submit(fixture.Client("workload-b"), fixture, sourceSetup,
            new(1, Guid.NewGuid().ToString("D"), Timestamp(), EventContract, "{\"Value\":\"one active native input\"}")))
        {
            ManagementSchedulerEventReceipt receipt = await Receipt(response);
            Assert.AreEqual("accepted", receipt.Disposition);
            // The genuine producer can submit this source, but has no target RunRead
            // grant. Acceptance must not disclose either target identifiers or count.
            Assert.IsNull(receipt.RunIds);
            Assert.IsNull(receipt.RunCount);
        }
        // OnElapsed joins the actual dispatch, callback, native report and execution scope.
        Assert.IsTrue(await worker.OnElapsedAsync(CancellationToken.None).WaitAsync(NativeWorkerDeadline));
        ManagementSchedulerRunCapsule capsule = (await Capsules(fixture)).Single();
        ManagementSchedulerRunDetail detail = await NativeWorkerDetail(setup, capsule);
        Assert.AreEqual(NativeWorkerJob, capsule.Job);
        Assert.AreEqual(main.TaskId, capsule.TaskId);
        Assert.AreEqual("succeeded", detail.Run.State);
        Assert.HasCount(1, detail.Attempts);
        Assert.IsTrue(detail.Attempts.Single().CallbackEntered);
        Assert.IsTrue(detail.Attempts.Single().CallbackSettled);
        Assert.IsTrue(detail.Attempts.Single().CleanupSucceeded);
        Assert.AreEqual(1, setup.Client.Admissions);
        Assert.AreEqual(1, setup.Probe.Calls);
        Assert.AreEqual(2, setup.Probe.Scopes);
        Assert.AreEqual(1L, await Rows(fixture, "native_worker_effect"));
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_event"));
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_run"));
        Assert.AreEqual(1L, await Rows(fixture, "scheduler_attempt"));
        Assert.AreEqual(wakeups + 1, await Wakeups(fixture));
        AssertNativeIdleRuntime(setup.Jobs.CaptureStatus());
        Assert.HasCount(1, setup.Jobs.CaptureSnapshot());
        Assert.AreEqual(201, setup.Catalog.Count);
        IReadOnlyList<ManagementSchedulerTask> retainedTasks = await NativeIdleTasks(store, setup.Probe.ApplicationId);
        Assert.HasCount(201, retainedTasks);
        Assert.IsTrue(retainedTasks.All(item => item.State == "active" && item.ActiveRevision == item.DesiredRevision));
        CollectionAssert.AreEquivalent(tasks.Select(item => item.TaskId).ToArray(), retainedTasks.Select(item => item.TaskId).ToArray());
    }

    private static void AssertNativeIdleRuntime(JobRuntimeStatus status)
    {
        Assert.IsTrue(status.Started);
        Assert.IsFalse(status.Stopping);
        Assert.AreEqual(0, status.ContinuousDuties);
        Assert.AreEqual(0, status.DutyReservations);
        Assert.AreEqual(0, status.InvocationReservations);
        Assert.AreEqual(0, status.ActiveContinuousInvocations);
        Assert.AreEqual(0, status.ActiveScheduledInvocations);
        Assert.AreEqual(0, status.PendingDispatches);
        Assert.IsNull(status.LastCleanupDiagnostic);
    }

    private static async Task<IReadOnlyList<ManagementSchedulerTask>> NativeIdleTasks(PostgreSqlManagementStore store, string applicationId)
    {
        var tasks = new List<ManagementSchedulerTask>();
        string? after = null;
        do
        {
            ManagementStoreResult<IReadOnlyList<ManagementSchedulerTask>> page = await store.ReadSchedulerTasksAsync(applicationId,
                after, 100, CancellationToken.None);
            Assert.IsNotNull(page.Value);
            tasks.AddRange(page.Value);
            after = page.HasMore ? page.Value.Last().TaskId : null;
        } while (after is not null);
        return tasks;
    }

    private static async Task<long[]> NativeIdleHistoryCounts(ManagementHostFixture fixture)
    {
        string[] tables = ["scheduler_event", "scheduler_run", "scheduler_run_capsule", "scheduler_attempt", "native_worker_effect"];
        var counts = new List<long>();
        foreach (string table in tables)
        {
            counts.Add(await Rows(fixture, table));
        }
        return counts.ToArray();
    }

    private static Task<string[]> NativeIdleReportedCounts(ManagementHostFixture fixture)
        => HistoryStoreStrings(fixture, $"""
            SELECT concat_ws('/',count(*),count(observation_body),count(inventory_body))
            FROM {AdmissionLimitTable(fixture, "management_registration")}
            """);
}
