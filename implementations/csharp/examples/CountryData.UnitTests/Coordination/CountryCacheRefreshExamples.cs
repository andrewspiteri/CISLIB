using System.Security.Cryptography;
using System.Text;
using CIS.CommonTesting;
using CIS.Coordination;
using CIS.Examples.CountryData.Coordination;
using CIS.Jobs;
using CIS.Jobs.Registration;
using CIS.Management;
using CIS.Messaging;
using CIS.RestClient;
using CIS.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Examples.CountryData.UnitTests.Coordination;

[TestClass]
public sealed class CountryCacheRefreshExamples
{
    private const string Replacement = """{"error":false,"data":[{"name":"Japan","Iso2":"jp","Iso3":"jpn"}]}""";

    [TestMethod]
    public void TrustedRefreshDefinitionDeclaresTheAppliedDurationWithoutDurableRecovery()
    {
        ManagementCapabilityDefinition definition = CountryCacheRefreshScheduler.Definition("country-runtime");
        JobHandlerBinding binding = CountryCacheRefreshScheduler.Binding();
        Assert.AreEqual(typeof(CountryCacheRefreshJob), binding.HandlerType);
        Assert.AreEqual(CountryCacheRefreshScheduler.Key("country-runtime"), definition.Key);
        Assert.AreEqual("Refresh country cache", definition.DisplayName);
        ManagementFormFieldHint field = definition.Form!.Fields.Single();
        Assert.AreEqual("/ExecutionTimeoutSeconds", field.Path);
        Assert.AreEqual("duration", field.Editor);
        Assert.AreEqual("seconds", field.Unit);
        Assert.IsFalse(field.ReadOnly);
        Assert.IsEmpty(definition.ExecutionSupport!.SupportedRecoveries);
        Assert.IsNull(binding.ExecutionContract!.OriginalResultContract);
        Assert.IsNull(binding.ExecutionContract.CheckpointContract);
        foreach (int invalid in new[] { 0, 301 })
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => CountryCacheRefreshSettings.Validate(new() { ExecutionTimeoutSeconds = invalid }));
        }
        var codec = new CountryCacheRefreshCodec();
        Assert.IsTrue(codec.TryDecode(codec.Contract, codec.Encode(new("Morning cache refresh")), out CountryCacheRefreshInput? decoded));
        Assert.AreEqual("Morning cache refresh", decoded!.Reason);
        Assert.IsFalse(codec.TryDecode(codec.Contract, Encoding.UTF8.GetBytes("""{"Reason":""}"""), out _));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ScheduledRefreshRunsTheMaintainedCatalogAndNeverInventsTransactionCompletion(bool success)
    {
        await using var example = new CountryCatalogExample();
        await example.StartAsync();
        if (success)
        {
            example.Rest.EnqueueJsonValue(Replacement);
        }
        else
        {
            example.Rest.EnqueueFailure(RestFailureKind.Http, "country.provider_unavailable", "Expected provider outage.", 503);
        }
        await using RefreshDispatch dispatch = await CreateDispatchAsync(example, 30);
        ScheduledJobResult result = await new ScheduledJobDispatcher(dispatch.Runtime).DispatchAsync(dispatch.Run);
        Assert.AreEqual(success ? ScheduledJobOutcome.Completed : ScheduledJobOutcome.Failed, result.Outcome);
        Assert.IsNull(result.Completion, "Publishing a local snapshot is not an RM-02 commit or an Operations result.");
        Assert.AreEqual(success, example.Catalog.TryGet("JP", out _));
        Assert.AreEqual(!success, example.Catalog.TryGet("MT", out _));
        Assert.AreEqual(2L, example.Rest.TotalCalls);
        Assert.IsTrue(dispatch.Entry.Entered);
        Assert.IsTrue(dispatch.Entry.Settled);
        Assert.IsNull(dispatch.Entry.Result!.Completion);
        Assert.AreEqual(CoordinationLeaseState.Released, dispatch.Lease.State);
    }

    [TestMethod]
    public async Task CapturedExecutionTimeoutCancelsAndJoinsTheRealRefreshWithoutPublishingLateData()
    {
        await using var example = new CountryCatalogExample();
        await example.StartAsync();
        PendingRestCall pending = example.Rest.EnqueuePendingJsonValue(Replacement, observeCancellation: false);
        await using RefreshDispatch dispatch = await CreateDispatchAsync(example, 1);
        Task<ScheduledJobResult> running = new ScheduledJobDispatcher(dispatch.Runtime).DispatchAsync(dispatch.Run);
        try
        {
            await pending.Entered.WaitAsync(TimeSpan.FromSeconds(10));
            example.Clock.Advance(TimeSpan.FromSeconds(2));
            Assert.IsFalse(running.IsCompleted, "Cancellation cannot replace actual provider/body/scope settlement.");
            pending.Release();
            ScheduledJobResult result = await running.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(ScheduledJobOutcome.Cancelled, result.Outcome);
            Assert.IsNull(result.Completion);
            Assert.IsTrue(example.Catalog.TryGet("MT", out _));
            Assert.IsFalse(example.Catalog.TryGet("JP", out _));
            Assert.IsTrue(dispatch.Entry.Settled);
            Assert.AreEqual(CoordinationLeaseState.Released, dispatch.Lease.State);
        }
        finally
        {
            pending.Release();
            await running;
        }
    }

    private static async Task<RefreshDispatch> CreateDispatchAsync(CountryCatalogExample example, int timeoutSeconds)
    {
        var services = new ServiceCollection();
        services.AddSingleton(example.Catalog);
        services.AddSingleton<TimeProvider>(example.Clock);
        services.AddScoped<CountryCacheRefreshJob>();
        services.AddSingleton(CountryCacheRefreshScheduler.Binding());
        services.AddCisJobCategory(new(CountryCacheRefreshScheduler.Scope, "maintenance", "Maintenance"));
        services.AddCisJobCatalog();
        var coordination = new ScriptedCoordinationService();
        LocalApplicationIdentity application = LocalApplicationIdentity.Capture();
        var lease = new ManualCoordinationLease(new(Guid.NewGuid(), new(new(application.Environment, CountryCacheRefreshScheduler.Scope,
            CountryCacheRefreshScheduler.JobId, CountryCacheRefreshScheduler.ResourceId), application.Application, application.InstanceId,
            Guid.NewGuid()), 1, DateTimeOffset.UtcNow.AddMinutes(1)));
        coordination.Enqueue(new(CoordinationAcquireOutcome.Acquired, lease));
        services.AddSingleton<ICoordinationService>(coordination);
        services.AddScoped<ICapabilityAuthorizer, MaintenanceExampleSupport.Authorizer>();
        services.AddScoped<ICoordinationTargetResolver, MaintenanceExampleSupport.Resolver>();
        ServiceProvider root = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        var source = new ScriptedJobRunSource("unit-cache-refresh");
        var settings = new JobExecutionSettings(JobExecutionMode.Scheduled, scheduledActivation: JobScheduledActivation.ExternalOccurrences);
        var codec = new CountryCacheRefreshCodec();
        var operation = new MessageOperationReference(CountryCacheRefreshScheduler.JobId, "country-cache", "original-refresh");
        EncodedMessage message = MessageWire.Encode(new(Guid.NewGuid(), MessageKind.Command, codec.Contract,
            application.Application, application.Environment, example.Clock.GetUtcNow(), codec.Encode(new("Morning cache refresh")), operation: operation));
        var entry = new RefreshEntry(timeoutSeconds);
        var run = new AdmittedJobRun(CountryCacheRefreshScheduler.Scope, CountryCacheRefreshScheduler.JobId, CountryCacheRefreshScheduler.ResourceId,
            "original-refresh", operation, 1, settings, message, source.SourceId, "original-refresh")
        {
            AttemptEntry = entry
        };
        source.EnqueueValidation(run, new(true));
        var configuration = new JobConfigurationSnapshot(1, true, jobs:
            [new(CountryCacheRefreshScheduler.Scope, CountryCacheRefreshScheduler.JobId, settings, true)]);
        var runtime = new JobRuntime(root.GetRequiredService<IJobCatalog>(), new MaintenanceExampleSupport.ScopeFactory(root), configuration, source,
            timeProvider: example.Clock);
        await runtime.StartAsync();
        return new(root, runtime, run, entry, lease);
    }

    // Bounded public substitutes exercise the real callback and Jobs cleanup, not native security or journal durability.
    private sealed class RefreshEntry : IJobAttemptEntry, IJobAttemptObservation
    {
        internal RefreshEntry(int seconds)
        {
            string json = "{\"ExecutionTimeoutSeconds\":" + seconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";
            BusinessSettings = new("1", json, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json))));
        }
        public JobAttemptRole Role => JobAttemptRole.Execution;
        public MessageContract ExecutionContract => CountryCacheRefreshScheduler.ExecutionContract;
        public MessageContract? CheckpointContract => null;
        public MessageContract? OriginalResultContract => null;
        public JobCapturedBusinessSettings BusinessSettings
        {
            get;
        }
        internal bool Entered;
        internal bool Settled;
        internal ScheduledJobResult? Result;
        public ValueTask<JobAttemptAdmission> AdmitAsync(JobAttemptEntryContext context, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new JobAttemptAdmission(JobAttemptAdmissionDisposition.Admitted, this));
        public ValueTask EnteredAsync(CancellationToken cancellationToken = default)
        {
            Entered = true;
            return ValueTask.CompletedTask;
        }
        public ValueTask SettledAsync(ScheduledJobResult result, bool callbackEntered, bool scopeCleanupSucceeded, CancellationToken cancellationToken = default)
        {
            Assert.IsTrue(callbackEntered && scopeCleanupSucceeded);
            Result = result;
            Settled = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RefreshDispatch(ServiceProvider root, JobRuntime runtime, AdmittedJobRun run, RefreshEntry entry, ManualCoordinationLease lease) : IAsyncDisposable
    {
        internal JobRuntime Runtime => runtime;
        internal AdmittedJobRun Run => run;
        internal RefreshEntry Entry => entry;
        internal ManualCoordinationLease Lease => lease;
        public async ValueTask DisposeAsync()
        {
            try
            {
                await runtime.DisposeAsync();
            }
            finally
            {
                try
                {
                    await root.DisposeAsync();
                }
                finally
                {
                    await lease.DisposeAsync();
                }
            }
        }
    }
}
