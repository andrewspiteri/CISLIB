using System.Security.Cryptography;
using System.Text;
using CIS.CommonTesting;
using CIS.Configuration;
using CIS.Heartbeat;
using CIS.Jobs;
using CIS.Management;
using CIS.Messaging;
using CIS.RestClient;
using CIS.Security;
using CIS.Tests.UnitTests.Jobs.Scheduled;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static CIS.Tests.UnitTests.Management.ManagementConfigurationClientTestSupport;

namespace CIS.Tests.UnitTests.Management;

[TestClass]
public sealed partial class ManagementSchedulerWorkerTests
{
    [TestMethod]
    public async Task ClosedReconciliationBindsTheRealFutureSessionWithoutConstructingHandlersOrDispatching()
    {
        await using var fixture = new Fixture();
        fixture.Observations.Read = (_, _) => Success(new ManagementPage<ManagementSchedulerRun>([]));
        Assert.ThrowsExactly<InvalidOperationException>(() => fixture.Source.CreateRun(fixture.Capsule, fixture.Key));
        Assert.IsTrue(await fixture.Worker.ReconcileAsync(Confirmation()));
        Assert.IsTrue(fixture.Worker.IsReady);
        Assert.IsFalse(fixture.Admission.TryAdmit());
        Assert.AreEqual(0, fixture.Jobs.HandlerConstructions);
        Assert.AreEqual(0, fixture.Jobs.Calls);
        Assert.HasCount(1, fixture.Heartbeat.Registrations);
        Assert.AreEqual("unavailable", fixture.Worker.CaptureCapabilities().Single().Availability);

        AdmittedJobRun original = fixture.Source.CreateRun(fixture.Capsule, fixture.Key);
        string replacement = Guid.NewGuid().ToString("D");
        Assert.IsTrue(await fixture.Worker.ReconcileAsync(Confirmation(replacement)));
        Assert.AreSame(fixture.Source.GetAttempt(original), original.AttemptEntry);
        Assert.AreEqual(Registration, fixture.Source.GetAttempt(original).RegistrationId);
        Assert.AreEqual(replacement, fixture.Source.GetAttempt(fixture.Source.CreateRun(fixture.Capsule, fixture.Key)).RegistrationId);
        Assert.AreEqual(original.Operation, original.Input.Envelope.Operation);
        Assert.AreEqual(0, fixture.Jobs.HandlerConstructions);
        Assert.AreEqual(replacement, fixture.Worker.CaptureStatus().RegistrationId);
    }

    [TestMethod]
    [DataRow("outcomeUnknown")]
    [DataRow("admitted")]
    [DataRow("running")]
    [DataRow("succeeded")]
    public async Task ProtectedAuthoritativeResponsibilityNeverBecomesAnAutomaticCallbackOrFreshAttempt(string state)
    {
        await using var fixture = new Fixture();
        fixture.Observations.Read = (_, _) => Success(new ManagementPage<ManagementSchedulerRun>([fixture.Run(state)]));
        fixture.Observations.Capsule = fixture.Capsule;
        fixture.Observations.Report = (_, _) => Success(fixture.Run(state));
        await fixture.Worker.ReconcileAsync(Confirmation());
        fixture.Ready();

        Assert.IsTrue(await fixture.Worker.OnElapsedAsync(default));
        Assert.AreEqual(0, fixture.Jobs.Calls);
        Assert.AreEqual(0, fixture.Jobs.HandlerConstructions);
        Assert.AreEqual(0, fixture.Jobs.Acquisitions);
        Assert.IsTrue(fixture.Worker.IsReady, "A protected older responsibility does not block unrelated managed work.");
        Assert.AreEqual("compatible", fixture.Observations.LastReason);
    }

    [TestMethod]
    public async Task MissingExactInstalledVersionReportsOnlyLocalIncompatibilityWithoutAnAttemptOrGlobalReadinessHold()
    {
        await using var fixture = new Fixture();
        ManagementCapabilityKey other = new(fixture.Key.OwnerApplication, fixture.Key.Kind, fixture.Key.ExecutionScope,
            fixture.Key.DefinitionId, "2");
        fixture.Observations.Capsule = fixture.Capsule with
        {
            Job = other
        };
        fixture.Observations.Read = (_, _) => Success(new ManagementPage<ManagementSchedulerRun>([fixture.Run("pending") with { Job = other }]));
        fixture.Observations.Report = (_, _) => Success(fixture.Run("pending") with { Job = other });
        await fixture.Worker.ReconcileAsync(Confirmation());
        fixture.Ready();

        Assert.IsTrue(await fixture.Worker.OnElapsedAsync(default));
        Assert.AreEqual("noCompatibleWorkerVersion", fixture.Observations.LastReason);
        Assert.AreEqual(1, fixture.Worker.CaptureStatus().IncompatibleRuns);
        Assert.IsTrue(fixture.Worker.IsReady);
        Assert.AreEqual(0, fixture.Jobs.Acquisitions);
        Assert.AreEqual(0, fixture.Jobs.Calls);
        Assert.IsFalse(fixture.Client.Calls.Any(call => call.Kind == ScriptedManagementSchedulerCallKind.AdmitAttempt));
    }

    [TestMethod]
    public async Task NativeScanFailureClosesModuleReadinessWhileDiagnosticRefusalRemainsAnObservation()
    {
        await using var fixture = new Fixture();
        fixture.Observations.Read = (_, _) => Success(new ManagementPage<ManagementSchedulerRun>([fixture.Run("outcomeUnknown")]));
        fixture.Observations.Capsule = fixture.Capsule;
        fixture.Observations.Report = (_, _) => Failure<ManagementSchedulerRun>();
        await fixture.Worker.ReconcileAsync(Confirmation());
        fixture.Ready();
        Assert.IsTrue(await fixture.Worker.OnElapsedAsync(default));
        Assert.IsTrue(fixture.Worker.IsReady);
        fixture.Observations.Read = (_, _) => Failure<ManagementPage<ManagementSchedulerRun>>();
        Assert.IsFalse(await fixture.Worker.OnElapsedAsync(default));
        Assert.IsFalse(fixture.Worker.IsReady);
        Assert.AreEqual(0, fixture.Jobs.Calls);
    }

    [TestMethod]
    public async Task BoundedNativePageCursorIsRetainedAcrossWakesAndResetOnlyForTheNewConfirmedSession()
    {
        await using var fixture = new Fixture();
        var positions = new List<string?>();
        fixture.Observations.Capsule = fixture.Capsule;
        fixture.Observations.Read = (_, page) =>
        {
            if (page!.PageSize == 1)
            {
                return Success(new ManagementPage<ManagementSchedulerRun>([]));
            }
            positions.Add(page.Cursor);
            return Success(new ManagementPage<ManagementSchedulerRun>([fixture.Run("outcomeUnknown")],
                positions.Count == 1 ? "opaque-next" : null));
        };
        fixture.Observations.Report = (_, _) => Success(fixture.Run("outcomeUnknown"));
        await fixture.Worker.ReconcileAsync(Confirmation());
        fixture.Ready();
        await fixture.Worker.OnElapsedAsync(default);
        fixture.Ready();
        await fixture.Worker.OnElapsedAsync(default);
        CollectionAssert.AreEqual(new string?[] { null, "opaque-next" }, positions.ToArray());
        await fixture.Worker.ReconcileAsync(Confirmation(Guid.NewGuid().ToString("D")));
        fixture.Ready();
        await fixture.Worker.OnElapsedAsync(default);
        Assert.IsNull(positions[2]);
        Assert.AreEqual(0, fixture.Jobs.HandlerConstructions);
    }

    [TestMethod]
    public async Task StopJoinsTheActualHeldReconciliationEvenWhenTheSelectedClientIgnoresCancellation()
    {
        await using var fixture = new Fixture();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Observations.ReadAsync = async (_, _, _) =>
        {
            entered.TrySetResult();
            await release.Task;
            return Success(new ManagementPage<ManagementSchedulerRun>([]));
        };
        Task<bool> reconciliation = fixture.Worker.ReconcileAsync(Confirmation());
        await entered.Task.WaitAsync(Deadline);
        Task stopping = fixture.Worker.DisposeAsync().AsTask();
        try
        {
            Assert.IsFalse(stopping.IsCompleted);
            Assert.IsFalse(reconciliation.IsCompleted);
            Assert.IsTrue(fixture.Worker.CaptureStatus().IsStopping);
        }
        finally
        {
            release.TrySetResult();
        }
        Assert.IsFalse(await reconciliation.WaitAsync(Deadline));
        await stopping.WaitAsync(Deadline);
        Assert.IsFalse(fixture.Worker.IsReady);
    }

    [TestMethod]
    public async Task WorkerRejectsASeparateCatalogVersionBeforeAdvertisingCompatibilityOrOpeningScopes()
    {
        await using var fixture = new Fixture();
        IJobCatalog actual = fixture.Jobs.Runtime.Catalog;
        JobHandlerBinding binding = actual.Find(fixture.Key.ExecutionScope, fixture.Key.DefinitionId)!;
        var newer = new MessageContract("worker.execution", 2);
        var other = new JobCatalog(actual.Categories.Values,
            [binding.WithExecutionContract(new(newer, [newer], [], operationName: "Dormancy"))]);

        Assert.ThrowsExactly<ArgumentException>(() => new ManagementSchedulerWorker(fixture.Client, fixture.Observations,
            other, fixture.Jobs.Runtime, fixture.Source, fixture.Admission, fixture.Heartbeat, new([fixture.Key], "1")));
        Assert.HasCount(0, fixture.Client.Calls);
        Assert.HasCount(0, fixture.Heartbeat.Registrations);
    }

    [TestMethod]
    public void WorkerOptionsRejectForeignAndUnsupportedDeclarationsAndUnboundedScanLimits()
    {
        var key = new ManagementCapabilityKey(EnvironmentOptions.ApplicationName, "job", "scope", "job", "1");
        Assert.ThrowsExactly<ArgumentException>(() => new ManagementSchedulerWorkerOptions([key, key]));
        Assert.ThrowsExactly<ArgumentException>(() => new ManagementSchedulerWorkerOptions([new("another-application", "job", "scope", "job", "1")]));
        Assert.ThrowsExactly<ArgumentException>(() => new ManagementSchedulerWorkerOptions([new(EnvironmentOptions.ApplicationName, "triggerProvider", "scope", "job", "1")]));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ManagementSchedulerWorkerOptions([key], pageSize: 101));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ManagementSchedulerWorkerOptions([key], scanInterval: TimeSpan.Zero));
    }

    private static ManagementControlConfirmation Confirmation(string? registration = null)
        => new(Authority, registration ?? Registration, "current-control", true, 15000, Guid.NewGuid().ToString("D"));
    internal static ManagementSchedulerCallResult<T> Success<T>(T value)
        => new(RestResult<T>.FromValue(value, new(200, hasValue: true)));
    private static ManagementSchedulerCallResult<T> Failure<T>()
        => new(RestResult<T>.Failed("http.unavailable", "Expected outage", new(503, failureKind: RestFailureKind.Http)));

    private sealed class Fixture : IAsyncDisposable
    {
        internal readonly ScriptedManagementSchedulerClient Client = new();
        internal readonly Observations Observations = new();
        internal readonly ManualManagedWorkAdmission Admission = new();
        internal readonly ManualHeartbeat Heartbeat = new();
        internal readonly ScheduledDispatcherFixture Jobs;
        internal readonly ManagementSchedulerJobRunSource Source;
        internal readonly ManagementSchedulerWorker Worker;
        internal readonly ManagementCapabilityKey Key;
        internal readonly ManagementSchedulerRunCapsule Capsule;

        internal Fixture(bool nativeAuthority = false)
        {
            Source = ManagementSchedulerJobRunSource.CreateUnbound(Client, "1");
            var contract = new MessageContract("worker.execution", 1);
            Jobs = new(source: Source, managedAdmission: Admission,
                settings: nativeAuthority ? new(JobExecutionMode.Scheduled, scheduledActivation: JobScheduledActivation.ExternalOccurrences) : null,
                configureBinding: binding => binding.WithExecutionContract(new(contract, [contract], [], operationName: "Dormancy"))
                    .WithCapturedSettings<BusinessSettings>("1"),
                configureServices: nativeAuthority ? services => services.AddSingleton<ICallerContextAccessor>(
                    new DeliveryUnitAuthority(new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName,
                        "issuer", "subject", "binding", "app-default"))) : null);
            Key = new(EnvironmentOptions.ApplicationName, "job", ScheduledDispatcherFixture.Scope, ScheduledDispatcherFixture.Job, "1");
            var operation = new MessageOperationReference("Dormancy", "original-business-scope", "original-worker-key");
            EncodedMessage message = MessageWire.Encode(new(Guid.NewGuid(), MessageKind.Command, ScheduledDispatcherFixture.Contract,
                "reported-source", "reported-environment", DateTimeOffset.UtcNow, "7"u8.ToArray(), operation: operation));
            var trigger = new ManagementSchedulerTriggerReference(AppId, SourceId);
            var actor = new ManagementSchedulerActor("application", "issuer", "subject");
            Capsule = new(RunId, AppId, TaskId, "1", trigger, EventId, Key, "partition", Encoding.UTF8.GetString(message.CopyBytes()),
                ManagementSchedulerExecutionSettings.FromRuntime(new(JobExecutionMode.Scheduled)), contract, operation,
                new(new(AppId, "worker.settings", "1", Release, "1"), "{}", Convert.ToHexStringLower(SHA256.HashData("{}"u8))),
                new(EnvironmentOptions.ApplicationName, EnvironmentOptions.EnvironmentName, "issuer", "subject", "binding", "app-default"), actor, actor);
            Worker = new(Client, Observations, Jobs.Runtime.Catalog, Jobs.Runtime, Source, Admission, Heartbeat, new([Key], "1"));
        }

        internal void Ready()
        {
            if (Observations.Capsule is { } capsule)
            {
                Client.EnqueueResult(ScriptedManagementSchedulerCallKind.GetRunCapsule, Success(capsule));
            }
            Admission.Set(new(ManagedWorkAdmissionState.Ready, true, 1));
        }
        internal ManagementSchedulerRun Run(string state) => new(AppId, RunId, TaskId, "1", Capsule.Trigger, EventId,
            Key, "partition", state, Time, "0");
        public async ValueTask DisposeAsync()
        {
            await Worker.DisposeAsync();
            await Jobs.DisposeAsync();
            await Heartbeat.DisposeAsync();
        }
        private const string SourceId = "33333333-3333-3333-3333-333333333333";
        private const string TaskId = "44444444-4444-4444-4444-444444444444";
        private const string RunId = "55555555-5555-5555-5555-555555555555";
        private const string EventId = "66666666-6666-6666-6666-666666666666";
    }

    internal sealed class Observations : IManagementSchedulerWorkerObservationClient
    {
        internal Func<string, ManagementPageRequest?, ManagementSchedulerCallResult<ManagementPage<ManagementSchedulerRun>>>? Read;
        internal Func<string, ManagementPageRequest?, CancellationToken, Task<ManagementSchedulerCallResult<ManagementPage<ManagementSchedulerRun>>>>? ReadAsync;
        internal Func<string, ManagementSchedulerWaitingObservation, ManagementSchedulerCallResult<ManagementSchedulerRun>>? Report;
        internal ManagementSchedulerRunCapsule? Capsule;
        internal string? LastReason;
        public Task<ManagementSchedulerCallResult<ManagementPage<ManagementSchedulerRun>>> GetResponsibilitiesAsync(string registrationId,
            ManagementPageRequest? page = null, ManagementCallOptions? options = null, CancellationToken cancellationToken = default)
            => ReadAsync?.Invoke(registrationId, page, cancellationToken)
                ?? Task.FromResult(Read?.Invoke(registrationId, page) ?? Success(new ManagementPage<ManagementSchedulerRun>([])));
        public Task<ManagementSchedulerCallResult<ManagementSchedulerRun>> ReportWaitingAsync(string registrationId, string runId,
            ManagementSchedulerWaitingObservation command, ManagementCallOptions? options = null, CancellationToken cancellationToken = default)
        {
            LastReason = command.ReasonCode;
            return Task.FromResult(Report!(registrationId, command));
        }
    }

    private sealed class BusinessSettings : ConfigurationObject
    {
        public BusinessSettings()
        {
        }
        public int Limit { get; set; } = 1;
    }
}
