using System.Text.Json;
using CIS.Configuration;
using CIS.Jobs;
using CIS.Jobs.Registration;
using CIS.Management;
using CIS.Messaging;

namespace CIS.Examples.CountryData.Coordination;

/// <summary>Explicit Scheduler metadata for the maintained application's real local catalogue refresh.</summary>
public static class CountryCacheRefreshScheduler
{
    public const string Scope = "country-catalogue";
    public const string JobId = "countries.refresh";
    public const string ResourceId = "country-cache";
    public const string ConfigurationId = "country.cache-refresh.settings";
    public const string SchemaVersion = "1";
    public static MessageContract ExecutionContract { get; } = new("country.cache-refresh.execution", 1);
    public static JobDefinition Job
    {
        get;
    } = new(Scope, JobId, "Refresh country cache", "maintenance",
        [JobExecutionMode.Scheduled], ["country.cache.refresh"],
        resourceScopeDescription: "The selected worker's local country catalogue; this does not refresh every replica.");

    public static ManagementCapabilityKey Key(string application) => new(application, "job", Scope, JobId, "1");

    public static ManagementConfigurationShape SettingsShape()
        => new("object", false, [new("ExecutionTimeoutSeconds", true, new("integer", false))]);

    public static ManagementConfigurationContractReference SettingsContract()
        => new(ConfigurationId, SchemaVersion, SettingsShape());

    public static JobHandlerBinding Binding()
        => JobHandlerBinding.Scheduled<CountryCacheRefreshInput, CountryCacheRefreshJob>(Job, new CountryCacheRefreshCodec())
            .WithExecutionContract(new(ExecutionContract, [ExecutionContract], [], operationName: JobId))
            .WithCapturedSettings<CountryCacheRefreshSettings>(SchemaVersion, validator: CountryCacheRefreshSettings.Validate);

    public static ManagementCapabilityDefinition Definition(string application)
        => new(Key(application), Job.DisplayName, ["inspect", "configure", "manual"], categoryId: "maintenance",
            description: "Refreshes the selected worker's local country cache. It supplies no transactional commit, durable result recovery or fleet-wide convergence proof.",
            configurationContract: SettingsContract(), inputContract: new CountryCacheRefreshCodec().Contract,
            inputShape: new("object", false, [new("Reason", true, new("string", false))]),
            form: new([new("/ExecutionTimeoutSeconds", "duration", "Execution timeout",
                "One through 300 seconds. Cancels and joins the real catalogue refresh; its HTTP timeout can be tighter.", Unit: "seconds")]),
            executionSupport: new(ExecutionContract, [ExecutionContract], [], operationName: JobId));
}

public sealed class CountryCacheRefreshSettings : ConfigurationObject
{
    public int ExecutionTimeoutSeconds { get; set; } = 30;

    public static void Validate(CountryCacheRefreshSettings value)
    {
        if (value.ExecutionTimeoutSeconds is < 1 or > 300)
        {
            throw new ArgumentOutOfRangeException(nameof(value), "Choose an execution timeout from one through 300 seconds.");
        }
    }
}

public sealed record CountryCacheRefreshInput(string Reason);

public sealed class CountryCacheRefreshCodec : IMessageCodec<CountryCacheRefreshInput>
{
    public MessageContract Contract { get; } = new("country.cache-refresh.input", 1);

    public byte[] Encode(CountryCacheRefreshInput value)
    {
        Validate(value);
        return JsonSerializer.SerializeToUtf8Bytes(value);
    }

    public bool TryDecode(MessageContract contract, ReadOnlyMemory<byte> json, out CountryCacheRefreshInput? value)
    {
        value = null;
        if (contract != Contract)
        {
            return false;
        }
        try
        {
            CountryCacheRefreshInput? decoded = JsonSerializer.Deserialize<CountryCacheRefreshInput>(json.Span);
            Validate(decoded);
            value = decoded;
            return true;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            return false;
        }
    }

    private static void Validate(CountryCacheRefreshInput? value)
    {
        if (value is null || string.IsNullOrWhiteSpace(value.Reason) || value.Reason.Length > 256 || value.Reason.Any(char.IsControl))
        {
            throw new ArgumentException("Supply a bounded refresh reason.", nameof(value));
        }
    }
}

/// <summary>Runs the actual catalogue owner; local snapshot publication is not a transaction or durable journal result.</summary>
public sealed class CountryCacheRefreshJob(CountryCatalog catalog, TimeProvider clock) : IScheduledJobHandler<CountryCacheRefreshInput>
{
    public async Task<ScheduledJobResult> ExecuteAsync(JobExecutionContext context, CountryCacheRefreshInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);
        if (context.Definition.ExecutionScope != CountryCacheRefreshScheduler.Scope || context.Definition.JobId != CountryCacheRefreshScheduler.JobId
            || context.ResourceId != CountryCacheRefreshScheduler.ResourceId || context.AdmittedRun is null)
        {
            return new(ScheduledJobOutcome.Unsupported, "country.cache_refresh_target_mismatch");
        }
        CountryCacheRefreshSettings settings = context.CapturedSettings<CountryCacheRefreshSettings>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(settings.ExecutionTimeoutSeconds), clock);
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            bool refreshed = await catalog.OnElapsedAsync(operation.Token).ConfigureAwait(false);
            return operation.IsCancellationRequested ? new(ScheduledJobOutcome.Cancelled, "country.cache_refresh_cancelled")
                : new(refreshed ? ScheduledJobOutcome.Completed : ScheduledJobOutcome.Failed,
                    refreshed ? null : "country.cache_refresh_failed");
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            return new(ScheduledJobOutcome.Cancelled, "country.cache_refresh_cancelled");
        }
    }
}
