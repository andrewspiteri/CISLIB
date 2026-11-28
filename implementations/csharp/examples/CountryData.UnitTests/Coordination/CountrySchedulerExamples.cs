using System.Text;
using System.Text.Json.Nodes;
using CIS.CommonTesting;
using CIS.Configuration;
using CIS.Examples.CountryData.Coordination;
using CIS.Hosting;
using CIS.Jobs;
using CIS.Management;
using CIS.Operations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Examples.CountryData.UnitTests.Coordination;

[TestClass]
public sealed class CountrySchedulerExamples
{
    [TestMethod]
    public void DefaultIntegrationCreatesNoJobWorkerOrExternalOwner()
    {
        var services = new ServiceCollection();
        new CountrySchedulerIntegration().ConfigureServices(services);
        Assert.HasCount(0, services);
        Assert.IsFalse(CountryMaintenanceJobs.Settings().Enabled);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExplicitRecipePreservesTheOneBootstrapAndPriorCountrySettingsEnrollmentWithoutPreparingCredentials(bool includeCacheRefresh)
    {
        int prepared = 0;
        var management = new ManagementClientOptions("scheduler-unit-management") { BaseUrl = "https://management.invalid/" };
        var configuration = new ManagementConfigurationClientOptions("scheduler-unit-configuration") { BaseUrl = management.BaseUrl };
        var central = new CISApplicationCentralConfigurationOptions(management, configuration, new(management.RestClientName), _ =>
        {
            prepared++;
            return Task.FromException<CISApplicationCentralConfigurationPreparation>(new InvalidOperationException("Passive selection has no native acquisition."));
        });
        var nativeScheduler = new ManagementSchedulerClientOptions("scheduler-unit-events") { BaseUrl = management.BaseUrl };
        ConfigurationOptions? selected = null;
        await using CISApplication app = CountryApplication.CreateService([], builder =>
        {
            builder.TypeManager = new(typeof(CountryApplication).Assembly);
            CountryCentralConfiguration.Configure(builder, central, TimeSpan.FromSeconds(10));
            CountryScheduler.Configure(builder, central, nativeScheduler, TimeSpan.FromSeconds(10), includeCacheRefresh: includeCacheRefresh);
            Assert.AreSame(central, builder.CentralConfiguration);
            selected = builder.Configuration;
        });
        Assert.IsNotNull(selected);
        Assert.HasCount(includeCacheRefresh ? 3 : 2, selected.Enrollments);
        Assert.AreEqual(ConfigurationUpdateMode.RestartRequired, selected.Enrollments.Single(item => item.ConfigurationType == typeof(CountrySettings)).UpdateMode);
        Assert.AreEqual(ConfigurationUpdateMode.HotReload, selected.Enrollments.Single(item => item.ConfigurationType == typeof(CustomerDormancySettings)).UpdateMode);
        Assert.AreEqual(includeCacheRefresh, selected.Enrollments.Any(item => item.ConfigurationType == typeof(CountryCacheRefreshSettings)));
        if (includeCacheRefresh)
        {
            Assert.AreEqual(ConfigurationUpdateMode.HotReload, selected.Enrollments.Single(item => item.ConfigurationType == typeof(CountryCacheRefreshSettings)).UpdateMode);
        }
        Assert.AreEqual(0, prepared);
    }

    [TestMethod]
    public void OneActualJobBindingAndTwoSourceTasksRetainExactContractsAndSeparateMappings()
    {
        JobHandlerBinding binding = CountryScheduler.Binding();
        Assert.AreEqual(typeof(CustomerDormancyJob), binding.HandlerType);
        Assert.AreEqual(CountryMaintenanceJobs.CustomerJob, binding.ExecutionContract!.OperationName);
        Assert.AreEqual(CountryScheduler.CheckpointContract, binding.ExecutionContract.CheckpointContract);
        Assert.AreEqual(CountryScheduler.ResultContract, binding.ExecutionContract.OriginalResultContract);
        Assert.AreEqual(CountryScheduler.SchemaVersion, binding.CapturedSettingsSchemaVersion);
        string app = Guid.NewGuid().ToString("D");
        var selection = new ManagementSchedulerSettingsSelection(app, CountryScheduler.ConfigurationId, "1", Guid.NewGuid().ToString("D"), "1");
        var calendar = new ManagementSchedulerTriggerReference(Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"));
        var custom = new ManagementSchedulerTriggerReference(app, Guid.NewGuid().ToString("D"));
        var tasks = CountryScheduler.Tasks("country-runtime", calendar, custom, selection, selection, selection, "partition-1");
        Assert.AreEqual(tasks.Calendar.Job, tasks.Requested.Job);
        Assert.AreEqual(CountryScheduler.JobKey("country-runtime"), tasks.Calendar.Job);
        Assert.AreNotEqual(tasks.Calendar.Trigger, tasks.Requested.Trigger);
        Assert.AreEqual("transform", tasks.Calendar.InputMappings.Single(item => item.TargetPath == "/InactiveBefore").Kind);
        Assert.AreEqual("/scheduledAtUtc", tasks.Calendar.InputMappings.Single(item => item.TargetPath == "/InactiveBefore").SourcePath);
        Assert.IsTrue(tasks.Requested.InputMappings.All(item => item.Kind == "field"));
        Assert.AreEqual("/PartitionId", tasks.Requested.Resource.EventPath);
    }

    [TestMethod]
    public async Task CustomSourcePreservesUncertaintyAndDoesNotInventANewOccurrenceOrRetry()
    {
        var source = new ScriptedManagementSchedulerClient();
        var unknown = new IOException("Logical scripted transport uncertainty, not native evidence.");
        source.EnqueueException(ScriptedManagementSchedulerCallKind.SubmitEvent, unknown);
        string app = Guid.NewGuid().ToString("D"), trigger = Guid.NewGuid().ToString("D"), occurrence = Guid.NewGuid().ToString("D");
        IOException observed = await Assert.ThrowsExactlyAsync<IOException>(() => CountryScheduler.SubmitAsync(source,
            app, trigger, occurrence, DateTimeOffset.UtcNow, new("partition-1", new(2026, 1, 1))));
        Assert.AreSame(unknown, observed);
        Assert.AreEqual(1L, source.TotalCalls);
        Assert.AreEqual(app, source.Calls.Single().ApplicationId);
        Assert.AreEqual(trigger, source.Calls.Single().ResourceId);
    }

    [TestMethod]
    public void CheckpointCodecRetainsOriginalIdentityAndRefusesNullCursorOrUnsupportedContract()
    {
        var codec = new CountryDormancyOperations.CheckpointCodec();
        string run = Guid.NewGuid().ToString("D");
        var checkpoint = new CustomerDormancyCheckpoint(run, Guid.NewGuid().ToString("D"), run,
            "partition-1", new(2026, 1, 1), "next-customer", 2);
        byte[] bytes = codec.Encode(checkpoint);
        Assert.IsTrue(codec.TryDecode(codec.CurrentContract, bytes, out CustomerDormancyCheckpoint? decoded));
        Assert.AreEqual(checkpoint, decoded);
        JsonObject malformed = JsonNode.Parse(bytes) as JsonObject
            ?? throw new InvalidOperationException("The encoded checkpoint must be an object.");
        malformed["Cursor"] = null;
        Assert.IsFalse(codec.TryDecode(codec.CurrentContract, Encoding.UTF8.GetBytes(malformed.ToJsonString()), out _));
        Assert.IsFalse(codec.TryDecode(new OperationContract(codec.CurrentContract.Identifier, 2), bytes, out _));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => CustomerDormancySettings.Validate(new() { BatchSize = 1001 }));
    }
}
