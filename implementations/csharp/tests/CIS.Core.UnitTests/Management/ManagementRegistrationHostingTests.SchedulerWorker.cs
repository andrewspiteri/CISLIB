using CIS.CommonTesting;
using CIS.Configuration;
using CIS.Coordination.Hosting;
using CIS.Heartbeat;
using CIS.Heartbeat.Hosting;
using CIS.Jobs;
using CIS.Management;
using CIS.Management.Hosting;
using CIS.Messaging;
using CIS.RestClient;
using CIS.RestClient.Hosting;
using CIS.Startup.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.Management;

public sealed partial class ManagementRegistrationHostingTests
{
    [TestMethod]
    public async Task HostedSchedulerUsesTheFixedInitiallyUnboundSourceAndExistingClosedBootstrapThenJoinsItsActualOwner()
    {
        await using var heartbeat = new ManualHeartbeat();
        var scheduler = new ScriptedManagementSchedulerClient();
        var observations = new ManagementSchedulerWorkerTests.Observations();
        var handler = new ReportingHandler();
        var dependencies = new CoordinationHostLifetime();
        var execution = new MessageContract("host.worker.execution", 1);
        var binding = JobHandlerBinding.Scheduled<int, SchedulerUnconstructedHandler>(new("host-worker", "scheduled",
            "Hosted Job", "native", [JobExecutionMode.Scheduled], ["host.worker.execute"]), new SchedulerHostCodec())
            .WithExecutionContract(new(execution, [execution], [], operationName: "HostedWork"))
            .WithCapturedSettings<SchedulerHostSettings>("1");
        var catalog = new JobCatalog([new("host-worker", "native", "Native")], [binding]);
        var key = new ManagementCapabilityKey(EnvironmentOptions.ApplicationName, "job", "host-worker", "scheduled", "1");
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = [], DisableDefaults = true });
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IHeartbeatOwnerFactory>(heartbeat);
        builder.Services.AddSingleton(dependencies);
        builder.Services.AddSingleton<IJobCatalog>(catalog);
        // Use the actual selected managed gate in the real factory; no Registration runtime is resolved recursively.
        builder.Services.AddSingleton(root =>
        {
            var jobs = new JobRuntime(catalog, new SchedulerUnopenedScopes(), null, root.GetRequiredService<IJobRunSource>(), null, null,
                root.GetRequiredService<IManagedWorkAdmission>());
            dependencies.Bind(jobs);
            return jobs;
        });
        builder.Services.AddKeyedSingleton<IManagementSchedulerWorkerClient>("host-worker-client", scheduler);
        builder.Services.AddKeyedSingleton<IManagementSchedulerWorkerObservationClient>("host-worker-client", observations);
        var management = new ManagementClientOptions("reporting") { BaseUrl = "https://management.invalid/platform" };
        var rest = new RestClientOptions("reporting") { LogCalls = false }.ConfigureCisManagementRestClient(management);
        rest.Handlers.Add(handler);
        builder.Services.AddCisRestClient(rest);
        builder.Services.AddCisManagementClient(management);
        builder.Services.AddSingleton<IManagementInventorySource>(root => JobsManagementInventorySource.CreateWithCapabilities(
            catalog, root.GetRequiredService<ManagementSchedulerWorker>().CaptureCapabilities, root.GetRequiredService<JobRuntime>()));
        builder.Services.AddCisManagementRegistration(new("reporting")
        {
            ApplicationVersion = "1"
        });
        builder.Services.AddCisManagementSchedulerWorker("host-worker-client", new([key], "1"));
        builder.Services.AddCisHeartbeat();
        builder.Services.AddCisStartup();
        IHost host = builder.Build();
        try
        {
            ManagementSchedulerJobRunSource source = host.Services.GetRequiredService<ManagementSchedulerJobRunSource>();
            ManagementSchedulerWorker worker = host.Services.GetRequiredService<ManagementSchedulerWorker>();
            JobRuntime jobs = host.Services.GetRequiredService<JobRuntime>();
            Assert.AreSame(source, jobs.RunSource);
            Assert.IsFalse(host.Services.GetRequiredService<IManagedWorkAdmission>().TryAdmit());
            Assert.IsFalse(worker.IsReady);
            observations.Read = (_, _) =>
            {
                Assert.IsFalse(host.Services.GetRequiredService<IManagedWorkAdmission>().TryAdmit(),
                    "Actual authoritative responsibility is reconciled before bootstrap can reopen admission.");
                return ManagementSchedulerWorkerTests.Success(new ManagementPage<ManagementSchedulerRun>([]));
            };
            await jobs.StartAsync();
            await host.StartAsync();

            Assert.IsTrue(worker.IsReady);
            Assert.IsTrue(host.Services.GetRequiredService<IManagedWorkAdmission>().TryAdmit());
            Assert.IsNotNull(worker.CaptureStatus().RegistrationId);
            Assert.HasCount(2, heartbeat.Registrations);
            Assert.HasCount(1, worker.CaptureCapabilities());
            Assert.AreEqual("unavailable", worker.CaptureCapabilities()[0].Availability, "Disabled local work is not advertised as executable.");
            await host.StopAsync().WaitAsync(Deadline);
            Assert.IsTrue(worker.CaptureStatus().IsStopping);
            Assert.HasCount(0, heartbeat.Registrations);
            Assert.HasCount(0, scheduler.Calls);
        }
        finally
        {
            handler.CleanupRelease.TrySetResult();
            await host.StopAsync().WaitAsync(Deadline);
            await ((IAsyncDisposable)host).DisposeAsync();
        }
    }

    private sealed class SchedulerHostSettings : ConfigurationObject
    {
        public SchedulerHostSettings()
        {
        }
        public int Limit { get; set; } = 1;
    }
    private sealed class SchedulerUnconstructedHandler : IScheduledJobHandler<int>
    {
        public SchedulerUnconstructedHandler() => throw new AssertFailedException("Inventory and bootstrap must not construct a handler.");
        public Task<ScheduledJobResult> ExecuteAsync(JobExecutionContext context, int input, CancellationToken cancellationToken = default)
            => throw new AssertFailedException("Closed bootstrap has no admitted occurrence.");
    }
    private sealed class SchedulerHostCodec : IMessageCodec<int>
    {
        public MessageContract Contract => new("host.worker.input", 1);
        public byte[] Encode(int value) => "7"u8.ToArray();
        public bool TryDecode(MessageContract contract, ReadOnlyMemory<byte> json, out int value)
        {
            value = 7;
            return contract == Contract;
        }
    }
    private sealed class SchedulerUnopenedScopes : IJobExecutionScopeFactory
    {
        public ValueTask<IJobExecutionScope> CreateAsync(JobScopeRequest request, CancellationToken cancellationToken = default)
            => throw new AssertFailedException("There is no occurrence to authorize or acquire during bootstrap.");
    }
}
