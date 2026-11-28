using CIS.CommonTesting;
using CIS.Heartbeat;
using CIS.Jobs;
using CIS.Management;
using CIS.Messaging;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace CIS.Tests.IntegrationTests.Management;

public sealed partial class ManagementSchedulerAdmissionTests
{
    [TestMethod]
    public async Task NativeManagedWorkerBootstrapsTheInitiallyUnboundSourceAndRescansTheSamePendingRunAfterAnIncompatibleSession()
    {
        var firstGate = new ManagedWorkAdmission();
        await using WorkerSetup setup = await PrepareNativeWorker(managedAdmission: firstGate, unboundSource: true,
            selectBinding: binding => binding.WithExecutionContract(new(new("native.worker.execution", 2),
                [new("native.worker.execution", 2)], [], operationName: "NativeWorkerDebit")
            {
                OriginalResultContract = binding.ExecutionContract!.OriginalResultContract
            }));
        ManagementSchedulerRunCapsule original = setup.Capsules.Single();
        string[] capsuleBytes = await NativeManagedCapsules(setup.Fixture);
        string[] reservations = await NativeManagedReservations(setup.Fixture);
        Assert.IsFalse(firstGate.TryAdmit());
        Assert.ThrowsExactly<InvalidOperationException>(() => setup.Source.CreateRun(original, NativeWorkerJob));
        Assert.AreEqual(0, setup.Probe.Calls);
        Assert.AreEqual(0L, await Rows(setup.Fixture, "scheduler_attempt"));

        string firstRegistration;
        await using (ManagementSchedulerWorker worker = NativeManagedWorker(setup, setup.Jobs, setup.Source, setup.Catalog, firstGate))
        await using (ManagementRegistration registration = NativeManagedRegistration(setup, firstGate, worker, setup.Catalog, setup.Jobs))
        {
            Assert.IsFalse(worker.IsReady);
            await registration.StartAsync().WaitAsync(NativeWorkerDeadline);
            firstRegistration = registration.CaptureStatus().RegistrationId;
            Assert.IsTrue(firstGate.TryAdmit());
            Assert.IsTrue(worker.IsReady, "An incompatible old occurrence does not hold unrelated managed bootstrap closed.");
            Assert.AreEqual(firstRegistration, worker.CaptureStatus().RegistrationId);
            await NativeManagedUntil(() => Task.FromResult(worker.CaptureStatus().IncompatibleRuns > 0));
            ManagementSchedulerRunDetail retained = await NativeWorkerDetail(setup, original);
            Assert.AreEqual("pending", retained.Run.State);
            Assert.AreEqual("0", retained.Run.AttemptCount);
            Assert.AreEqual(original.RunId, retained.Run.RunId);
            Assert.AreEqual(original.EventId, retained.Run.EventId);
            Assert.AreEqual(original.Job, retained.Run.Job);
            Assert.AreEqual("noCompatibleWorkerVersion", retained.Run.WorkerWaitingReason);
            Assert.AreEqual(firstRegistration, retained.Run.WorkerWaitingRegistrationId);
            Assert.IsEmpty(retained.Attempts);
            Assert.AreEqual(0, setup.Client.Admissions);
            Assert.AreEqual(0, setup.Probe.Calls);
            Assert.AreEqual(0L, await Rows(setup.Fixture, "native_worker_effect"));
            CollectionAssert.AreEqual(capsuleBytes, await NativeManagedCapsules(setup.Fixture));
            CollectionAssert.AreEqual(reservations, await NativeManagedReservations(setup.Fixture));
            AdmittedJobRun retainedHandle = setup.Source.CreateRun(original, NativeWorkerJob);
            Assert.AreEqual(firstRegistration, setup.Source.GetAttempt(retainedHandle).RegistrationId);
            await registration.StopAsync().WaitAsync(NativeWorkerDeadline);
        }
        await setup.Jobs.StopAsync().WaitAsync(NativeWorkerDeadline);

        // A new genuine session binds only future handles. Neither a new event nor a replacement run is submitted.
        var nextGate = new ManagedWorkAdmission();
        ManagementSchedulerJobRunSource nextSource = ManagementSchedulerJobRunSource.CreateUnbound(setup.Client, "1.0.0");
        var nextCatalog = new JobCatalog([new(NativeWorkerJob.ExecutionScope, "native", "Native")], [setup.CompatibleBinding]);
        await using var nextJobs = new JobRuntime(nextCatalog, new NativeWorkerScopes(setup.Fixture, NativeWorkerSubject, setup.Probe),
            setup.Jobs.Configuration, nextSource, null, null, nextGate);
        await nextJobs.StartAsync();
        await using ManagementSchedulerWorker nextWorker = NativeManagedWorker(setup, nextJobs, nextSource, nextCatalog, nextGate);
        await using ManagementRegistration nextRegistration = NativeManagedRegistration(setup, nextGate, nextWorker, nextCatalog, nextJobs);
        Assert.IsFalse(nextGate.TryAdmit());
        await nextRegistration.StartAsync().WaitAsync(NativeWorkerDeadline);
        Assert.AreNotEqual(firstRegistration, nextRegistration.CaptureStatus().RegistrationId);
        Assert.AreEqual(nextRegistration.CaptureStatus().RegistrationId, nextWorker.CaptureStatus().RegistrationId);
        await NativeManagedUntil(async () => (await NativeWorkerDetail(setup, original)).Run.State == "succeeded");
        ManagementSchedulerRunDetail completed = await NativeWorkerDetail(setup, original);
        if (completed.Run.AttemptCount != "1")
        {
            await NativeManagedFailureFacts(setup, nextRegistration, nextWorker, nextGate, nextJobs, "unexpected-admission-count");
        }
        Assert.AreEqual(original.RunId, completed.Run.RunId);
        Assert.AreEqual(original.EventId, completed.Run.EventId);
        Assert.AreEqual("1", completed.Run.AttemptCount);
        Assert.HasCount(1, completed.Attempts);
        Assert.AreEqual(nextRegistration.CaptureStatus().RegistrationId, completed.Attempts.Single().RegistrationId);
        Assert.AreEqual("committed", completed.Attempts.Single().BusinessCompletion);
        Assert.IsTrue(completed.Attempts.Single().CleanupSucceeded);
        Assert.AreEqual(1, setup.Probe.Calls);
        Assert.AreEqual(1L, await Rows(setup.Fixture, "native_worker_effect"));
        CollectionAssert.AreEqual(capsuleBytes, await NativeManagedCapsules(setup.Fixture));
        Assert.AreEqual(1L, await Rows(setup.Fixture, "scheduler_run"));
        Assert.AreEqual(1L, await Rows(setup.Fixture, "scheduler_event"));
    }

    private static ManagementSchedulerWorker NativeManagedWorker(WorkerSetup setup, JobRuntime jobs,
        ManagementSchedulerJobRunSource source, IJobCatalog catalog, ManagedWorkAdmission admission)
        => new(setup.Client, setup.Clients.Services.GetRequiredService<IManagementSchedulerWorkerObservationClient>(),
            catalog, jobs, source, admission, setup.Fixture.Services().GetRequiredService<IHeartbeatOwnerFactory>(),
            new([NativeWorkerJob], "1.0.0", scanInterval: TimeSpan.FromMilliseconds(100), pageSize: 10));

    private static ManagementRegistration NativeManagedRegistration(WorkerSetup setup, ManagedWorkAdmission admission,
        ManagementSchedulerWorker worker, IJobCatalog catalog, JobRuntime jobs)
    {
        // Only passive observation content is scripted; every registration/control/report and Scheduler call uses native HTTPS/JWT.
        var observations = new ScriptedManagementObservationSource();
        for (int index = 0; index < 16; index++)
        {
            observations.EnqueueValue(new("ready", "healthy"));
        }
        return new(admission, setup.Clients.Services.GetRequiredService<IManagementClient>(),
            setup.Fixture.Services().GetRequiredService<IHeartbeatOwnerFactory>(), observations,
            JobsManagementInventorySource.CreateWithCapabilities(catalog, worker.CaptureCapabilities, jobs),
            new("native-worker-registration")
            {
                ApplicationVersion = "1.0.0",
                ReportedInstanceId = "native-managed-worker-process",
                ProcessStartedAtUtc = EnvironmentOptions.ProcessStartedAtUtc
                    ?? throw new InvalidOperationException("The actual native worker process start is required."),
                ReportingInterval = TimeSpan.FromDays(1),
                ControlCheckInterval = TimeSpan.FromSeconds(5),
                ControlTimeout = TimeSpan.FromSeconds(2),
                InitialReconnectDelay = TimeSpan.FromMilliseconds(100),
                MaximumReconnectDelay = TimeSpan.FromMilliseconds(100)
            }, [worker]);
    }

    private static Task<string[]> NativeManagedCapsules(ManagementHostFixture fixture)
        => HistoryStoreStrings(fixture, $"SELECT encode(body,'hex') FROM {AdmissionLimitTable(fixture, "scheduler_run_capsule")} ORDER BY run_id");

    private static Task<string[]> NativeManagedReservations(ManagementHostFixture fixture)
        => HistoryStoreStrings(fixture, $"""
            SELECT concat_ws('/',run_id,ordinary_records_used,terminal_records_used,ordinary_reserved_bytes,
                terminal_reserved_bytes,control_reserved_bytes,record_byte_limit,business_attempts_used)
            FROM {AdmissionLimitTable(fixture, "scheduler_run")} ORDER BY run_id
            """);

    private static async Task NativeManagedUntil(Func<Task<bool>> condition)
    {
        using var deadline = new CancellationTokenSource(NativeWorkerDeadline);
        while (!await condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), deadline.Token);
        }
    }

    private static async Task NativeManagedCallbackEntry(WorkerSetup setup, ManagementRegistration registration,
        ManagementSchedulerWorker worker, ManagedWorkAdmission admission)
    {
        try
        {
            await setup.Probe.CallbackStarted.Task.WaitAsync(NativeWorkerDeadline);
        }
        catch (TimeoutException)
        {
            await NativeManagedFailureFacts(setup, registration, worker, admission, setup.Jobs, "callback-entry-timeout");
            throw;
        }
    }

    private static async Task NativeManagedFailureFacts(WorkerSetup setup, ManagementRegistration registration,
        ManagementSchedulerWorker worker, ManagedWorkAdmission admission, JobRuntime jobs, string reason)
    {
        Console.WriteLine("WORK162_DIAGNOSTIC " + JsonSerializer.Serialize(new
        {
            reason,
            admission = admission.CaptureSnapshot(),
            registration = registration.CaptureStatus(),
            worker = worker.CaptureStatus(),
            jobs = jobs.CaptureStatus(),
            nativeAdmissions = setup.Client.Admissions,
            actualCallbacks = setup.Probe.Calls,
            scopes = setup.Probe.Scopes,
            enteredScope = Volatile.Read(ref setup.Probe.EnteredScopeNumber)
        }));
        try
        {
            foreach (string row in await HistoryStoreStrings(setup.Fixture, $"""
                SELECT jsonb_build_object('runId',run_id,'state',state,'businessAttemptsUsed',business_attempts_used,
                    'ordinaryRecordsUsed',ordinary_records_used,'terminalRecordsUsed',terminal_records_used)::text
                FROM {AdmissionLimitTable(setup.Fixture, "scheduler_run")} ORDER BY run_id LIMIT 8
                """))
            {
                Console.WriteLine("WORK162_RUN " + row);
            }
            foreach (string row in await HistoryStoreStrings(setup.Fixture, $"""
                SELECT jsonb_build_object('runId',run_id,'attemptId',attempt_id,'number',number,
                    'state',convert_from(body,'UTF8')::jsonb->'state',
                    'enteredAtUtc',convert_from(body,'UTF8')::jsonb->'enteredAtUtc',
                    'businessOutcome',convert_from(body,'UTF8')::jsonb->'businessOutcome',
                    'businessCompletion',convert_from(body,'UTF8')::jsonb->'businessCompletion',
                    'callbackSettled',convert_from(body,'UTF8')::jsonb->'callbackSettled',
                    'cleanupSucceeded',convert_from(body,'UTF8')::jsonb->'cleanupSucceeded')::text
                FROM {AdmissionLimitTable(setup.Fixture, "scheduler_attempt")} ORDER BY run_id,number LIMIT 8
                """))
            {
                Console.WriteLine("WORK162_ATTEMPT " + row);
            }
        }
        catch (Exception error)
        {
            Console.WriteLine("WORK162_HISTORY_DIAGNOSTIC_UNAVAILABLE " + error.GetType().Name);
        }
    }
}
