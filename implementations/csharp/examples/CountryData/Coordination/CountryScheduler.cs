using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CIS.Configuration;
using CIS.Hosting;
using CIS.Jobs;
using CIS.Jobs.Hosting;
using CIS.Jobs.Registration;
using CIS.Management;
using CIS.Management.Hosting;
using CIS.Messaging;
using CIS.Messaging.Hosting;

namespace CIS.Examples.CountryData.Coordination;

/// <summary>Explicit maintained Scheduler composition; ordinary CountryData does not select it.</summary>
public static class CountryScheduler
{
    public const string ConfigurationId = "country.customer-dormancy.settings";
    public const string SchemaVersion = "1";
    public const string OutcomeRoute = "country-scheduler-outcomes";
    public const string CheckpointOperation = "customer.dormancy.prefix";
    public static MessageContract ExecutionContract { get; } = new("country.customer-dormancy.execution", 1);
    public static MessageContract CheckpointContract { get; } = new("country.customer-dormancy.checkpoint", 1);
    public static MessageContract ResultContract { get; } = new("country.customer-dormancy.result", 1);
    public static MessageContract EventContract { get; } = new("country.customer-dormancy.requested", 1);

    public static ManagementCapabilityKey JobKey(string application)
        => new(application, "job", CountryMaintenanceJobs.CustomerScope, CountryMaintenanceJobs.CustomerJob, "1");

    public static ManagementCapabilityKey CustomSourceKey(string application)
        => new(application, "triggerProvider", CountryMaintenanceJobs.CustomerScope, "customer.dormancy.requested", "1");

    public static JobHandlerBinding Binding()
        => JobHandlerBinding.Scheduled<CustomerDormancyInput, CustomerDormancyJob>(CountryMaintenanceJobs.CustomerDefinition, new CustomerDormancyCodec())
            .WithExecutionContract(new(ExecutionContract, [ExecutionContract], [ExecutionContract], CheckpointContract, CountryMaintenanceJobs.CustomerJob)
            {
                OriginalResultContract = ResultContract
            }).WithCapturedSettings<CustomerDormancySettings>(SchemaVersion, validator: CustomerDormancySettings.Validate);

    /// <summary>Enrolls business settings in the same native bootstrap, preserving existing CountryData enrollments and stores.</summary>
    /// <remarks>The caller separately supplies actual Transactions/Operations/Coordination, trusted workload scopes,
    /// native Scheduler REST registration and Messaging store/transport. No provider or credential is created here.</remarks>
    public static void Configure(CISApplicationBuilder builder, CISApplicationCentralConfigurationOptions central,
        ManagementSchedulerClientOptions scheduler, TimeSpan pollingInterval, bool enabled = false, bool includeCacheRefresh = false)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(central);
        ArgumentNullException.ThrowIfNull(scheduler);
        if (pollingInterval <= TimeSpan.Zero || pollingInterval > TimeSpan.FromDays(1)
            || scheduler.BaseUrl != central.Management.BaseUrl
            || builder.CentralConfiguration is { } chosen && !ReferenceEquals(chosen, central)
            || builder.Services.Any(item => item.ServiceType == typeof(Selection)))
        {
            throw new ArgumentException("Select one CountryData bootstrap and matching independently authenticated Scheduler endpoint.");
        }
        string host = typeof(CountryApplication).Assembly.GetName().Name!;
        ConfigurationOptions current = builder.Configuration ?? new(host);
        if (current.HostApplicationName != host || current.SnapshotTarget is not null
            || current.Enrollments.Any(item => item.ConfigurationType == typeof(CustomerDormancySettings) || item.ConfigurationId == ConfigurationId))
        {
            throw new ArgumentException("Enroll the exact business settings once before native bootstrap.");
        }
        var validators = new Dictionary<Type, Action<IConfigurationObject>>(current.Validators);
        validators.TryGetValue(typeof(CustomerDormancySettings), out Action<IConfigurationObject>? previous);
        validators[typeof(CustomerDormancySettings)] = value =>
        {
            previous?.Invoke(value);
            CustomerDormancySettings.Validate((CustomerDormancySettings)value);
        };
        if (includeCacheRefresh)
        {
            if (current.Enrollments.Any(item => item.ConfigurationType == typeof(CountryCacheRefreshSettings)
                || item.ConfigurationId == CountryCacheRefreshScheduler.ConfigurationId))
            {
                throw new ArgumentException("Enroll the cache refresh settings once through this explicit recipe.");
            }
            validators.TryGetValue(typeof(CountryCacheRefreshSettings), out Action<IConfigurationObject>? previousRefresh);
            validators[typeof(CountryCacheRefreshSettings)] = value =>
            {
                previousRefresh?.Invoke(value);
                CountryCacheRefreshSettings.Validate((CountryCacheRefreshSettings)value);
            };
        }
        builder.Configuration = new(host, current.Store)
        {
            IsHealthCritical = current.IsHealthCritical ?? true,
            PollingInterval = pollingInterval,
            Factories = current.Factories,
            Validators = new ReadOnlyDictionary<Type, Action<IConfigurationObject>>(validators),
            Enrollments = [.. current.Enrollments, new(typeof(CustomerDormancySettings), ConfigurationId, SchemaVersion, ConfigurationUpdateMode.HotReload),
                .. includeCacheRefresh ? new ConfigurationEnrollment[]
                {
                    new(typeof(CountryCacheRefreshSettings), CountryCacheRefreshScheduler.ConfigurationId, SchemaVersion, ConfigurationUpdateMode.HotReload)
                } : []]
        };
        builder.CentralConfiguration = central;
        builder.Services.AddSingleton(new Selection(scheduler.RestClientName, enabled, includeCacheRefresh));
        builder.Services.AddCisMessageRoute(new MessageRouteDefinition<ManagementSchedulerOutcomeIntent>(OutcomeRoute,
            MessageKind.Event, new ManagementSchedulerOutcomeIntentCodec()));
        builder.UseMessaging();
    }

    public static ManagementConfigurationContractReference SettingsContract()
        => new(ConfigurationId, SchemaVersion, new("object", false,
            [new("BatchSize", true, new("integer", false)), new("CheckpointBeforeCompletion", true, new("boolean", false))]));

    public static ManagementConfigurationShape InputShape()
        => new("object", false, [new("PartitionId", true, new("string", false)), new("InactiveBefore", true, new("string", false))]);

    /// <summary>Trusted installed metadata; observed registration/build availability and actual grants remain separate.</summary>
    public static ManagementCapabilityDefinition JobDefinition(string application)
        => new(JobKey(application), "Customer dormancy", ["inspect", "configure", "manual"],
            configurationContract: SettingsContract(), inputContract: new CustomerDormancyCodec().Contract, inputShape: InputShape(),
            executionSupport: new(ExecutionContract, [ExecutionContract], [ExecutionContract], CheckpointContract, CountryMaintenanceJobs.CustomerJob)
            {
                OriginalResultContract = ResultContract
            });

    public static ManagementCapabilityDefinition CustomSourceDefinition(string application)
        => new(CustomSourceKey(application), "Requested customer dormancy", ["inspect", "configure", "createConfigured"],
            configurationContract: SettingsContract(), eventContract: EventContract, eventShape: InputShape());

    /// <summary>Two complete desired Tasks share the actual registered Job; saving them does not activate either.</summary>
    public static (ManagementSchedulerTaskDraft Calendar, ManagementSchedulerTaskDraft Requested) Tasks(string application,
        ManagementSchedulerTriggerReference calendar, ManagementSchedulerTriggerReference requested,
        ManagementSchedulerSettingsSelection settings, ManagementSchedulerSettingsSelection calendarSettings,
        ManagementSchedulerSettingsSelection requestedSettings, string partition, string timeZoneId = "Europe/Malta")
    {
        _ = new CustomerDormancyCodec().Encode(new(partition, new(2026, 1, 1)));
        var key = JobKey(application);
        return (new("Daily customer dormancy", calendar, key, new("constant", partition),
            [new("/PartitionId", "constant", ConstantJson: JsonSerializer.Serialize(partition)),
                new("/InactiveBefore", "transform", SourcePath: "/scheduledAtUtc", Transformation: new("cis.scheduler.calendar-local-date", 1),
                    ParametersJson: JsonSerializer.Serialize(new { timeZoneId }))], settings, calendarSettings, Enabled: true),
            new("Requested customer dormancy", requested, key, new("field", EventPath: "/PartitionId"),
                [new("/PartitionId", "field", SourcePath: "/PartitionId"), new("/InactiveBefore", "field", SourcePath: "/InactiveBefore")],
                settings, requestedSettings, Enabled: true));
    }

    /// <summary>Retain eventId/input on uncertainty and use the existing receipt lookup; no new-key automatic retry.</summary>
    public static Task<ManagementSchedulerCallResult<ManagementSchedulerEventReceipt>> SubmitAsync(IManagementTriggerEventPort source,
        string applicationId, string triggerId, string eventId, DateTimeOffset occurredAtUtc, CustomerDormancyInput input,
        CancellationToken token = default)
        => source.SubmitEventAsync(applicationId, triggerId, new(1, eventId,
            occurredAtUtc.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture), EventContract,
            Encoding.UTF8.GetString(new CustomerDormancyCodec().Encode(input))), cancellationToken: token);

    internal sealed record Selection(string ClientName, bool Enabled, bool IncludeCacheRefresh);
}

/// <summary>Passive retained root; Jobs supplies a separate detached exact capture for each run.</summary>
public sealed class CustomerDormancySettings : ConfigurationObject
{
    public int BatchSize { get; set; } = 100;
    public bool CheckpointBeforeCompletion
    {
        get; set;
    }

    public static void Validate(CustomerDormancySettings value)
    {
        if (value.BatchSize is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(value), "Choose a finite customer batch of one through1000.");
        }
    }
}

/// <summary>No-op unless the explicit recipe marker is present; executes after the one native bootstrap registration.</summary>
public sealed class CountrySchedulerIntegration : ICISApplicationIntegration
{
    public void ConfigureServices(IServiceCollection services)
    {
        CountryScheduler.Selection? selected = services.SingleOrDefault(item => item.ServiceType == typeof(CountryScheduler.Selection))
            ?.ImplementationInstance as CountryScheduler.Selection;
        if (selected is null)
        {
            return;
        }
        services.AddSingleton(CountryScheduler.Binding());
        services.AddScoped<CustomerDormancyJob>();
        services.AddCisJobCategory(new(CountryMaintenanceJobs.CustomerScope, "lifecycle", "Lifecycle"));
        if (selected.IncludeCacheRefresh)
        {
            services.AddSingleton(CountryCacheRefreshScheduler.Binding());
            services.AddScoped<CountryCacheRefreshJob>();
            services.AddCisJobCategory(new(CountryCacheRefreshScheduler.Scope, "maintenance", "Maintenance"));
        }
        var limits = new JobRuntimeLimits(maximumInvocations: 1);
        services.AddCisJobCatalog(limits);
        services.AddCisJobs(new(0, selected.Enabled, jobs:
            [new(CountryMaintenanceJobs.CustomerScope, CountryMaintenanceJobs.CustomerJob,
                new(JobExecutionMode.Scheduled, scheduledActivation: JobScheduledActivation.ExternalOccurrences), selected.Enabled),
                .. selected.IncludeCacheRefresh ? new JobSettings[]
                {
                    new(CountryCacheRefreshScheduler.Scope, CountryCacheRefreshScheduler.JobId,
                        new(JobExecutionMode.Scheduled, scheduledActivation: JobScheduledActivation.ExternalOccurrences), selected.Enabled)
                } : []], limits: limits));
        services.AddCisManagementSchedulerWorker(selected.ClientName, new([CountryScheduler.JobKey(EnvironmentOptions.ApplicationName),
            .. selected.IncludeCacheRefresh ? new[] { CountryCacheRefreshScheduler.Key(EnvironmentOptions.ApplicationName) } : []],
            pageSize: 25, maximumDispatchesPerWake: 1));
    }

    public void ConfigureWeb(WebApplication application)
    {
    }
}
